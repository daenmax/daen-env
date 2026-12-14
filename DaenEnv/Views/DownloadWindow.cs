using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 下载管理器窗口：显示所有下载任务的文件大小、百分比、进度条和状态；
/// 顶部支持暂停全部/继续全部，任务右键菜单支持 继续/暂停、删除、打开目录。
/// </summary>
public sealed class DownloadWindow : Window
{
    private readonly AppWindow _appWindow;
    private readonly Grid _rootGrid;
    private readonly TextBlock _titleText;
    private readonly Image _titleIcon;
    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _summaryText;
    private readonly Button _pauseAllButton;
    private readonly Button _resumeAllButton;
    private readonly DispatcherQueueTimer _refreshTimer;
    private readonly Dictionary<string, TaskRow> _rows = new();

    private sealed class TaskRow
    {
        public required Border Root;
        public required TextBlock FileName;
        public required TextBlock ProgressText;
        public required TextBlock SizeText;
        public required TextBlock StatusText;
        public required ProgressBar ProgressBar;
        public required MenuFlyoutItem PauseResumeItem;
        public required MenuFlyoutItem DeleteItem;
        public required MenuFlyoutItem OpenDirItem;
    }

    public DownloadWindow()
    {
        Title = LocalizationService.Tr("Download.Title");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 自定义标题栏（不用系统标题栏，样式参考 daen-launcher） =====
        var titleBar = new Grid
        {
            Height = 48,
            Padding = new Thickness(12, 0, 140, 0),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _titleIcon = new Image { Width = 20, Height = 20 };
        _titleText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        titleStack.Children.Add(_titleIcon);
        titleStack.Children.Add(_titleText);
        titleBar.Children.Add(titleStack);
        _rootGrid.Children.Add(titleBar);

        // 顶部工具栏
        var toolbar = new Border
        {
            Padding = new Thickness(16, 10, 16, 10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(30, 128, 128, 128))
        };
        var toolbarGrid = new Grid();
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _summaryText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            Opacity = 0.8
        };
        toolbarGrid.Children.Add(_summaryText);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        _pauseAllButton = new Button { Content = LocalizationService.Tr("Download.PauseAll") };
        _pauseAllButton.Click += (_, _) => DownloadService.Instance.PauseAll();
        _resumeAllButton = new Button { Content = LocalizationService.Tr("Download.ResumeAll") };
        _resumeAllButton.Click += (_, _) => DownloadService.Instance.ResumeAll();
        buttons.Children.Add(_pauseAllButton);
        buttons.Children.Add(_resumeAllButton);
        Grid.SetColumn(buttons, 1);
        toolbarGrid.Children.Add(buttons);
        toolbar.Child = toolbarGrid;
        Grid.SetRow(toolbar, 1);
        _rootGrid.Children.Add(toolbar);

        // 任务列表
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _rowsPanel = new StackPanel { Padding = new Thickness(16, 12, 16, 16), Spacing = 8 };
        scroller.Content = _rowsPanel;
        Grid.SetRow(scroller, 2);
        _rootGrid.Children.Add(scroller);

        Content = _rootGrid;

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);
        _appWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        _appWindow.Closing += (_, e) =>
        {
            if (!App.IsExiting)
            {
                e.Cancel = true;
                _appWindow.Hide();
            }
        };

        _refreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => Refresh();

        DownloadService.Instance.Changed += OnDownloadChanged;

