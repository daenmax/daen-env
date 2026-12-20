using System.Text;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 文件服务器 - MinIO 页面：
/// - 未安装：显示固定版本安装卡片（下载 → 已下载 → 安装 / 重新下载流程）；
/// - 已安装：显示运行状态、API/控制台地址、端口、账号密钥、数据目录、安装目录；
///   支持启动/停止、卸载、常用配置、修改配置文件、查看日志、复制连接信息、打开目录；
/// - 固定仅支持 RELEASE.2025-04-22T22-12-26Z（保留完整旧版控制台的最后版本）。
/// </summary>
public sealed class MinioPage : UserControl
{
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly DispatcherQueueTimer _copyTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
    private StackPanel _detailPanel = null!;
    private TextBlock _copyStatus = null!;

    private string _viewMode = "";
    private string _lastSignature = "";
    private bool _pageLoaded;
    private bool _operationBusy;
    private string _busyStatusKey = "";
    private volatile bool _installing;
    private string _installStatusKey = "";
    private string _installError = "";

    // 未安装视图中的可复用控件（仅更新文本/进度，不反复重建）
    private TextBlock? _installStatusText;
    private ProgressBar? _installProgressBar;
    private Button? _installActionButton;
    private TextBlock? _installErrorText;

    public MinioPage()
    {
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _operationBusy || _installing) return;
            RefreshView(false);
        };

        _copyTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _copyTimer.Interval = TimeSpan.FromSeconds(2.5);
        _copyTimer.Tick += (_, _) =>
        {
            _copyTimer.Stop();
            if (_copyStatus != null) _copyStatus.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshView(true);
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };

        MinioService.Instance.StateChanged += OnServiceChanged;
        MinioService.Instance.ConfigChanged += OnServiceChanged;
        DownloadService.Instance.Changed += OnDownloadChanged;
        BuildUi();
    }

    private void OnServiceChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_operationBusy && !_installing)
                RefreshView(false);
        });
    }

    private void OnDownloadChanged()
    {
        App.RunOnUi(() =>
        {
            if (!_pageLoaded) return;
            if (_viewMode == "install")
                UpdateInstallControls();
            else if (!MinioService.Instance.IsInstalled)
                RefreshView(false);
        });
    }

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部：图标 + 标题 + 说明 + 官网 =====
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadIconAsync(iconImage, IconHelper.IconMinioResource);
        header.Children.Add(iconImage);
        header.Children.Add(new TextBlock
        {
            Text = MinioDefaults.ProtocolName,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Minio.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });

        var linkButton = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = UiHelpers.Icon(UiHelpers.GlyphOpen, 14)
        };
        ToolTipService.SetToolTip(linkButton, LocalizationService.Tr("Minio.OpenWebsite"));
        linkButton.Click += (_, _) => OpenWebsite();
        header.Children.Add(linkButton);
        headerGrid.Children.Add(header);

        _copyStatus = new TextBlock
        {
            Text = LocalizationService.Tr("FileServer.Copied"),
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.Green),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(_copyStatus, 2);
        headerGrid.Children.Add(_copyStatus);
        _root.Children.Add(headerGrid);

        // ===== 主体（滚动，右侧留出滚动条空间） =====
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _detailPanel = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(0, 0, 16, 0)
        };
        scroller.Content = _detailPanel;
        Grid.SetRow(scroller, 1);
        _root.Children.Add(scroller);
        Content = _root;
    }

    private async Task LoadIconAsync(Image target, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null) target.Source = bitmap;
    }

    private static void OpenWebsite()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = MinioDefaults.WebsiteUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // 忽略
        }
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        if (_detailPanel == null) return;
        RefreshView(true);
    }

    public void RefreshLocalization()
    {
        BuildUi();
        _viewMode = "";
        _lastSignature = "";
        RefreshView(true);
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    #region 视图切换

    private void RefreshView(bool force)
    {
        if (_detailPanel == null) return;

        var installed = MinioService.Instance.ScanInstalled().FirstOrDefault();
        if (installed == null)
        {
            if (force || _viewMode != "install")
            {
                _viewMode = "install";
                _lastSignature = "";
                BuildInstallView();
            }
            UpdateInstallControls();
            return;
        }

        var signature = ComputeSignature(installed);
        if (!force && _viewMode == "installed" && signature == _lastSignature) return;

        _viewMode = "installed";
        _lastSignature = signature;
        _installStatusText = null;
        _installProgressBar = null;
        _installActionButton = null;
        _installErrorText = null;
        BuildInstalledView(installed);
    }

    private static string ComputeSignature(InstalledMinio inst)
    {
        var service = MinioService.Instance;
        return $"{inst.InstallPath}|{inst.IsRunning}|{service.BindAddress}|{service.ApiPort}|" +
               $"{service.ConsolePort}|{service.DataDirectory}|{service.AccessKey}|{service.SecretKey}|" +
               $"{service.ConfigPath}|{service.LogPath}";
    }

    #endregion

    #region 未安装视图：下载与安装

    private void BuildInstallView()
    {
        _detailPanel.Children.Clear();

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var stack = new StackPanel { Spacing = 12 };

        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Minio.Install.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var installRoot = MinioService.Instance.ResolveInstallRoot();
        var infoGrid = new Grid();
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddField(infoGrid, 0, 0, LocalizationService.Tr("Minio.Install.Version"),
            MinioDefaults.Version, selectable: true);
        AddField(infoGrid, 0, 1, LocalizationService.Tr("Minio.Install.InstallDir"),
            string.IsNullOrEmpty(installRoot)
                ? LocalizationService.Tr("Minio.Install.DirUnset")
                : installRoot,
            selectable: !string.IsNullOrEmpty(installRoot));
        stack.Children.Add(infoGrid);

        if (string.IsNullOrEmpty(installRoot))
        {
            var warnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            warnRow.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("Db.InstallDirRequired.Message"),
                    MinioDefaults.ProtocolName),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var goSettings = new Button
            {
                Content = LocalizationService.Tr("Db.InstallDirRequired.GoSettings"),
                FontSize = 12,
                Padding = new Thickness(8, 2, 8, 2)
            };
            goSettings.Click += (_, _) => App.Instance.ShowSettingsWindow("Data");
            warnRow.Children.Add(goSettings);
            stack.Children.Add(warnRow);
        }

        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Minio.VersionNote"),
            FontSize = 12,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap
        });

        // 状态 + 进度 + 操作按钮
        var statusRow = new Grid();
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusLeft = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        _installStatusText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap
        };
        _installProgressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 4,
            Visibility = Visibility.Collapsed
        };
        statusLeft.Children.Add(_installStatusText);
        statusLeft.Children.Add(_installProgressBar);
        statusRow.Children.Add(statusLeft);

        _installActionButton = new Button
        {
            MinWidth = 110,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        _installActionButton.Click += async (_, _) => await OnInstallActionClickedAsync();
        Grid.SetColumn(_installActionButton, 1);
        statusRow.Children.Add(_installActionButton);
        stack.Children.Add(statusRow);

        _installErrorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
            Visibility = Visibility.Collapsed
        };
        stack.Children.Add(_installErrorText);

        card.Child = stack;
        _detailPanel.Children.Add(card);
        UpdateInstallControls();
    }

    private void UpdateInstallControls()
    {
        if (_installStatusText == null || _installProgressBar == null || _installActionButton == null)
            return;

        var service = MinioService.Instance;
        var task = service.FindDownloadTask();
        var downloaded = service.IsDownloaded();
        var installStyle = Application.Current.Resources.TryGetValue("InstallActionButtonStyle", out var style)
            ? style as Style
            : null;

        if (_installing)
        {
            _installStatusText.Text = LocalizationService.Tr(
                string.IsNullOrEmpty(_installStatusKey) ? "Minio.Status.Installing" : _installStatusKey);
            _installProgressBar.IsIndeterminate = true;
            _installProgressBar.Visibility = Visibility.Visible;
            _installActionButton.Style = null;
            _installActionButton.Content = LocalizationService.Tr("MySql.Button.Installing");
            _installActionButton.IsEnabled = false;
        }
        else if (task != null && task.IsActive)
        {
            var percentText = task.TotalSize > 0 ? $" {task.Percent:0.0}%" : "";
            _installStatusText.Text = LocalizationService.Tr(task.StatusTextKey) + percentText;
            _installProgressBar.Visibility = Visibility.Visible;
            _installProgressBar.IsIndeterminate =
                task.Status == DownloadStatus.Downloading && task.TotalSize <= 0;
            _installProgressBar.Value = task.Percent;
            _installActionButton.Style = null;
            _installActionButton.Content = LocalizationService.Tr("MySql.Button.Downloading");
            _installActionButton.IsEnabled = false;
        }
        else if (downloaded)
        {
            _installStatusText.Text = LocalizationService.Tr("MySql.Status.Downloaded");
            _installProgressBar.IsIndeterminate = false;
            _installProgressBar.Visibility = Visibility.Collapsed;
            _installActionButton.Style = installStyle;
            _installActionButton.Content = LocalizationService.Tr("MySql.Button.Install");
            _installActionButton.IsEnabled = true;
        }
        else if (task != null && (task.Status == DownloadStatus.Paused || task.Status == DownloadStatus.Failed))
        {
            var suffix = task.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(task.ErrorMessage)
                ? ": " + task.ErrorMessage
                : (task.TotalSize > 0 ? $" {task.Percent:0.0}%" : "");
            _installStatusText.Text = LocalizationService.Tr(task.StatusTextKey) + suffix;
            _installProgressBar.IsIndeterminate = false;
            _installProgressBar.Value = task.Percent;
            _installProgressBar.Visibility =
                task.DownloadedSize > 0 ? Visibility.Visible : Visibility.Collapsed;
            _installActionButton.Style = null;
            _installActionButton.Content = LocalizationService.Tr("MySql.Button.Download");
            _installActionButton.IsEnabled = true;
        }
        else
        {
            _installStatusText.Text = LocalizationService.Tr("MySql.Status.NotInstalled");
            _installProgressBar.IsIndeterminate = false;
            _installProgressBar.Visibility = Visibility.Collapsed;
            _installActionButton.Style = null;
            _installActionButton.Content = LocalizationService.Tr("MySql.Button.Download");
            _installActionButton.IsEnabled = true;
        }

        if (_installErrorText != null)
        {
            _installErrorText.Text = _installError;
            _installErrorText.Visibility = string.IsNullOrWhiteSpace(_installError)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private async Task OnInstallActionClickedAsync()
    {
        if (_installing) return;

        var service = MinioService.Instance;
        if (service.IsDownloaded())
        {
            _installError = "";
            var installRoot = await EnsureInstallRootAsync();
            if (string.IsNullOrEmpty(installRoot)) return;

            if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installRoot))
            {
                await AdminService.RequireAdminAsync(
                    XamlRoot, "install-minio", MinioDefaults.Version, installRoot);
                return;
            }

            await InstallFromTempAsync(installRoot);
            return;
        }

        if (string.IsNullOrEmpty(await EnsureInstallRootAsync())) return;

        _installError = "";
        // 下载完成回调中再判断“自动安装”设置，避免弹窗/设置中途变化导致不生效
        service.EnqueueDownload(OnDownloadCompletedAsync);
        UpdateInstallControls();
    }

    private async Task<string> EnsureInstallRootAsync()
    {
        var root = MinioService.Instance.ResolveInstallRoot();
        if (!string.IsNullOrEmpty(root)) return root;

        if (XamlRoot != null)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = LocalizationService.Tr("Db.InstallDirRequired.Title"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("Db.InstallDirRequired.Message"),
                        MinioDefaults.ProtocolName),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = LocalizationService.Tr("Db.InstallDirRequired.GoSettings"),
                CloseButtonText = LocalizationService.Tr("Common.Close"),
                DefaultButton = ContentDialogButton.Primary
            };
            try
            {
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    App.Instance.ShowSettingsWindow("Data");
            }
            catch
            {
                // 忽略
            }
        }
        return "";
    }

    private async Task InstallFromTempAsync(string installRoot)
    {
        if (_installing) return;

        _installing = true;
        _installStatusKey = "Minio.Status.Installing";
        _installError = "";
        UpdateInstallControls();

        string? error = null;
        try
        {
            await Task.Run(() => MinioService.Instance.InstallAsync(
                MinioDefaults.Version,
                MinioService.Instance.GetTempExePath(),
                installRoot,
                SetInstallStatus));
        }
        catch (Exception ex)
        {
            error = string.Format(LocalizationService.Tr("Minio.Install.Failed"),
                NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _installing = false;
            _installStatusKey = "";
        }

        if (error == null)
        {
            _installError = "";
            RefreshView(true);
            App.Instance.ShowTrayNotification(
                LocalizationService.Tr("Minio.Install.SuccessTitle"),
                string.Format(LocalizationService.Tr("Minio.Install.SuccessMessage"), MinioDefaults.Version));
        }
        else
        {
            _installError = error;
            UpdateInstallControls();
            await ErrorDialogHelper.ShowCopyableAsync(
                XamlRoot, LocalizationService.Tr("Minio.InstallFailed.Title"), error);
        }
    }

    /// <summary>下载完成后在后台线程执行：按设置自动安装（不依赖页面/弹窗是否仍在前台）</summary>
    private async Task OnDownloadCompletedAsync(DownloadTask task)
    {
        if (!SettingsService.Instance.Settings.AutoInstallAfterDownload) return;
        if (MinioService.Instance.IsInstalled) return;

        var installRoot = MinioService.Instance.ResolveInstallRoot();
        if (string.IsNullOrEmpty(installRoot))
        {
            await ShowBackgroundErrorOnUiAsync(string.Format(
                LocalizationService.Tr("Minio.Install.Failed"),
                LocalizationService.Tr("Db.InstallDirRequired.Title")));
            return;
        }

        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installRoot))
        {
            await RequestElevationOnUiAsync(installRoot);
            return;
        }

        _installing = true;
        _installStatusKey = "Minio.Status.Installing";
        _installError = "";
        App.RunOnUi(() =>
        {
            if (_viewMode == "install") UpdateInstallControls();
            else RefreshView(false);
        });

        string? error = null;
        try
        {
            var tempExe = MinioService.Instance.GetTempExePath();
            if (!File.Exists(tempExe))
                throw new FileNotFoundException("Downloaded MinIO executable not found.", tempExe);
            await MinioService.Instance.InstallAsync(
                MinioDefaults.Version, tempExe, installRoot, SetInstallStatus);
        }
        catch (Exception ex)
        {
            error = string.Format(LocalizationService.Tr("Minio.Install.Failed"),
                NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _installing = false;
            _installStatusKey = "";
        }

        if (error == null)
        {
            _installError = "";
            App.RunOnUi(() =>
            {
                RefreshView(true);
                App.Instance.ShowTrayNotification(
                    LocalizationService.Tr("Minio.Install.SuccessTitle"),
                    string.Format(LocalizationService.Tr("Minio.Install.SuccessMessage"), MinioDefaults.Version));
            });
        }
        else
        {
            _installError = error;
            App.RunOnUi(() =>
            {
                if (_viewMode == "install") UpdateInstallControls();
                else RefreshView(false);
            });
            await ShowBackgroundErrorOnUiAsync(error);
        }
    }

    /// <summary>安装状态回调（可能在后台线程触发）</summary>
    private void SetInstallStatus(string statusKey)
    {
        _installStatusKey = statusKey;
        App.RunOnUi(() =>
        {
            if (_viewMode == "install") UpdateInstallControls();
        });
    }

    /// <summary>后台线程需要的提权对话框：切回 UI 线程弹出管理员权限提示</summary>
    private async Task RequestElevationOnUiAsync(string installRoot)
    {
        var tcs = new TaskCompletionSource();
        App.RunOnUi(async () =>
        {
            try
            {
                var root = App.Instance.MainWindow.RootXamlRoot ?? XamlRoot;
                await AdminService.RequireAdminAsync(
                    root, "install-minio", MinioDefaults.Version, installRoot);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
    }

    /// <summary>后台线程的错误提示对话框</summary>
    private async Task ShowBackgroundErrorOnUiAsync(string message)
    {
        var tcs = new TaskCompletionSource();
        App.RunOnUi(async () =>
        {
            try
            {
                var root = App.Instance.MainWindow.RootXamlRoot ?? XamlRoot;
                await ErrorDialogHelper.ShowCopyableAsync(
                    root, LocalizationService.Tr("Minio.InstallFailed.Title"), message);
            }
            finally
            {
                tcs.TrySetResult();
            }
        });
        await tcs.Task;
    }

    #endregion

    #region 已安装视图：状态、详情与管理操作

    private void BuildInstalledView(InstalledMinio inst)
    {
        _detailPanel.Children.Clear();
        var service = MinioService.Instance;

        var running = inst.IsRunning;
        var busy = _operationBusy;
        var statusText = busy
            ? LocalizationService.Tr(_busyStatusKey)
            : LocalizationService.Tr(running ? "MySql.Status.Running" : "MySql.Status.Stopped");
        var apiUrl = service.GetApiUrl();
        var consoleUrl = service.GetConsoleUrl();

        // ===== 顶部：状态徽章 + 连接地址 + 卸载 + 启动/停止 =====
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(BuildStatusBadge(statusText, running, busy));
        statusRow.Children.Add(new TextBlock
        {
            Text = apiUrl,
            FontSize = 13,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true
        });
        headerGrid.Children.Add(statusRow);

        var openConsoleButton = new Button
        {
            Content = LocalizationService.Tr("Minio.Action.OpenConsole"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = running && !busy
        };
        ToolTipService.SetToolTip(openConsoleButton,
            LocalizationService.Tr("Minio.OpenConsole.NeedStart"));
        openConsoleButton.Click += (_, _) => OpenConsole(consoleUrl);
        Grid.SetColumn(openConsoleButton, 1);
        headerGrid.Children.Add(openConsoleButton);

        var uninstallButton = new Button
        {
            Content = LocalizationService.Tr("MySql.Action.Uninstall"),
            Style = (Style)Application.Current.Resources["DangerActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = !busy && !running
        };
        ToolTipService.SetToolTip(uninstallButton, LocalizationService.Tr("Db.Uninstall.NeedStop"));
        uninstallButton.Click += (_, _) => _ = UninstallAsync(inst);
        Grid.SetColumn(uninstallButton, 2);
        headerGrid.Children.Add(uninstallButton);

        var toggleButton = new Button { MinWidth = 88, VerticalAlignment = VerticalAlignment.Center };
        if (busy)
        {
            toggleButton.Content = LocalizationService.Tr(_busyStatusKey);
            toggleButton.IsEnabled = false;
        }
        else if (running)
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Stop");
            if (Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
                toggleButton.Style = stopStyle as Style;
        }
        else
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Start");
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
                toggleButton.Style = accent as Style;
        }
        toggleButton.Click += async (_, _) => await ToggleRunningAsync();
        Grid.SetColumn(toggleButton, 3);
        headerGrid.Children.Add(toggleButton);
        _detailPanel.Children.Add(headerGrid);

        // ===== 服务器信息卡片 =====
        var infoCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var fieldsGrid = new Grid();
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 7; i++)
            fieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddField(fieldsGrid, 0, 0, LocalizationService.Tr("MySql.Detail.RunStatus"), statusText);
        AddField(fieldsGrid, 0, 1, LocalizationService.Tr("MySql.Detail.Version"), inst.Version, selectable: true);
        AddField(fieldsGrid, 1, 0, LocalizationService.Tr("Minio.Detail.ApiUrl"), apiUrl, selectable: true);
        AddField(fieldsGrid, 1, 1, LocalizationService.Tr("Minio.Detail.ConsoleUrl"), consoleUrl, selectable: true);
        AddField(fieldsGrid, 2, 0, LocalizationService.Tr("Minio.Detail.ApiPort"), service.ApiPort.ToString());
        AddField(fieldsGrid, 2, 1, LocalizationService.Tr("Minio.Detail.ConsolePort"), service.ConsolePort.ToString());
        AddField(fieldsGrid, 3, 0, LocalizationService.Tr("FileServer.Config.Bind"), service.BindAddress);
        AddField(fieldsGrid, 3, 1, LocalizationService.Tr("MySql.Detail.InstallTime"), inst.InstalledAt);
        AddField(fieldsGrid, 4, 0, LocalizationService.Tr("Minio.Detail.AccessKey"), service.AccessKey, selectable: true);
        AddField(fieldsGrid, 4, 1, LocalizationService.Tr("Minio.Detail.SecretKey"), service.SecretKey, selectable: true);
        AddField(fieldsGrid, 5, 0, LocalizationService.Tr("MySql.Detail.DataDir"), service.DataDirectory, selectable: true);
        AddField(fieldsGrid, 5, 1, LocalizationService.Tr("MySql.Detail.ConfigFile"), service.ConfigPath, selectable: true);
        AddField(fieldsGrid, 6, 0, LocalizationService.Tr("Redis.Detail.LogFile"), service.LogPath, selectable: true);
        AddField(fieldsGrid, 6, 1, LocalizationService.Tr("MySql.Detail.InstallDir"), inst.InstallPath, selectable: true);
        infoCard.Child = fieldsGrid;
        _detailPanel.Children.Add(infoCard);

        // ===== 管理操作卡片 =====
        var actionsCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var actionsStack = new StackPanel { Spacing = 10 };
        actionsStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("MySql.Actions"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var buttonGrid = new Grid();
        for (var i = 0; i < 2; i++)
            buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 3; i++)
            buttonGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        void MakeActionButton(string labelKey, int row, int col, Action click)
        {
            var button = new Button
            {
                Content = LocalizationService.Tr(labelKey),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                Padding = new Thickness(6, 8, 6, 8),
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) => click();
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            buttonGrid.Children.Add(button);
        }

        MakeActionButton("MySql.Action.CommonConfig", 0, 0, () =>
            ShowToolWindow("common", () => new MinioCommonConfigWindow(RefreshNow)));
        MakeActionButton("MySql.Action.ConfigFile", 0, 1, () =>
            ShowToolWindow("config", () => new MinioRawConfigWindow(RefreshNow)));
        MakeActionButton("MySql.Action.Log", 1, 0, () =>
            ShowToolWindow("log", () => new MinioLogWindow()));
        MakeActionButton("FileServer.CopyInfo", 1, 1, CopyConnectionInfo);
        MakeActionButton("MySql.Action.OpenDir", 2, 0, () => UiHelpers.OpenFolder(inst.InstallPath));
        MakeActionButton("Minio.Action.OpenDataDir", 2, 1, () =>
            UiHelpers.OpenFolder(service.DataDirectory));

        actionsStack.Children.Add(buttonGrid);
        actionsCard.Child = actionsStack;
        _detailPanel.Children.Add(actionsCard);
    }

    private UIElement BuildStatusBadge(string text, bool running, bool busy)
    {
        var dotColor = busy ? ColorBusy : running ? ColorRunning : ColorStopped;
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(dotColor)
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack
        };
    }

    private static void AddField(
        Grid grid, int row, int col, string label, string value,
        bool selectable = false, int columnSpan = 1)
    {
        var stack = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 });
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        });
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, col);
        if (columnSpan > 1) Grid.SetColumnSpan(stack, columnSpan);
        grid.Children.Add(stack);
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    /// <summary>使用系统默认浏览器打开 MinIO Web 控制台</summary>
    private static void OpenConsole(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // 打开浏览器失败忽略
        }
    }

    private async Task ToggleRunningAsync()
    {
        if (_operationBusy) return;

        var service = MinioService.Instance;
        var wasRunning = service.IsRunning;
        _operationBusy = true;
        _busyStatusKey = wasRunning ? "MySql.Status.Stopping" : "MySql.Status.Starting";
        RefreshView(true);

        string? error = null;
        try
        {
            if (wasRunning) await Task.Run(service.StopAsync);
            else await Task.Run(service.StartAsync);
        }
        catch (PortOccupiedException ex)
        {
            error = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
        }
        catch (Exception ex)
        {
            error = string.Format(
                LocalizationService.Tr(wasRunning ? "FileServer.StopFailed" : "FileServer.StartFailed"),
                MinioDefaults.ProtocolName, NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _operationBusy = false;
            _busyStatusKey = "";
            RefreshView(true);
        }

        if (error != null)
        {
            var titleKey = wasRunning ? "FileServer.StopFailedTitle" : "FileServer.StartFailedTitle";
            await ErrorDialogHelper.ShowCopyableAsync(
                XamlRoot, LocalizationService.Tr(titleKey), error);
        }
    }

    private async Task UninstallAsync(InstalledMinio inst)
    {
        if (_operationBusy) return;

        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            string.Format(LocalizationService.Tr("Db.Uninstall.Title"), MinioDefaults.ProtocolName),
            string.Format(LocalizationService.Tr("Minio.Uninstall.Confirm"), inst.Version),
            LocalizationService.Tr("MySql.Action.Uninstall"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        _operationBusy = true;
        _busyStatusKey = "MySql.Status.Uninstalling";
        RefreshView(true);

        string? error = null;
        try
        {
            await Task.Run(() => MinioService.Instance.UninstallAsync());
        }
        catch (Exception ex)
        {
            error = string.Format(LocalizationService.Tr("MySql.Uninstall.Failed"),
                NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _operationBusy = false;
            _busyStatusKey = "";
            RefreshView(true);
        }

        if (error != null)
            await AdminService.ShowMessageAsync(
                XamlRoot, LocalizationService.Tr("Common.Error"), error);
    }

    private void CopyConnectionInfo()
    {
        var service = MinioService.Instance;
        var sb = new StringBuilder();
        sb.AppendLine(string.Format(LocalizationService.Tr("Minio.Copy.Api"), service.GetApiUrl()));
        sb.AppendLine(string.Format(LocalizationService.Tr("Minio.Copy.Console"), service.GetConsoleUrl()));
        sb.AppendLine(string.Format(LocalizationService.Tr("Minio.Copy.AccessKey"), service.AccessKey));
        sb.AppendLine(string.Format(LocalizationService.Tr("Minio.Copy.SecretKey"), service.SecretKey));
        sb.Append(string.Format(LocalizationService.Tr("Minio.Copy.DataDir"), service.DataDirectory));

        try
        {
            var package = new DataPackage();
            package.SetText(sb.ToString());
            Clipboard.SetContent(package);
        }
        catch
        {
            // 复制失败忽略
        }

        _copyStatus.Visibility = Visibility.Visible;
        _copyTimer.Stop();
        _copyTimer.Start();
    }

    private void ShowToolWindow(string key, Func<ToolWindowBase> factory)
    {
        if (_toolWindows.TryGetValue(key, out var existing))
        {
            try { existing.ActivateAndBringToFront(); return; }
            catch { _toolWindows.Remove(key); }
        }
        try
        {
            var window = factory();
            _toolWindows[key] = window;
            window.Closed += (_, _) =>
            {
                if (_toolWindows.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                    _toolWindows.Remove(key);
            };
            window.ActivateAndBringToFront();
        }
        catch
        {
            // 忽略
        }
    }

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorStopped = Windows.UI.Color.FromArgb(255, 140, 140, 140);
    private static readonly Windows.UI.Color ColorBusy = Windows.UI.Color.FromArgb(255, 202, 120, 0);

    #endregion
}
