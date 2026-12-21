using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>“安装新 PostgreSQL”弹窗：下载 → 已下载 → 安装（解压 + initdb）/ 已安装重新下载</summary>
public sealed class PostgreSqlInstallDialog : ContentDialog
{
    private sealed class RowControls
    {
        public required Border Root;
        public required TextBlock StatusText;
        public required ProgressBar ProgressBar;
        public required Button ActionButton;
        public required PostgreSqlDownload Download;
    }

    private readonly PostgreSqlPage _page;
    private readonly XamlRoot _xamlRoot;
    private readonly StackPanel _listPanel;
    private readonly Dictionary<string, RowControls> _rows = new();
    private readonly Dictionary<string, string> _installingStatus = new();
    private readonly Dictionary<string, string> _rowErrors = new();
    private readonly DispatcherQueueTimer _refreshTimer;
    private bool _closed;

    public PostgreSqlInstallDialog(PostgreSqlPage page, XamlRoot xamlRoot)
    {
        _page = page;
        _xamlRoot = xamlRoot;
        XamlRoot = xamlRoot;
        Title = LocalizationService.Tr("PostgreSql.InstallDialog.Title");
        CloseButtonText = LocalizationService.Tr("Common.Close");
        DefaultButton = ContentDialogButton.Close;
        if (page.ActualTheme != ElementTheme.Default)
            RequestedTheme = page.ActualTheme;

        try
        {
            Resources["ContentDialogMaxWidth"] = 760.0;
            Resources["ContentDialogMinWidth"] = 620.0;
        }
        catch { /* 忽略 */ }

        var root = new StackPanel { Spacing = 8, MinWidth = 600 };
        root.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PostgreSql.InstallDialog.Sub"),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });

        _listPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 12, 0) };
        root.Children.Add(new ScrollViewer
        {
            Content = _listPanel,
            MaxHeight = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Content = root;

        _refreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => UpdateAllRows();

        DownloadService.Instance.Changed += OnDownloadChanged;
        PostgreSqlService.Instance.CatalogChanged += OnCatalogChanged;
        Closed += OnDialogClosed;

        RebuildList();
        if (!PostgreSqlService.Instance.HasLoaded)
            _ = PostgreSqlService.Instance.EnsureCatalogLoadedAsync();
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _closed = true;
        _refreshTimer.Stop();
        DownloadService.Instance.Changed -= OnDownloadChanged;
        PostgreSqlService.Instance.CatalogChanged -= OnCatalogChanged;
    }

    private void OnDownloadChanged()
    {
        App.RunOnUi(() =>
        {
            if (_closed) return;
            if (!_refreshTimer.IsRunning) _refreshTimer.Start();
        });
    }

    private void OnCatalogChanged()
    {
        App.RunOnUi(() =>
        {
            if (!_closed) RebuildList();
        });
    }

    private void RebuildList()
    {
        _rows.Clear();
        _listPanel.Children.Clear();
        var downloads = PostgreSqlService.Instance.GetDownloads();
        if (downloads.Count == 0)
        {
            if (!PostgreSqlService.Instance.HasLoaded)
            {
                var loading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 12) };
                loading.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
                loading.Children.Add(new TextBlock { Text = LocalizationService.Tr("PostgreSql.Loading"), VerticalAlignment = VerticalAlignment.Center });
                _listPanel.Children.Add(loading);
            }
            else
            {
                _listPanel.Children.Add(new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("PostgreSql.LoadError"), PostgreSqlService.Instance.LastError),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                    Margin = new Thickness(0, 12, 0, 12)
                });
            }
            return;
        }

        foreach (var download in downloads)
        {
            var row = CreateRow(download);
            _rows[download.Version] = row;
            _listPanel.Children.Add(row.Root);
        }
        UpdateAllRows();
    }

    private RowControls CreateRow(PostgreSqlDownload download)
    {
        var border = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush : null,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var infoRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        infoRow.Children.Add(new TextBlock
        {
            Text = download.Version,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var statusText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        infoRow.Children.Add(statusText);
        left.Children.Add(infoRow);
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, Visibility = Visibility.Collapsed };
        left.Children.Add(progressBar);
        grid.Children.Add(left);

        var button = new Button
        {
            MinWidth = 96,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        button.Click += async (_, _) => await OnActionClickedAsync(download);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        border.Child = grid;

        return new RowControls
        {
            Root = border,
            StatusText = statusText,
            ProgressBar = progressBar,
            ActionButton = button,
            Download = download
        };
    }

    private static bool IsDownloaded(PostgreSqlDownload download, List<DownloadTask> tasks)
    {
        var tempPath = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempPath)) return false;
        long length;
        try { length = new FileInfo(tempPath).Length; }
        catch { return false; }

        var task = tasks.FirstOrDefault(t =>
            t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
            t.Status != DownloadStatus.Removed);
        if (task != null && task.TotalSize > 0) return length == task.TotalSize;
        return length > 0;
    }

    private void UpdateAllRows()
    {
        if (_closed) return;

        var installedVersions = new HashSet<string>(
            PostgreSqlService.Instance.ScanInstalled().Select(i => i.Version),
            StringComparer.OrdinalIgnoreCase);
        var tasks = DownloadService.Instance.GetTasks();
        var installStyle = Application.Current.Resources.TryGetValue("InstallActionButtonStyle", out var s1) ? s1 as Style : null;
        var redownloadStyle = Application.Current.Resources.TryGetValue("RedownloadActionButtonStyle", out var s2) ? s2 as Style : null;

        foreach (var (version, row) in _rows)
        {
            var download = row.Download;
            var installed = installedVersions.Contains(version);
            var downloaded = !installed && IsDownloaded(download, tasks);
            var task = tasks.FirstOrDefault(t =>
                t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
                t.Status != DownloadStatus.Removed);

            if (_installingStatus.TryGetValue(version, out var statusKey))
            {
                row.StatusText.Text = LocalizationService.Tr(statusKey);
                row.ProgressBar.Visibility = Visibility.Visible;
                row.ProgressBar.IsIndeterminate = true;
                row.ActionButton.Style = null;
                row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Installing");
                row.ActionButton.IsEnabled = false;
                continue;
            }

            if (task != null && task.IsActive)
            {
                var percentText = task.TotalSize > 0 ? $" {task.Percent:0.0}%" : "";
                row.StatusText.Text = LocalizationService.Tr(task.StatusTextKey) + percentText;
                row.ProgressBar.Visibility = Visibility.Visible;
                row.ProgressBar.IsIndeterminate = task.Status == DownloadStatus.Downloading && task.TotalSize <= 0;
                row.ProgressBar.Value = task.Percent;
                row.ActionButton.Style = null;
                row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Downloading");
                row.ActionButton.IsEnabled = false;
                continue;
            }

            if (installed)
            {
                row.StatusText.Text = LocalizationService.Tr("MySql.Status.Installed");
                row.ProgressBar.IsIndeterminate = false;
                row.ProgressBar.Visibility = Visibility.Collapsed;
                row.ActionButton.Style = redownloadStyle;
                row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Redownload");
                row.ActionButton.IsEnabled = true;
                continue;
            }

            if (downloaded)
            {
                row.StatusText.Text = LocalizationService.Tr("MySql.Status.Downloaded");
                row.ProgressBar.IsIndeterminate = false;
                row.ProgressBar.Visibility = Visibility.Collapsed;
                row.ActionButton.Style = installStyle;
                row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Install");
                row.ActionButton.IsEnabled = true;
                continue;
            }

            if (task != null && (task.Status == DownloadStatus.Paused || task.Status == DownloadStatus.Failed))
            {
                var suffix = task.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(task.ErrorMessage)
                    ? ": " + task.ErrorMessage
                    : (task.TotalSize > 0 ? $" {task.Percent:0.0}%" : "");
                row.StatusText.Text = LocalizationService.Tr(task.StatusTextKey) + suffix;
                row.ProgressBar.IsIndeterminate = false;
                row.ProgressBar.Value = task.Percent;
                row.ProgressBar.Visibility = task.DownloadedSize > 0 ? Visibility.Visible : Visibility.Collapsed;
                row.ActionButton.Style = null;
                row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Download");
                row.ActionButton.IsEnabled = true;
                continue;
            }

            row.StatusText.Text = LocalizationService.Tr("MySql.Status.NotInstalled");
            row.ProgressBar.IsIndeterminate = false;
            row.ProgressBar.Visibility = Visibility.Collapsed;
            row.ActionButton.Style = null;
            row.ActionButton.Content = LocalizationService.Tr("MySql.Button.Download");
            row.ActionButton.IsEnabled = true;
        }

        foreach (var (version, row) in _rows)
        {
            if (_rowErrors.TryGetValue(version, out var error) && !_installingStatus.ContainsKey(version))
                row.StatusText.Text = error;
        }
    }

    private async Task OnActionClickedAsync(PostgreSqlDownload download)
    {
        var installed = PostgreSqlService.Instance.ScanInstalled()
            .Any(i => i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase));
        var tasks = DownloadService.Instance.GetTasks();
        var downloaded = IsDownloaded(download, tasks);
        _rowErrors.Remove(download.Version);

        if (!installed && downloaded)
        {
            await InstallAsync(download);
            return;
        }
        StartDownload(download, forceRedownload: installed);
    }

    private void StartDownload(PostgreSqlDownload download, bool forceRedownload)
    {
        if (forceRedownload)
        {
            var existing = DownloadService.Instance.GetTasks().FirstOrDefault(t =>
                t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
                t.Status != DownloadStatus.Removed);
            if (existing != null && !existing.IsActive)
                DownloadService.Instance.Remove(existing);
        }

        var autoInstall = !forceRedownload && SettingsService.Instance.Settings.AutoInstallAfterDownload;
        if (autoInstall)
        {
            // 通过下载完成回调自动安装：不依赖安装弹窗是否仍然打开，也不依赖界面刷新定时器。
            DownloadService.Instance.Enqueue(
                download.Url,
                download.FileName,
                0,
                $"postgresql:{download.Version}",
                _ => AutoInstallFromDownloadAsync(download));
        }
        else
        {
            DownloadService.Instance.Enqueue(
                download.Url,
                download.FileName,
                0,
                $"postgresql:{download.Version}");
        }
        App.RunOnUi(UpdateAllRows);
    }

    /// <summary>
    /// 下载完成后的自动安装（在后台线程执行）：
    /// 即使安装弹窗已关闭，只要设置了“下载完成后自动安装”，仍会继续安装并刷新页面/托盘通知。
    /// </summary>
    private async Task AutoInstallFromDownloadAsync(PostgreSqlDownload download)
    {
        if (!SettingsService.Instance.Settings.AutoInstallAfterDownload) return;
        if (PostgreSqlService.Instance.ScanInstalled().Any(i =>
                i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase)))
            return;

        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempZip)) return;

        var installRoot = PostgreSqlService.Instance.ResolveInstallRoot();
        if (string.IsNullOrEmpty(installRoot))
        {
            await ShowBackgroundErrorAsync(string.Format(
                LocalizationService.Tr("PostgreSql.Install.Failed"),
                LocalizationService.Tr("Db.InstallDirRequired.Title")));
            return;
        }

        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installRoot))
        {
            await RequestElevationOnUiAsync(download.Version, installRoot);
            return;
        }

        SetInstallingStatus(download.Version, "PostgreSql.Status.Extracting");
        try
        {
            await PostgreSqlService.Instance.InstallAsync(
                download.Version, tempZip, installRoot,
                statusKey => SetInstallingStatus(download.Version, statusKey));
            ClearInstallingStatus(download.Version);
            App.RunOnUi(() =>
            {
                _page.RefreshNow();
                if (!_closed) UpdateAllRows();
                App.Instance.ShowTrayNotification(
                    LocalizationService.Tr("PostgreSql.Install.SuccessTitle"),
                    string.Format(LocalizationService.Tr("PostgreSql.Install.SuccessMessage"), download.Version));
            });
        }
        catch (Exception ex)
        {
            ClearInstallingStatus(download.Version);
            var message = string.Format(LocalizationService.Tr("PostgreSql.Install.Failed"), ex.Message);
            App.RunOnUi(() =>
            {
                _rowErrors[download.Version] = message;
                if (!_closed) UpdateAllRows();
                _page.RefreshNow();
            });
            await ShowBackgroundErrorAsync(message);
        }
    }

    /// <summary>后台线程需要的提权对话框：切回 UI 线程关闭弹窗并弹出管理员权限提示</summary>
    private async Task RequestElevationOnUiAsync(string version, string installRoot)
    {
        var tcs = new TaskCompletionSource();
        App.RunOnUi(async () =>
        {
            try
            {
                CloseDialogSilently();
                await Task.Delay(250);
                var root = App.Instance.MainWindow.RootXamlRoot ?? _xamlRoot;
                await AdminService.RequireAdminAsync(root, "install-postgresql", version, installRoot);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
    }

    /// <summary>后台线程的错误提示对话框</summary>
    private async Task ShowBackgroundErrorAsync(string message)
    {
        var tcs = new TaskCompletionSource();
        App.RunOnUi(async () =>
        {
            try
            {
                CloseDialogSilently();
                await Task.Delay(250);
                var root = App.Instance.MainWindow.RootXamlRoot ?? _xamlRoot;
                await ErrorDialogHelper.ShowCopyableAsync(
                    root, LocalizationService.Tr("PostgreSql.InstallFailed.Title"), message);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
    }

    private async Task InstallAsync(PostgreSqlDownload download)
    {
        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempZip))
        {
            UpdateAllRows();
            return;
        }

        var installRoot = PostgreSqlService.Instance.ResolveInstallRoot();
        if (string.IsNullOrEmpty(installRoot))
        {
            await ShowInstallErrorAsync(string.Format(
                LocalizationService.Tr("PostgreSql.Install.Failed"),
                LocalizationService.Tr("Db.InstallDirRequired.Title")));
            return;
        }

        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installRoot))
        {
            var root = _xamlRoot;
            CloseDialogSilently();
            await Task.Delay(250);
            await AdminService.RequireAdminAsync(root, "install-postgresql", download.Version, installRoot);
            return;
        }

        SetInstallingStatus(download.Version, "PostgreSql.Status.Extracting");
        try
        {
            await PostgreSqlService.Instance.InstallAsync(
                download.Version, tempZip, installRoot,
                statusKey => SetInstallingStatus(download.Version, statusKey));
            ClearInstallingStatus(download.Version);
            App.RunOnUi(() =>
            {
                _page.RefreshNow();
                UpdateAllRows();
                App.Instance.ShowTrayNotification(
                    LocalizationService.Tr("PostgreSql.Install.SuccessTitle"),
                    string.Format(LocalizationService.Tr("PostgreSql.Install.SuccessMessage"), download.Version));
            });
        }
        catch (Exception ex)
        {
            _installingStatus.Remove(download.Version);
            var message = string.Format(LocalizationService.Tr("PostgreSql.Install.Failed"), ex.Message);
            _rowErrors[download.Version] = message;
            if (!_closed) UpdateAllRows();
            _page.RefreshNow();
            await ShowInstallErrorAsync(message);
        }
    }

    private void CloseDialogSilently()
    {
        _closed = true;
        _refreshTimer.Stop();
        DownloadService.Instance.Changed -= OnDownloadChanged;
        PostgreSqlService.Instance.CatalogChanged -= OnCatalogChanged;
        try { Hide(); } catch { /* 忽略 */ }
    }

    private async Task ShowInstallErrorAsync(string message)
    {
        CloseDialogSilently();
        await Task.Delay(250);
        await ErrorDialogHelper.ShowCopyableAsync(
            _xamlRoot, LocalizationService.Tr("PostgreSql.InstallFailed.Title"), message);
    }

    private void SetInstallingStatus(string version, string statusKey)
    {
        App.RunOnUi(() =>
        {
            if (_closed) return;
            _installingStatus[version] = statusKey;
            UpdateAllRows();
        });
    }

    private void ClearInstallingStatus(string version)
    {
        App.RunOnUi(() =>
        {
            _installingStatus.Remove(version);
            if (!_closed) UpdateAllRows();
        });
    }
}