        ApplyWindowSize();
        ApplyAppearance();
        Refresh();
        _ = LoadTitleIconAsync();
    }

    private async Task LoadTitleIconAsync()
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(IconHelper.LogoPngResource);
        if (bitmap != null) _titleIcon.Source = bitmap;
    }

    private void OnDownloadChanged()
    {
        App.RunOnUi(() =>
        {
            if (!_refreshTimer.IsRunning) _refreshTimer.Start();
        });
    }

    public void ActivateAndBringToFront()
    {
        _appWindow.Show();
        if (_appWindow.Presenter is OverlappedPresenter presenter && presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
    }

    public void RefreshLocalization()
    {
        UpdateTitleText();
        _pauseAllButton.Content = LocalizationService.Tr("Download.PauseAll");
        _resumeAllButton.Content = LocalizationService.Tr("Download.ResumeAll");
        Refresh();
    }

    private void UpdateTitleText()
    {
        var text = LocalizationService.Tr("Download.Title");
        Title = text;
        if (_titleText != null) _titleText.Text = text;
    }

    public void ApplyAppearance()
    {
        var settings = SettingsService.Instance.Settings;
        var backdropApplied = BackdropService.Apply(this, settings.Backdrop);
        ThemeService.Apply(_rootGrid, settings.Theme);
        ThemeService.ApplyCaptionButtonColors(_appWindow, _rootGrid);
        if (!backdropApplied)
        {
            _rootGrid.Background = settings.Theme == ThemeMode.Dark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 32, 32, 32))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 243, 243, 243));
        }
        else
        {
            _rootGrid.Background = null;
        }
        UpdateTitleText();
    }

    private void Refresh()
    {
        var tasks = DownloadService.Instance.GetTasks();
        var active = tasks.Count(t => t.IsActive);
        _summaryText.Text = string.Format(LocalizationService.Tr("Download.Summary"), tasks.Count, active);

        var aliveIds = new HashSet<string>(tasks.Select(t => t.Id));
        foreach (var id in _rows.Keys.Where(id => !aliveIds.Contains(id)).ToList())
        {
            _rowsPanel.Children.Remove(_rows[id].Root);
            _rows.Remove(id);
        }

        foreach (var task in tasks)
        {
            if (!_rows.TryGetValue(task.Id, out var row))
            {
                row = CreateRow(task);
                _rows[task.Id] = row;
                _rowsPanel.Children.Add(row.Root);
            }
            UpdateRow(row, task);
        }

        if (tasks.Count == 0)
        {
            if (_rowsPanel.Children.Count == 0)
            {
                _rowsPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Tr("Download.Empty"),
                    Opacity = 0.65,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 40, 0, 0)
                });
            }
        }
        else if (_rowsPanel.Children.Count > tasks.Count)
        {
            // 移除空状态提示
            for (var i = _rowsPanel.Children.Count - 1; i >= 0; i--)
            {
                if (_rowsPanel.Children[i] is TextBlock)
                    _rowsPanel.Children.RemoveAt(i);
            }
        }
    }

    private TaskRow CreateRow(DownloadTask task)
    {
        var border = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0),
            Padding = new Thickness(12)
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 第一行：文件名 + 百分比
        var fileName = new TextBlock
        {
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(fileName);

        var progressText = new TextBlock
        {
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(progressText, 1);
        grid.Children.Add(progressText);

        // 第二行：进度条
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 6,
            Margin = new Thickness(0, 8, 0, 6)
        };
        Grid.SetRow(progressBar, 1);
        Grid.SetColumnSpan(progressBar, 2);
        grid.Children.Add(progressBar);

        // 第三行：大小 + 状态
        var sizeText = new TextBlock { FontSize = 12, Opacity = 0.7 };
        Grid.SetRow(sizeText, 2);
        grid.Children.Add(sizeText);

        var statusText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(statusText, 2);
        Grid.SetColumn(statusText, 1);
        grid.Children.Add(statusText);

        border.Child = grid;

        // 右键菜单
        var flyout = new MenuFlyout();
        var pauseResume = new MenuFlyoutItem { Icon = UiHelpers.Icon(UiHelpers.GlyphPause, 14) };
        pauseResume.Click += (_, _) =>
        {
            var current = DownloadService.Instance.GetTasks().FirstOrDefault(t => t.Id == task.Id);
            if (current == null) return;
            if (current.CanPause) DownloadService.Instance.Pause(current);
            else if (current.CanResume) DownloadService.Instance.Resume(current);
        };
        var deleteItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Download.Delete"),
            Icon = UiHelpers.Icon(UiHelpers.GlyphDelete, 14)
        };
        deleteItem.Click += (_, _) =>
        {
            var current = DownloadService.Instance.GetTasks().FirstOrDefault(t => t.Id == task.Id);
            if (current != null) DownloadService.Instance.Remove(current);
        };
        var openDirItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Download.OpenDir"),
            Icon = UiHelpers.Icon(UiHelpers.GlyphFolder, 14)
        };
        openDirItem.Click += (_, _) =>
        {
            var current = DownloadService.Instance.GetTasks().FirstOrDefault(t => t.Id == task.Id);
            var path = current != null
                ? DownloadService.Instance.GetTempFilePath(current)
                : DataPathService.TempDir;
            UiHelpers.OpenFolder(path);
        };
        flyout.Items.Add(pauseResume);
        flyout.Items.Add(deleteItem);
        flyout.Items.Add(openDirItem);
        border.ContextFlyout = flyout;

        return new TaskRow
        {
            Root = border,
            FileName = fileName,
            ProgressText = progressText,
            SizeText = sizeText,
            StatusText = statusText,
            ProgressBar = progressBar,
            PauseResumeItem = pauseResume,
            DeleteItem = deleteItem,
            OpenDirItem = openDirItem
        };
    }

    private static void UpdateRow(TaskRow row, DownloadTask task)
    {
        row.FileName.Text = task.FileName;
        row.SizeText.Text = task.SizeText;
        row.ProgressBar.Value = task.Percent;
        row.ProgressBar.IsIndeterminate = task.Status == DownloadStatus.Downloading && task.TotalSize <= 0;
        row.ProgressText.Text = task.Status switch
        {
            DownloadStatus.Completed => "100%",
            DownloadStatus.Failed => LocalizationService.Tr("Download.Status.Failed"),
            DownloadStatus.Downloading when task.TotalSize > 0 => $"{task.Percent:0.0}%",
            _ => ""
        };

        var status = LocalizationService.Tr(task.StatusTextKey);
        if (task.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(task.ErrorMessage))
            status += ": " + task.ErrorMessage;
        if (task.Status == DownloadStatus.Downloading && task.TotalSize > 0)
            status = $"{status}  {task.Percent:0.0}%";
        row.StatusText.Text = status;

        var canPause = task.CanPause;
        row.PauseResumeItem.Text = LocalizationService.Tr(canPause ? "Download.Pause" : "Download.Resume");
        row.PauseResumeItem.Icon = UiHelpers.Icon(canPause ? UiHelpers.GlyphPause : UiHelpers.GlyphPlay, 14);
        row.PauseResumeItem.IsEnabled = task.CanPause || task.CanResume;
        row.DeleteItem.Text = LocalizationService.Tr("Download.Delete");
        row.OpenDirItem.Text = LocalizationService.Tr("Download.OpenDir");
    }

    private void ApplyWindowSize()
    {
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var scale = GetDpiForWindow(hwnd) / 96.0;
            var width = (int)Math.Round(760 * scale);
            var height = (int)Math.Round(560 * scale);
            _appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            _appWindow.Move(new Windows.Graphics.PointInt32(
                work.X + Math.Max(0, (work.Width - width) / 2),
                work.Y + Math.Max(0, (work.Height - height) / 2)));
        }
        catch
        {
            // 忽略
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
