using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 设置服务：管理 AppSettings 的加载与保存（&lt;数据目录&gt;\config\settings.json）。
/// 保存路径动态取自 DataPathService，所以修改数据目录后写入的是新目录。
/// </summary>
public sealed class SettingsService
{
    private static readonly Lazy<SettingsService> Lazy = new(() => new SettingsService());
    public static SettingsService Instance => Lazy.Value;

    private AppSettings _settings = new();

    private SettingsService()
    {
        Load();
    }

    /// <summary>当前设置（内存单例，修改后调用 Save 立即写盘）</summary>
    public AppSettings Settings => _settings;

    private string FilePath => Path.Combine(DataPathService.ConfigDir, "settings.json");

    private void Load()
    {
        var store = new JsonStore<AppSettings>(FilePath);
        _settings = store.Load();
        ClampValues();
    }

    /// <summary>修正超出范围的设置值</summary>
    private void ClampValues()
    {
        _settings.MaxConcurrentDownloads = Math.Clamp(
            _settings.MaxConcurrentDownloads,
            AppSettings.MinConcurrentDownloads,
            AppSettings.MaxConcurrentDownloadsLimit);
        _settings.WindowWidth = Math.Max(_settings.WindowWidth, AppSettings.MinWindowWidth);
        _settings.WindowHeight = Math.Max(_settings.WindowHeight, AppSettings.MinWindowHeight);
        _settings.SettingsWindowWidth = Math.Max(_settings.SettingsWindowWidth, 600);
        _settings.SettingsWindowHeight = Math.Max(_settings.SettingsWindowHeight, 480);
    }

    /// <summary>立即保存设置到磁盘</summary>
    public void Save()
    {
        ClampValues();
        var store = new JsonStore<AppSettings>(FilePath);
        store.Save(_settings);
    }

    /// <summary>重新从磁盘加载（修改数据目录等场景）</summary>
    public void Reload()
    {
        Load();
    }
}
