using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 多语言服务：内置简体中文 / English 两个语言包（嵌入 exe），
/// 当前语言变化时触发 LanguageChanged，各窗口据此重建界面文字。
/// </summary>
public sealed class LocalizationService
{
    /// <summary>内置语言显示名 -> 嵌入资源名</summary>
    private static readonly Dictionary<string, string> BuiltinResources = new()
    {
        ["简体中文"] = "DaenEnv.Languages.zh-CN.json",
        ["English"] = "DaenEnv.Languages.en-US.json"
    };

    public const string Chinese = "简体中文";
    public const string English = "English";

    public static event Action? LanguageChanged;

    private static readonly Lazy<LocalizationService> Lazy = new(() => new LocalizationService());
    public static LocalizationService Instance => Lazy.Value;

    private Dictionary<string, string> _strings = new();
    private Dictionary<string, string> _fallbackStrings = new();

    /// <summary>当前语言显示名</summary>
    public string CurrentLanguage { get; private set; } = English;

    private LocalizationService()
    {
    }

    public void Initialize(AppSettings settings)
    {
        _fallbackStrings = LoadBuiltin(English) ?? new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(settings.Language))
        {
            settings.Language = DetectSystemLanguage();
            SettingsService.Instance.Save();
        }

        SetLanguage(settings.Language, saveToSettings: false);
    }

    private static string DetectSystemLanguage()
    {
        try
        {
            var name = CultureInfo.CurrentUICulture.Name;
            return name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? Chinese : English;
        }
        catch
        {
            return English;
        }
    }

    public List<string> GetAvailableLanguages() => new() { Chinese, English };

    /// <summary>切换语言</summary>
    public void SetLanguage(string name, bool saveToSettings = true)
    {
        if (!BuiltinResources.ContainsKey(name)) name = English;
        CurrentLanguage = name;
        _strings = LoadBuiltin(name) ?? new Dictionary<string, string>();
        if (saveToSettings)
        {
            SettingsService.Instance.Settings.Language = name;
            SettingsService.Instance.Save();
        }
        LanguageChanged?.Invoke();
    }

    private static Dictionary<string, string>? LoadBuiltin(string name)
    {
        if (!BuiltinResources.TryGetValue(name, out var resourceName)) return null;
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;
            using var reader = new StreamReader(stream);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(reader.ReadToEnd());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>翻译：当前语言 -> 英文兜底 -> 返回 key 本身</summary>
    public static string Tr(string key)
    {
        var loc = Instance;
        if (string.IsNullOrEmpty(key)) return "";
        if (loc._strings.TryGetValue(key, out var value)) return value;
        if (loc._fallbackStrings.TryGetValue(key, out var fallback)) return fallback;
        return key;
    }

    /// <summary>实例别名</summary>
    public string T(string key) => Tr(key);
}
