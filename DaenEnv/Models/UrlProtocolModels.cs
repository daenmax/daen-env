namespace DaenEnv.Models;

/// <summary>
/// URL Protocol 注册项（从当前用户 HKCU\Software\Classes 读取）：
/// - ProtocolName：协议名（不包含 ":"）；
/// - Program：注册的启动目标程序路径；
/// - ExtraArguments：目标程序的附加参数（不包含末尾的 "%1" 占位符）；
/// - HandlerCommand：注册表 shell\open\command 的默认值完整命令。
/// </summary>
public sealed class UrlProtocolEntry
{
    /// <summary>协议名（不包含 ":"）</summary>
    public string ProtocolName { get; set; } = "";

    /// <summary>打开协议时要启动的目标程序</summary>
    public string Program { get; set; } = "";

    /// <summary>目标程序的附加参数（%1 占位符已去除）</summary>
    public string ExtraArguments { get; set; } = "";

    /// <summary>注册表 shell\open\command 的默认值</summary>
    public string HandlerCommand { get; set; } = "";
}

/// <summary>URL Protocol 相关的固定常量（避免硬编码）</summary>
public static class UrlProtocolDefaults
{
    /// <summary>当前用户注册表 Classes 根路径（无需管理员权限）</summary>
    public const string RegistryClassesPath = @"Software\Classes";

    /// <summary>标记一个注册表项为 URL 协议的值名（空值，存在即可）</summary>
    public const string UrlProtocolValueName = "URL Protocol";

    /// <summary>协议处理命令所在子键</summary>
    public const string CommandSubKey = @"shell\open\command";

    /// <summary>协议项默认值的显示格式</summary>
    public const string ProtocolDisplayNameFormat = "URL:{0} Protocol";

    /// <summary>传入完整 URL 的占位符</summary>
    public const string UrlPlaceholder = "%1";

    /// <summary>测试链接使用的默认参数</summary>
    public const string ExampleParameter = "test";
}
