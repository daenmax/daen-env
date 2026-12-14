namespace DaenEnv.Models;

/// <summary>提权重启前保存的界面恢复状态（存放于 %LocalAppData%\DaenEnv\restore.json）</summary>
public sealed class RestoreState
{
    /// <summary>主窗口当前页面标识（如 java:OpenJDK JDK / placeholder:xxx）</summary>
    public string MainPageTag { get; set; } = "";

    /// <summary>设置窗口是否打开</summary>
    public bool SettingsWindowOpen { get; set; }

    /// <summary>设置窗口当前页面（General / Appearance / Data / About）</summary>
    public string SettingsPageTag { get; set; } = "General";

    /// <summary>待执行的敏感操作标识</summary>
    public string PendingAction { get; set; } = "";

    /// <summary>待执行操作的参数</summary>
    public List<string> PendingArgs { get; set; } = new();
}
