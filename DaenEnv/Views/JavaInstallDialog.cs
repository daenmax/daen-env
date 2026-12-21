using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// “安装新 Java”弹窗：
/// - 列出当前厂商 java.json 中全部版本；
/// - 区分三种状态：未安装 / 已下载（temp 中有完整 zip）/ 已安装（已解压）；
/// - 未安装显示“下载”，已下载显示“安装”（解压到安装目录，zip 保留在 temp），
///   已安装显示“重新下载”；
/// - 只有点击“安装”时才需要管理员权限；无权限时会先关闭本弹窗再弹出提权询问。
/// </summary>
public sealed class JavaInstallDialog : ContentDialog
{
    private sealed class RowControls
    {
        public required Border Root;
        public required TextBlock StatusText;
        public required ProgressBar ProgressBar;
        public required Button ActionButton;
        public JavaDownload Download = null!;
    }

    private readonly JavaPage _page;
    private readonly string _vendorName;
    private readonly StackPanel _listPanel;

    private readonly Dictionary<string, RowControls> _rows = new();
    private readonly Dictionary<string, string> _installingStatus = new();
    private readonly Dictionary<string, string> _rowErrors = new();
    private readonly DispatcherQueueTimer _refreshTimer;
    private bool _closed;

    public JavaInstallDialog(JavaPage page, string vendorName, XamlRoot xamlRoot)
    {
        _page = page;
        _vendorName = vendorName;
        XamlRoot = xamlRoot;
        Title = string.Format(LocalizationService.Tr("Java.InstallDialog.Title"), vendorName);
        CloseButtonText = LocalizationService.Tr("Common.Close");
        DefaultButton = ContentDialogButton.Close;
        if (page.ActualTheme != ElementTheme.Default)
            RequestedTheme = page.ActualTheme;

        try
        {
            Resources["ContentDialogMaxWidth"] = 760.0;
            Resources["ContentDialogMinWidth"] = 620.0;
        }
        catch
        {
            // 忽略
        }

        var root = new StackPanel { Spacing = 8, MinWidth = 600 };
        root.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Java.InstallDialog.Sub"),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap
        });

        _listPanel = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 12, 0) };
        var scroller = new ScrollViewer
        {
            Content = _listPanel,
            MaxHeight = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        root.Children.Add(scroller);
        Content = root;

        _refreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(100);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => UpdateAllRows();

        DownloadService.Instance.Changed += OnDownloadChanged;
        JavaService.Instance.CatalogChanged += OnCatalogChanged;
        Closed += OnDialogClosed;

        RebuildList();

        if (!JavaService.Instance.HasLoaded)
        {
            _ = JavaService.Instance.EnsureCatalogLoadedAsync();
        }
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _closed = true;
        _refreshTimer.Stop();
        DownloadService.Instance.Changed -= OnDownloadChanged;
        JavaService.Instance.CatalogChanged -= OnCatalogChanged;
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
            if (_closed) return;
            RebuildList();
        });
    }

    private void RebuildList()
    {
        _rows.Clear();
        _listPanel.Children.Clear();

        var vendor = JavaService.Instance.FindVendor(_vendorName);
        if (vendor == null)
        {
            if (!JavaService.Instance.HasLoaded)
            {
                var loading = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Margin = new Thickness(0, 12, 0, 12)
                };
                loading.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
                loading.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Tr("Java.Loading"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                _listPanel.Children.Add(loading);
            }
            else
            {
                _listPanel.Children.Add(new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("Java.LoadError"),
                        JavaService.Instance.LastError),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                    Margin = new Thickness(0, 12, 0, 12)
                });
            }
            return;
        }

        foreach (var download in vendor.Downloads)
        {
            var row = CreateRow(download);
            _rows[download.Version] = row;
            _listPanel.Children.Add(row.Root);
        }

        UpdateAllRows();
    }

    private RowControls CreateRow(JavaDownload download)
    {
        var border = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush
                : null,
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

        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 4,
            Visibility = Visibility.Collapsed
        };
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

    /// <summary>判断 temp 中是否已有该版本的完整 zip</summary>
    private static bool IsDownloaded(JavaDownload download, List<DownloadTask> tasks, out string tempPath)
    {
        tempPath = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempPath)) return false;

        long length;
        try { length = new FileInfo(tempPath).Length; }
        catch { return false; }

        if (download.Size > 0) return length == download.Size;

        // java.json 未提供 size 时：用下载任务里记录的总大小或文件非空兜底
        var task = tasks.FirstOrDefault(t =>
            t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
            t.Status != DownloadStatus.Removed);
        if (task != null && task.TotalSize > 0) return length == task.TotalSize;
        return length > 0;
    }

    private void UpdateAllRows()
    {
        if (_closed) return;

        var installDir = _page.GetInstallDir();
        var installedVersions = new HashSet<string>(
            JavaService.Instance.ScanInstalled(_vendorName, installDir).Select(i => i.Version),
            StringComparer.OrdinalIgnoreCase);
        var tasks = DownloadService.Instance.GetTasks();
        var installStyle = Application.Current.Resources.TryGetValue("InstallActionButtonStyle", out var s1)
            ? s1 as Style : null;
        var redownloadStyle = Application.Current.Resources.TryGetValue("RedownloadActionButtonStyle", out var s2)
            ? s2 as Style : null;

        foreach (var (version, row) in _rows)
        {
            var download = row.Download;
            var installed = installedVersions.Contains(version);
            var downloaded = !installed && IsDownloaded(download, tasks, out _);
            var task = tasks.FirstOrDefault(t =>
                t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
                t.Status != DownloadStatus.Removed);

            if (_installingStatus.TryGetValue(version, out var statusKey))
            {
                row.StatusText.Text = LocalizationService.Tr(statusKey);
                row.ProgressBar.Visibility = Visibility.Visible;
                row.ProgressBar.IsIndeterminate = true;
                row.ActionButton.Style = null;
                row.ActionButton.Content = LocalizationService.Tr("Java.Button.Installing");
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
                row.ActionButton.Content = LocalizationService.Tr("Java.Button.Downloading");
                row.ActionButton.IsEnabled = false;
                continue;
            }

            if (installed)
            {
                row.StatusText.Text = LocalizationService.Tr("Java.Status.Installed");
                row.ProgressBar.IsIndeterminate = false;
                row.ProgressBar.Visibility = Visibility.Collapsed;
                row.ActionButton.Style = redownloadStyle;
                row.ActionButton.Content = LocalizationService.Tr("Java.Button.Redownload");
                row.ActionButton.IsEnabled = true;
                continue;
            }

            if (downloaded)
            {
                row.StatusText.Text = LocalizationService.Tr("Java.Status.Downloaded");
                row.ProgressBar.IsIndeterminate = false;
                row.ProgressBar.Visibility = Visibility.Collapsed;
                row.ActionButton.Style = installStyle;
                row.ActionButton.Content = LocalizationService.Tr("Java.Button.Install");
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
                row.ActionButton.Content = LocalizationService.Tr("Java.Button.Download");
                row.ActionButton.IsEnabled = true;
                continue;
            }

            row.StatusText.Text = LocalizationService.Tr("Java.Status.NotInstalled");
            row.ProgressBar.IsIndeterminate = false;
            row.ProgressBar.Visibility = Visibility.Collapsed;
            row.ActionButton.Style = null;
            row.ActionButton.Content = LocalizationService.Tr("Java.Button.Download");
            row.ActionButton.IsEnabled = true;
        }

        // 安装失败信息覆盖在状态文字上（直到用户重新操作该行）
        foreach (var (version, row) in _rows)
        {
            if (_rowErrors.TryGetValue(version, out var error) && !_installingStatus.ContainsKey(version))
            {
                row.StatusText.Text = error;
            }
        }
    }

    /// <summary>按钮点击：根据当前状态决定是下载/重新下载还是安装</summary>
    private async Task OnActionClickedAsync(JavaDownload download)
    {
        var installDir = _page.GetInstallDir();
        var installed = JavaService.Instance.ScanInstalled(_vendorName, installDir)
            .Any(i => i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase));
        var tasks = DownloadService.Instance.GetTasks();
        var downloaded = IsDownloaded(download, tasks, out _);

        _rowErrors.Remove(download.Version);

        // 未安装且 temp 中已有完整 zip → 进入安装流程
        if (!installed && downloaded)
        {
            await InstallAsync(download, installDir);
            return;
        }

        // 否则投递下载任务（已安装时先删除旧的完整任务与 temp 文件以强制重新下载）
        StartDownload(download, forceRedownload: installed);
    }

    private void StartDownload(JavaDownload download, bool forceRedownload)
    {
        if (forceRedownload)
        {
            var existing = DownloadService.Instance.GetTasks().FirstOrDefault(t =>
                t.Url.Equals(download.Url, StringComparison.OrdinalIgnoreCase) &&
                t.Status != DownloadStatus.Removed);
            if (existing != null && !existing.IsActive)
            {
                // Remove 会同步删除 temp 中的缓存文件
                DownloadService.Instance.Remove(existing);
            }
        }

        var autoInstall = !forceRedownload && SettingsService.Instance.Settings.AutoInstallAfterDownload;
        if (autoInstall)
        {
            // 通过下载完成回调自动安装：不依赖安装弹窗是否仍然打开，也不依赖界面刷新定时器。
            DownloadService.Instance.Enqueue(
                download.Url,
                download.FileName,
                download.Size,
                $"java:{_vendorName}:{download.Version}",
                _ => AutoInstallFromDownloadAsync(download));
        }
        else
        {
            DownloadService.Instance.Enqueue(
                download.Url,
                download.FileName,
                download.Size,
                $"java:{_vendorName}:{download.Version}");
        }

        App.RunOnUi(UpdateAllRows);
    }

    /// <summary>
    /// 下载完成后的自动安装（在后台线程执行）：
    /// 即使安装弹窗已关闭，只要设置了“下载完成后自动安装”，仍会继续安装并刷新页面/托盘通知。
    /// </summary>
    private async Task AutoInstallFromDownloadAsync(JavaDownload download)
    {
        if (!SettingsService.Instance.Settings.AutoInstallAfterDownload) return;
        var installDir = _page.GetInstallDir();
        if (JavaService.Instance.ScanInstalled(_vendorName, installDir).Any(i =>
                i.Version.Equals(download.Version, StringComparison.OrdinalIgnoreCase)))
            return;

        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempZip)) return;

        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installDir))
        {
            await RequestElevationOnUiAsync(download.Version, installDir);
            return;
        }

        SetInstallingStatus(download.Version, "Java.Status.Extracting");
        try
        {
            await JavaService.Instance.InstallFromZipAsync(tempZip, installDir, _vendorName, download.Version, _ =>
            {
                SetInstallingStatus(download.Version, "Java.Status.Extracting");
            });
            ClearInstallingStatus(download.Version);
            App.RunOnUi(() =>
            {
                _page.RefreshAll();
                if (!_closed) UpdateAllRows();
                App.Instance.ShowTrayNotification(
                    LocalizationService.Tr("Java.Install.SuccessTitle"),
                    string.Format(LocalizationService.Tr("Java.Install.SuccessMessage"), download.Version));
            });
        }
        catch (Exception ex)
        {
            ClearInstallingStatus(download.Version);
            var message = string.Format(LocalizationService.Tr("Java.Install.Failed"), ex.Message);
            App.RunOnUi(() =>
            {
                _rowErrors[download.Version] = message;
                if (!_closed) UpdateAllRows();
                _page.RefreshAll();
            });
            await ShowBackgroundErrorAsync(message);
        }
    }

    /// <summary>后台线程需要的提权对话框：切回 UI 线程关闭弹窗并弹出管理员权限提示</summary>
    private async Task RequestElevationOnUiAsync(string version, string installDir)
    {
        var tcs = new TaskCompletionSource();
        App.RunOnUi(async () =>
        {
            try
            {
                CloseDialogSilently();
                await Task.Delay(250);
                var root = App.Instance.MainWindow.RootXamlRoot ?? _page.PageXamlRoot;
                await AdminService.RequireAdminAsync(root, "install-java",
                    _vendorName, version, installDir);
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
                var root = App.Instance.MainWindow.RootXamlRoot ?? _page.PageXamlRoot;
                await ErrorDialogHelper.ShowCopyableAsync(
                    root, LocalizationService.Tr("Common.Error"), message);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
    }

    private void CloseDialogSilently()
    {
        _closed = true;
        _refreshTimer.Stop();
        DownloadService.Instance.Changed -= OnDownloadChanged;
        JavaService.Instance.CatalogChanged -= OnCatalogChanged;
        try { Hide(); } catch { /* 忽略 */ }
    }

    /// <summary>点击“安装”：把 temp 中的 zip 解压到安装目录（zip 保留在 temp）</summary>
    private async Task InstallAsync(JavaDownload download, string installDir)
    {
        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
        if (!File.Exists(tempZip))
        {
            UpdateAllRows();
            return;
        }

        // 无权限且非管理员：先关闭本弹窗，再弹提权询问（WinUI 同一时间只能开一个 ContentDialog）
        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installDir))
        {
            var root = _page.PageXamlRoot;
            _closed = true;
            _refreshTimer.Stop();
            DownloadService.Instance.Changed -= OnDownloadChanged;
            JavaService.Instance.CatalogChanged -= OnCatalogChanged;
            Hide();
            await Task.Delay(250);
            await AdminService.RequireAdminAsync(root, "install-java",
                _vendorName, download.Version, installDir);
            return;
        }

        SetInstallingStatus(download.Version, "Java.Status.Extracting");
        try
        {
            await JavaService.Instance.InstallFromZipAsync(tempZip, installDir, _vendorName, download.Version, status =>
            {
                SetInstallingStatus(download.Version, "Java.Status.Extracting");
            });

            ClearInstallingStatus(download.Version);
            App.RunOnUi(() =>
            {
                _page.RefreshAll();
                UpdateAllRows();
                App.Instance.ShowTrayNotification(
                    LocalizationService.Tr("Java.Install.SuccessTitle"),
                    string.Format(LocalizationService.Tr("Java.Install.SuccessMessage"), download.Version));
            });
        }
        catch (Exception ex)
        {
            ClearInstallingStatus(download.Version);
            App.RunOnUi(() =>
            {
                _rowErrors[download.Version] = string.Format(
                    LocalizationService.Tr("Java.Install.Failed"), ex.Message);
                ApplyErrorText(download.Version);
                UpdateAllRows();
                _page.RefreshAll();
            });
        }
    }

    private void ApplyErrorText(string version)
    {
        if (_rows.TryGetValue(version, out var row) && _rowErrors.TryGetValue(version, out var error))
        {
            row.StatusText.Text = error;
        }
    }

    private void SetInstallingStatus(string version, string statusKey)
    {
        App.RunOnUi(() =>
        {
            _installingStatus[version] = statusKey;
            UpdateAllRows();
        });
    }

    private void ClearInstallingStatus(string version)
    {
        App.RunOnUi(() =>
        {
            _installingStatus.Remove(version);
            UpdateAllRows();
        });
    }
}
