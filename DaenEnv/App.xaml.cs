using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DaenEnv.Models;
using DaenEnv.Services;
using DaenEnv.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DaenEnv;

/// <summary>
/// 应用入口：单实例、初始化服务、托盘、窗口管理与提权状态恢复。
/// </summary>
public partial class App : Application
{
    /// <summary>提权重启时附加的命令行参数</summary>
    public const string ElevatedArgument = "--elevated";

    private const string SingleInstanceMutexName = "DaenEnv_SingleInstance_Mutex";
    private const string ActivationEventName = "DaenEnv_Activate_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _activationRegistration;
    private bool _elevatedLaunch;

    /// <summary>UI 线程调度器</summary>
    public static DispatcherQueue? UiDispatcherQueue { get; private set; }

    public static App Instance { get; private set; } = null!;

    /// <summary>是否正在退出</summary>
    public static bool IsExiting { get; private set; }

    private TrayService? _trayService;
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private DownloadWindow? _downloadWindow;

    public MainWindow MainWindow => _mainWindow ??= new MainWindow();
    public SettingsWindow? SettingsWindowInstance => _settingsWindow;
    public DownloadWindow? DownloadWindowInstance => _downloadWindow;

    public App()
    {
        InitializeComponent();
        Instance = this;
        UiDispatcherQueue = DispatcherQueue.GetForCurrentThread();

        UnhandledException += (_, e) =>
        {
            try
            {
                var root = string.IsNullOrEmpty(DataPathService.DataRoot)
                    ? DataPathService.PointerDir
                    : DataPathService.DataRoot;
                Directory.CreateDirectory(root);
                File.AppendAllText(
                    Path.Combine(root, "crash.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Unhandled: {e.Message}\n{e.Exception}\n\n");
            }
            catch { /* 忽略 */ }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        OnLaunchedCore();
    }

    private void OnLaunchedCore()
    {
        _elevatedLaunch = Environment.GetCommandLineArgs()
            .Any(a => a.Equals(ElevatedArgument, StringComparison.OrdinalIgnoreCase));

        // ===== 单实例 =====
        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);

        if (!createdNew)
        {
            if (!_elevatedLaunch)
            {
                // 已有实例：通知它显示窗口，自己退出
                _activationEvent.Set();
                Environment.Exit(0);
                return;
            }

            // 提权重启：等旧进程释放互斥体（最多 3 秒），等不到也继续启动
            try { _singleInstanceMutex.WaitOne(3000); }
            catch (AbandonedMutexException) { /* 旧进程已退出 */ }
        }

        _activationRegistration = ThreadPool.RegisterWaitForSingleObject(
            _activationEvent,
            (_, _) => UiDispatcherQueue?.TryEnqueue(() =>
            {
                try { ShowMainWindow(); } catch { /* 忽略 */ }
            }),
            null, Timeout.Infinite, false);

        // ===== 初始化服务（数据目录必须最先） =====
        DataPathService.Initialize();
        var settings = SettingsService.Instance.Settings;
        LocalizationService.Instance.Initialize(settings);
        DownloadService.Instance.Initialize();
        // 启动时检查 Redis 配置文件 requirepass 与本地保存密码是否一致（以配置文件为准）
        RedisService.Instance.SyncPasswordsFromConfig();

        // ===== 托盘 =====
        _trayService = new TrayService();
        _trayService.Initialize();

        // ===== 语言切换：统一刷新所有窗口与托盘 =====
        LocalizationService.LanguageChanged += OnLanguageChanged;

        // ===== 主窗口 =====
        var mainWindow = MainWindow;
        mainWindow.Activate();
        ApplyAppearance();

        // ===== 提权后的状态恢复与待执行操作 =====
        _ = RestoreFromElevationAsync();

        // ===== 后台加载 java.json / db.json 与检查更新 =====
        _ = JavaService.Instance.EnsureCatalogLoadedAsync();
        _ = DbCatalogService.Instance.EnsureCatalogLoadedAsync();
        _ = WebCatalogService.Instance.EnsureCatalogLoadedAsync();
        UpdateService.Instance.ShowPendingResultIfAny();
        _ = Task.Run(UpdateService.Instance.RunStartupCheckAsync);
    }

    private void OnLanguageChanged()
    {
        RunOnUi(() =>
        {
            _trayService?.RefreshLocalization();
            _mainWindow?.RefreshLocalization();
            _settingsWindow?.RefreshLocalization();
            _downloadWindow?.RefreshLocalization();
        });
    }

    /// <summary>把操作切到 UI 线程执行（已在 UI 线程则立即执行）</summary>
    public static void RunOnUi(Action action)
    {
        var queue = UiDispatcherQueue;
        if (queue == null || queue.HasThreadAccess)
        {
            action();
            return;
        }
        queue.TryEnqueue(() => action());
    }

    #region 窗口管理

    public void ShowMainWindow()
    {
        var window = MainWindow;
        window.ShowFromTray();
    }

    public void ToggleMainWindow()
    {
        var window = MainWindow;
        window.ToggleVisibility();
    }

    public void ShowSettingsWindow(string pageTag = "General")
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow();
        }
        _settingsWindow.NavigateToPage(pageTag);
        _settingsWindow.ActivateAndBringToFront();
    }

    public void ShowAboutPage()
    {
        ShowSettingsWindow("About");
    }

    public void ShowDownloadWindow()
    {
        if (_downloadWindow == null)
        {
            _downloadWindow = new DownloadWindow();
            _downloadWindow.Activate();
        }
        else
        {
            _downloadWindow.ActivateAndBringToFront();
        }
    }

    /// <summary>关闭应用窗口时由 App 统一处理退出确认</summary>
    public bool IsDownloadWindowOpen => _downloadWindow != null;

    #endregion

    #region 外观

    /// <summary>把主题、材质、标题应用到所有窗口</summary>
    public void ApplyAppearance()
    {
        RunOnUi(() =>
        {
            _mainWindow?.ApplyAppearance();
            _settingsWindow?.ApplyAppearance();
            _downloadWindow?.ApplyAppearance();
            _trayService?.RefreshTooltip();
            // 同步刷新的 MySQL 工具子窗口外观
            foreach (var toolWindow in ToolWindowBase.OpenWindows.ToList())
            {
                try { toolWindow.ApplyAppearance(); } catch { /* 忽略 */ }
            }
        });
    }

    #endregion

    #region 退出与提权重启

    private bool _exitInProgress;

    /// <summary>
    /// 退出应用：按设置停止正在运行的服务（如需停止且确实有服务运行，
    /// 会先显示不可关闭的退出进度提示窗口，逐个提示正在退出的服务），
    /// 清理托盘/窗口/单实例互斥体后结束进程。
    /// 本方法立即返回，实际退出流程在 UI 线程异步执行，保证提示窗口可刷新。
    /// </summary>
    public void ExitApplication()
    {
        if (_exitInProgress) return;
        _exitInProgress = true;
        IsExiting = true;

        var queue = UiDispatcherQueue;
        if (queue == null || queue.HasThreadAccess)
            _ = ExitApplicationCoreAsync();
        else
            queue.TryEnqueue(() => _ = ExitApplicationCoreAsync());
    }

    private async Task ExitApplicationCoreAsync()
    {
        try
        {
            // 按设置决定是否停止正在运行的数据库/Web 等服务（MySQL 等）
            if (!SettingsService.Instance.Settings.KeepServicesRunningOnExit)
                await StopRunningServicesWithProgressAsync();
            else
                await StopInProcessNetworkServicesAsync();
        }
        catch
        {
            // 停止服务失败不阻塞退出
        }

        try { _activationRegistration?.Unregister(null); } catch { /* 忽略 */ }
        _trayService?.Dispose();
        try { _mainWindow?.Close(); } catch { /* 忽略 */ }
        try { _settingsWindow?.Close(); } catch { /* 忽略 */ }
        try { _downloadWindow?.Close(); } catch { /* 忽略 */ }
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* 忽略 */ }
        try { _singleInstanceMutex?.Dispose(); } catch { /* 忽略 */ }
        _singleInstanceMutex = null;

        // 确保在 UI 线程结束进程
        var queue = UiDispatcherQueue;
        if (queue == null || queue.HasThreadAccess)
            Current.Exit();
        else
            queue.TryEnqueue(() => Current.Exit());
    }

    /// <summary>退出时需要停止的一个服务项</summary>
    private sealed record ExitServiceStep(string NameKey, Func<Task> StopAsync);

    /// <summary>
    /// 停止所有正在运行的服务，并在有服务可停时显示不可关闭的退出进度提示窗口，
    /// 逐个更新"正在退出 XXX 服务…"；没有任何服务运行时直接跳过，避免提示窗口闪现。
    /// </summary>
    private async Task StopRunningServicesWithProgressAsync()
    {
        // 在后台线程检测真正正在运行的服务，避免阻塞 UI 线程
        var steps = await Task.Run(DetectRunningServices);

        if (steps.Count == 0)
        {
            // 没有需要停止的外部服务，仍按原逻辑清理进程内代理/端口转发
            await StopInProcessNetworkServicesAsync();
            return;
        }

        var progressWindow = new ExitProgressWindow();
        progressWindow.SetServiceName(LocalizationService.Tr(steps[0].NameKey));
        progressWindow.Activate();
        // 等待一帧渲染，确保提示窗口先显示出来再开始停止服务
        await Task.Delay(80);

        foreach (var step in steps)
        {
            progressWindow.SetServiceName(LocalizationService.Tr(step.NameKey));
            try
            {
                await Task.Run(step.StopAsync);
            }
            catch
            {
                // 某个服务停止失败不影响其他服务/退出
            }
        }

        progressWindow.CloseForExit();
    }

    /// <summary>检测当前正在运行的各类服务（后台线程执行）</summary>
    private static List<ExitServiceStep> DetectRunningServices()
    {
        var steps = new List<ExitServiceStep>();

        // MySQL / PostgreSQL / Redis：扫描已安装实例，任一实例在运行即需要停止
        try
        {
            if (MySqlService.Instance.ScanInstalled().Any(i => i.IsRunning))
                steps.Add(new ExitServiceStep("Exit.Service.MySql",
                    () => MySqlService.Instance.StopAllRunningServicesAsync()));
        }
        catch { /* 忽略检测失败 */ }

        try
        {
            if (PostgreSqlService.Instance.ScanInstalled().Any(i => i.IsRunning))
                steps.Add(new ExitServiceStep("Exit.Service.PostgreSql",
                    () => PostgreSqlService.Instance.StopAllRunningServicesAsync()));
        }
        catch { /* 忽略检测失败 */ }

        try
        {
            if (RedisService.Instance.ScanInstalled().Any(i => i.IsRunning))
                steps.Add(new ExitServiceStep("Exit.Service.Redis",
                    () => RedisService.Instance.StopAllRunningServicesAsync()));
        }
        catch { /* 忽略检测失败 */ }

        try
        {
            if (NginxService.Instance.ScanInstalled().Any(i => i.IsRunning))
                steps.Add(new ExitServiceStep("Exit.Service.Nginx",
                    () => NginxService.Instance.StopAllRunningServicesAsync()));
        }
        catch { /* 忽略检测失败 */ }

        try
        {
            if (MinioService.Instance.IsRunning)
                steps.Add(new ExitServiceStep("Exit.Service.Minio",
                    () => MinioService.Instance.StopAsync()));
        }
        catch { /* 忽略检测失败 */ }

        // 进程内本地代理 / 端口转发
        try
        {
            if (LocalProxyService.Instance.HasRunningServices)
                steps.Add(new ExitServiceStep("Exit.Service.LocalProxy",
                    () => LocalProxyService.Instance.StopAllAsync()));
        }
        catch { /* 忽略检测失败 */ }

        try
        {
            if (PortForwardService.Instance.HasRunningServices)
                steps.Add(new ExitServiceStep("Exit.Service.PortForward",
                    () => PortForwardService.Instance.StopAllAsync()));
        }
        catch { /* 忽略检测失败 */ }

        return steps;
    }

    /// <summary>停止进程内本地代理 / 端口转发（静默，不显示提示窗口）</summary>
    private static async Task StopInProcessNetworkServicesAsync()
    {
        try { await LocalProxyService.Instance.StopAllAsync(); } catch { /* 忽略 */ }
        try { await PortForwardService.Instance.StopAllAsync(); } catch { /* 忽略 */ }
    }

    /// <summary>重启自身（用于数据目录修改后生效）</summary>
    public void RestartApplication()
    {
        // 先释放单实例互斥体，避免新进程被单实例逻辑挡掉
        PrepareForElevation();
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    WorkingDirectory = DataPathService.ExeDir
                });
            }
        }
        catch
        {
            CancelElevation();
        }
        ExitApplication();
    }

    /// <summary>提权重启前：释放单实例互斥体并停止监听激活事件</summary>
    public void PrepareForElevation()
    {
        try { _activationRegistration?.Unregister(null); } catch { /* 忽略 */ }
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* 忽略 */ }
        try { _singleInstanceMutex?.Dispose(); } catch { /* 忽略 */ }
        _singleInstanceMutex = null;
    }

    /// <summary>提权启动失败（UAC 取消等）后恢复单实例状态</summary>
    public void CancelElevation()
    {
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out _);
        }
        catch
        {
            // 忽略
        }
        try
        {
            if (_activationEvent != null)
            {
                _activationRegistration = ThreadPool.RegisterWaitForSingleObject(
                    _activationEvent,
                    (_, _) => UiDispatcherQueue?.TryEnqueue(() =>
                    {
                        try { ShowMainWindow(); } catch { /* 忽略 */ }
                    }),
                    null, Timeout.Infinite, false);
            }
        }
        catch
        {
            // 忽略
        }
    }

    /// <summary>保存提权重启前的界面状态</summary>
    public void SaveRestoreStateForElevation(string pendingAction, params string[] pendingArgs)
    {
        try
        {
            var state = new RestoreState
            {
                MainPageTag = _mainWindow?.CurrentPageTag ?? "",
                SettingsWindowOpen = _settingsWindow != null,
                SettingsPageTag = _settingsWindow?.CurrentPageTag ?? "General",
                PendingAction = pendingAction,
                PendingArgs = pendingArgs.ToList()
            };
            Directory.CreateDirectory(DataPathService.PointerDir);
            var json = JsonSerializer.Serialize(state, JsonStore<AppSettings>.SerializerOptions);
            File.WriteAllText(DataPathService.RestoreStateFile, json, new UTF8Encoding(false));
        }
        catch
        {
            // 保存失败不阻塞提权
        }
    }

    private async Task RestoreFromElevationAsync()
    {
        try
        {
            if (!File.Exists(DataPathService.RestoreStateFile)) return;
            var json = await File.ReadAllTextAsync(DataPathService.RestoreStateFile);
            try { File.Delete(DataPathService.RestoreStateFile); } catch { /* 忽略 */ }
            var state = JsonSerializer.Deserialize<RestoreState>(json, JsonStore<AppSettings>.SerializerOptions);
            if (state == null) return;

            RunOnUi(() =>
            {
                if (!string.IsNullOrWhiteSpace(state.MainPageTag))
                    _mainWindow?.RestoreState(state.MainPageTag);
                if (state.SettingsWindowOpen)
                    ShowSettingsWindow(state.SettingsPageTag);
            });

            if (string.IsNullOrWhiteSpace(state.PendingAction)) return;

            // 等待 java.json / db.json 加载完成再做安装类操作
            if (state.PendingAction == "install-java")
                await JavaService.Instance.EnsureCatalogLoadedAsync();
            else if (state.PendingAction is "install-mysql" or "install-postgresql" or "install-redis")
                await DbCatalogService.Instance.EnsureCatalogLoadedAsync();
            else if (state.PendingAction == "install-nginx")
                await WebCatalogService.Instance.EnsureCatalogLoadedAsync();

            await Task.Delay(500);

            switch (state.PendingAction)
            {
                case "set-default":
                {
                    if (state.PendingArgs.Count < 1) return;
                    var path = state.PendingArgs[0];
                    try
                    {
                        JavaService.Instance.SetDefault(path);
                        RunOnUi(() => _mainWindow?.RefreshJavaPages());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Java.SetDefault.SuccessTitle"),
                            string.Format(LocalizationService.Tr("Java.SetDefault.SuccessMessage"), path));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "delete-java":
                {
                    if (state.PendingArgs.Count < 1) return;
                    try
                    {
                        var installPath = state.PendingArgs[0];
                        var zipPath = state.PendingArgs.Count > 1 ? state.PendingArgs[1] : "";
                        JavaService.Instance.DeleteInstalled(new InstalledJava
                        {
                            InstallPath = installPath,
                            ZipPath = zipPath
                        });
                        RunOnUi(() => _mainWindow?.RefreshJavaPages());
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            string.Format(LocalizationService.Tr("Java.Delete.Failed"), ex.Message));
                    }
                    break;
                }
                case "write-java-config":
                {
                    if (state.PendingArgs.Count < 2) return;
                    try
                    {
                        var filePath = state.PendingArgs[0];
                        var content = Encoding.UTF8.GetString(Convert.FromBase64String(state.PendingArgs[1]));
                        JavaService.SaveNetProperties(filePath, content);
                        RunOnUi(() => _mainWindow?.RefreshJavaPages());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.OK"),
                            LocalizationService.Tr("Java.ConfigFile.Saved"));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"), ex.Message);
                    }
                    break;
                }
                case "change-data-dir":
                {
                    if (state.PendingArgs.Count < 1) return;
                    var target = state.PendingArgs[0];
                    if (DataPathService.TryChangeDataDirectory(target, out var error))
                    {
                        await Task.Delay(300);
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Settings.Data.MigratedTitle"),
                            LocalizationService.Tr("Settings.Data.MigratedMessage"));
                    }
                    else
                    {
                        var message = error.StartsWith("Settings.", StringComparison.Ordinal)
                            ? LocalizationService.Tr(error)
                            : error;
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"), message);
                    }
                    break;
                }
                case "install-java":
                {
                    if (state.PendingArgs.Count < 3) return;
                    var vendorName = state.PendingArgs[0];
                    var version = state.PendingArgs[1];
                    var installDir = state.PendingArgs[2];
                    try
                    {
                        var vendor = JavaService.Instance.FindVendor(vendorName);
                        var download = vendor?.Downloads.FirstOrDefault(d =>
                            d.Version.Equals(version, StringComparison.OrdinalIgnoreCase));
                        if (download == null) throw new InvalidOperationException("Version not found in java.json.");
                        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
                        if (!File.Exists(tempZip)) throw new FileNotFoundException("Downloaded zip not found.", tempZip);
                        await JavaService.Instance.InstallFromZipAsync(tempZip, installDir, vendorName, version);
                        RunOnUi(() => _mainWindow?.RefreshJavaPages());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Java.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("Java.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "install-mysql":
                {
                    if (state.PendingArgs.Count < 2) return;
                    var version = state.PendingArgs[0];
                    var installRoot = state.PendingArgs[1];
                    try
                    {
                        var download = MySqlService.Instance.FindDownload(version);
                        if (download == null) throw new InvalidOperationException("Version not found in db.json.");
                        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
                        if (!File.Exists(tempZip)) throw new FileNotFoundException("Downloaded zip not found.", tempZip);
                        await MySqlService.Instance.InstallAsync(version, tempZip, installRoot);
                        RunOnUi(() => _mainWindow?.RefreshMySqlPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("MySql.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("MySql.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "install-postgresql":
                {
                    if (state.PendingArgs.Count < 2) return;
                    var version = state.PendingArgs[0];
                    var installRoot = state.PendingArgs[1];
                    try
                    {
                        var download = PostgreSqlService.Instance.FindDownload(version);
                        if (download == null) throw new InvalidOperationException("Version not found in db.json.");
                        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
                        if (!File.Exists(tempZip)) throw new FileNotFoundException("Downloaded zip not found.", tempZip);
                        await PostgreSqlService.Instance.InstallAsync(version, tempZip, installRoot);
                        RunOnUi(() => _mainWindow?.RefreshPostgreSqlPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("PostgreSql.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("PostgreSql.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "install-redis":
                {
                    if (state.PendingArgs.Count < 2) return;
                    var version = state.PendingArgs[0];
                    var installRoot = state.PendingArgs[1];
                    try
                    {
                        var download = RedisService.Instance.FindDownload(version);
                        if (download == null) throw new InvalidOperationException("Version not found in db.json.");
                        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
                        if (!File.Exists(tempZip)) throw new FileNotFoundException("Downloaded zip not found.", tempZip);
                        await RedisService.Instance.InstallAsync(version, tempZip, installRoot);
                        RunOnUi(() => _mainWindow?.RefreshRedisPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Redis.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("Redis.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "install-nginx":
                {
                    if (state.PendingArgs.Count < 2) return;
                    var version = state.PendingArgs[0];
                    var installRoot = state.PendingArgs[1];
                    try
                    {
                        var download = NginxService.Instance.FindDownload(version);
                        if (download == null) throw new InvalidOperationException("Version not found in web.json.");
                        var tempZip = DownloadService.Instance.GetTempFilePath(download.FileName);
                        if (!File.Exists(tempZip)) throw new FileNotFoundException("Downloaded zip not found.", tempZip);
                        await NginxService.Instance.InstallAsync(version, tempZip, installRoot);
                        RunOnUi(() => _mainWindow?.RefreshNginxPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Nginx.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("Nginx.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "install-minio":
                {
                    if (state.PendingArgs.Count < 2) return;
                    var version = state.PendingArgs[0];
                    var installRoot = state.PendingArgs[1];
                    try
                    {
                        var tempExe = DownloadService.Instance.GetTempFilePath(MinioDefaults.DownloadFileName);
                        if (!File.Exists(tempExe))
                            throw new FileNotFoundException("Downloaded MinIO executable not found.", tempExe);
                        await MinioService.Instance.InstallAsync(version, tempExe, installRoot);
                        RunOnUi(() => _mainWindow?.RefreshMinioPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Minio.Install.SuccessTitle"),
                            string.Format(LocalizationService.Tr("Minio.Install.SuccessMessage"), version));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
                case "save-hosts":
                {
                    if (state.PendingArgs.Count < 1) return;
                    try
                    {
                        var content = Encoding.UTF8.GetString(Convert.FromBase64String(state.PendingArgs[0]));
                        HostsService.Instance.WriteHostsText(content);
                        RunOnUi(() => _mainWindow?.RefreshHostsPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Hosts.SavedTitle"),
                            LocalizationService.Tr("Hosts.SavedMessage"));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"), ex.Message);
                    }
                    break;
                }
                case "jetbrains-activate":
                {
                    RunOnUi(() => _mainWindow?.StartJetBrainsActivation());
                    break;
                }
                case "restore-hosts":
                {
                    if (state.PendingArgs.Count < 1) return;
                    var backupPath = state.PendingArgs[0];
                    try
                    {
                        HostsService.Instance.RestoreBackupToHosts(backupPath);
                        RunOnUi(() => _mainWindow?.RefreshHostsPage());
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Hosts.Backup.RestoreSuccessTitle"),
                            string.Format(LocalizationService.Tr("Hosts.Backup.Restored"),
                                Path.GetFileName(backupPath)));
                    }
                    catch (Exception ex)
                    {
                        await AdminService.ShowMessageAsync(_mainWindow?.RootXamlRoot,
                            LocalizationService.Tr("Common.Error"),
                            ex.Message);
                    }
                    break;
                }
            }
        }
        catch
        {
            // 恢复失败不影响正常使用
        }
    }

    public void ShowTrayNotification(string title, string message)
    {
        _trayService?.ShowNotification(title, message);
    }

    #endregion
}
