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
    private readonly WindowIconHelper.IconHandles? _windowIcon;
    private readonly Grid _rootGrid;
    private readonly TextBlock _titleText;
    private readonly Image _titleIcon;
    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _summaryText;
    private readonly Button _pauseAllButton;
    private readonly Button _resumeAllButton;
    private readonly Button _clearButton;
    private readonly TextBlock _activeTabLabel;
    private readonly TextBlock _completedTabLabel;
    private readonly Border _activeTabIndicator;
    private readonly Border _completedTabIndicator;
    private readonly DispatcherQueueTimer _refreshTimer;
    private readonly Dictionary<string, TaskRow> _rows = new();
    private string _lastOrderSignature = "";
    private bool _clearDialogShowing;

    /// <summary>下载管理器分类标签页</summary>
    private enum DownloadTab
    {
        /// <summary>下载中（包含排队/下载/暂停/失败等未完成任务）</summary>
        Active,

        /// <summary>已完成</summary>
        Completed
    }

    private DownloadTab _currentTab = DownloadTab.Active;

    private sealed class TaskRow
    {
        public required Border Root;
        public required TextBlock FileName;
        public required TextBlock ProgressText;
        public required TextBlock SizeText;
        public required TextBlock StatusText;
        public required TextBlock UrlText;
        public required TextBlock NetworkText;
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
        _windowIcon = WindowIconHelper.Apply(this);

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) }); // 标题栏
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 分类标签
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 工具栏
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 列表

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

        // 分类标签页：下载中 | 已完成
        var tabBar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(30, 128, 128, 128))
        };
        var tabPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            Padding = new Thickness(8, 4, 8, 0)
        };
        var activeTabButton = CreateTabButton(out _activeTabLabel, out _activeTabIndicator,
            () => SelectTab(DownloadTab.Active));
        var completedTabButton = CreateTabButton(out _completedTabLabel, out _completedTabIndicator,
            () => SelectTab(DownloadTab.Completed));
        tabPanel.Children.Add(activeTabButton);
        tabPanel.Children.Add(completedTabButton);
        tabBar.Child = tabPanel;
        Grid.SetRow(tabBar, 1);
        _rootGrid.Children.Add(tabBar);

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
        _clearButton = new Button { Content = LocalizationService.Tr("Download.Clear") };
        _clearButton.Click += async (_, _) => await ShowClearDialogAsync();
        buttons.Children.Add(_pauseAllButton);
        buttons.Children.Add(_resumeAllButton);
        buttons.Children.Add(_clearButton);
        Grid.SetColumn(buttons, 1);
        toolbarGrid.Children.Add(buttons);
        toolbar.Child = toolbarGrid;
        Grid.SetRow(toolbar, 2);
        _rootGrid.Children.Add(toolbar);

        // 任务列表
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _rowsPanel = new StackPanel { Padding = new Thickness(16, 12, 16, 16), Spacing = 8 };
        scroller.Content = _rowsPanel;
        Grid.SetRow(scroller, 3);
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

        UpdateTabsLocalization();
        ApplyWindowSize();
        ApplyAppearance();
        Refresh();
        _ = LoadTitleIconAsync();
    }

    /// <summary>创建分类标签按钮（文字 + 底部蓝色指示条）</summary>
    private Button CreateTabButton(out TextBlock label, out Border indicator, Action onClick)
    {
        label = new TextBlock
        {
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        indicator = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        var content = new StackPanel { Spacing = 3 };
        content.Children.Add(label);
        content.Children.Add(indicator);

        var button = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 7, 12, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            VerticalContentAlignment = VerticalAlignment.Bottom
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private void SelectTab(DownloadTab tab)
    {
        if (_currentTab == tab) return;
        _currentTab = tab;
        _lastOrderSignature = "";
        UpdateTabVisual();
        Refresh();
    }

    private void UpdateTabsLocalization()
    {
        _activeTabLabel.Text = LocalizationService.Tr("Download.Tab.Active");
        _completedTabLabel.Text = LocalizationService.Tr("Download.Tab.Completed");
        UpdateTabVisual();
    }

    private void UpdateTabVisual()
    {
        var active = _currentTab == DownloadTab.Active;
        var accent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212));
        var transparent = new SolidColorBrush(Colors.Transparent);
        _activeTabIndicator.Background = active ? accent : transparent;
        _completedTabIndicator.Background = active ? transparent : accent;
        _activeTabLabel.FontWeight = active
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
        _completedTabLabel.FontWeight = active
            ? Microsoft.UI.Text.FontWeights.Normal
            : Microsoft.UI.Text.FontWeights.SemiBold;
        _activeTabLabel.Opacity = active ? 1.0 : 0.7;
        _completedTabLabel.Opacity = active ? 0.7 : 1.0;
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
        _clearButton.Content = LocalizationService.Tr("Download.Clear");
        UpdateTabsLocalization();
        _lastOrderSignature = "";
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

    private async Task ShowClearDialogAsync()
    {
        if (_clearDialogShowing) return;
        var tasks = DownloadService.Instance.GetTasks();
        if (tasks.Count == 0) return;

        _clearDialogShowing = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = _rootGrid.XamlRoot,
                Title = LocalizationService.Tr("Download.ClearDialog.Title"),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("Download.ClearDialog.Message"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = LocalizationService.Tr("Download.ClearDialog.ClearAndDelete"),
                SecondaryButtonText = LocalizationService.Tr("Download.ClearDialog.ClearOnly"),
                CloseButtonText = LocalizationService.Tr("Common.Cancel"),
                DefaultButton = ContentDialogButton.Close
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
                DownloadService.Instance.ClearAll(deleteTempFiles: true);
            else if (result == ContentDialogResult.Secondary)
                DownloadService.Instance.ClearAll(deleteTempFiles: false);
        }
        catch
        {
            // 忽略
        }
        finally
        {
            _clearDialogShowing = false;
        }
    }

    private void Refresh()
    {
        var allTasks = DownloadService.Instance.GetTasks();
        _clearButton.IsEnabled = allTasks.Count > 0;
        var activeCount = allTasks.Count(t => t.IsActive);
        _summaryText.Text = string.Format(LocalizationService.Tr("Download.Summary"), allTasks.Count, activeCount);

        var showActiveActions = _currentTab == DownloadTab.Active;
        _pauseAllButton.Visibility = showActiveActions ? Visibility.Visible : Visibility.Collapsed;
        _resumeAllButton.Visibility = showActiveActions ? Visibility.Visible : Visibility.Collapsed;

        // 最新下载的任务排最上（任务列表按创建顺序追加，倒序即最新在前）
        var ordered = Enumerable.Reverse(allTasks);
        var filtered = (_currentTab == DownloadTab.Active
                ? ordered.Where(t => t.Status != DownloadStatus.Completed)
                : ordered.Where(t => t.Status == DownloadStatus.Completed))
            .ToList();

        var signature = string.Join("|", filtered.Select(t => t.Id));
        if (signature != _lastOrderSignature)
        {
            _lastOrderSignature = signature;
            _rows.Clear();
            _rowsPanel.Children.Clear();

            if (filtered.Count == 0)
            {
                _rowsPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Tr(_currentTab == DownloadTab.Active
                        ? "Download.EmptyActive"
                        : "Download.EmptyCompleted"),
                    Opacity = 0.65,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 40, 0, 0)
                });
                return;
            }

            foreach (var task in filtered)
            {
                var row = CreateRow(task);
                _rows[task.Id] = row;
                UpdateRow(row, task);
                _rowsPanel.Children.Add(row.Root);
            }
            return;
        }

        foreach (var task in filtered)
        {
            if (_rows.TryGetValue(task.Id, out var row))
                UpdateRow(row, task);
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

        // 第四行：实际下载地址（含 GitHub 加速前缀）
        var urlText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.6,
            Margin = new Thickness(0, 8, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetRow(urlText, 3);
        Grid.SetColumnSpan(urlText, 2);
        grid.Children.Add(urlText);

        // 第五行：使用的网络方式（代理 / GitHub 加速 / 直连）
        var networkText = new TextBlock
        {
            FontSize = 11,
            Opacity = 0.6,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        Grid.SetRow(networkText, 4);
        Grid.SetColumnSpan(networkText, 2);
        grid.Children.Add(networkText);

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
            UrlText = urlText,
            NetworkText = networkText,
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

        // 下载地址与网络方式（优先级：任务开始下载时快照 > 当前设置/规则）
        var displayUrl = string.IsNullOrWhiteSpace(task.ResolvedUrl)
            ? UrlService.Resolve(task.Url)
            : task.ResolvedUrl;
        row.UrlText.Text = string.Format(LocalizationService.Tr("Download.Field.Url"), displayUrl);
        ToolTipService.SetToolTip(row.UrlText, displayUrl);
        row.NetworkText.Text = string.Format(
            LocalizationService.Tr("Download.Field.Network"), DescribeNetwork(task));
        ToolTipService.SetToolTip(row.NetworkText, row.NetworkText.Text);

        var canPause = task.CanPause;
        row.PauseResumeItem.Text = LocalizationService.Tr(canPause ? "Download.Pause" : "Download.Resume");
        row.PauseResumeItem.Icon = UiHelpers.Icon(canPause ? UiHelpers.GlyphPause : UiHelpers.GlyphPlay, 14);
        row.PauseResumeItem.IsEnabled = task.CanPause || task.CanResume;
        row.DeleteItem.Text = LocalizationService.Tr("Download.Delete");
        row.OpenDirItem.Text = LocalizationService.Tr("Download.OpenDir");
    }

    /// <summary>生成当前任务使用的网络方式描述（代理 / GitHub 加速 / 直连）</summary>
    private static string DescribeNetwork(DownloadTask task)
    {
        var settings = SettingsService.Instance.Settings;
        var hasSnapshot = task.DownloadProxyMode.HasValue;
        var mode = hasSnapshot ? task.DownloadProxyMode!.Value : settings.ProxyMode;
        var host = hasSnapshot ? task.DownloadProxyHost : settings.ProxyHost;
        var port = hasSnapshot ? task.DownloadProxyPort : settings.ProxyPort;

        var accelerated = hasSnapshot
            ? task.DownloadUsedGitHubAccelerator
            : settings.ProxyMode == ProxyMode.None &&
              settings.UseGitHubAccelerator &&
              UrlService.Resolve(task.Url).StartsWith(UrlService.GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase) &&
              !task.Url.StartsWith(UrlService.GitHubProxyPrefix, StringComparison.OrdinalIgnoreCase);

        if (accelerated)
            return LocalizationService.Tr("Download.Network.GitHubAccelerator");

        var endpoint = string.IsNullOrWhiteSpace(host) ? "-" : $"{host}:{port}";
        return mode switch
        {
            ProxyMode.System => LocalizationService.Tr("Download.Network.SystemProxy"),
            ProxyMode.Http => string.Format(LocalizationService.Tr("Download.Network.HttpProxy"), endpoint),
            ProxyMode.Socks5 => string.Format(LocalizationService.Tr("Download.Network.Socks5Proxy"), endpoint),
            _ => LocalizationService.Tr("Download.Network.NoProxy")
        };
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
