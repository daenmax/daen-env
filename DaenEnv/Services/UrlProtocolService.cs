using System.Diagnostics;
using System.Text.RegularExpressions;
using DaenEnv.Models;
using Microsoft.Win32;

namespace DaenEnv.Services;

/// <summary>
/// URL Protocol 管理服务（参考开源项目 xifangczy/URLProtocol 的注册表结构）：
/// - 在 HKCU\Software\Classes\&lt;协议名&gt; 下注册自定义协议（当前用户级别，无需管理员权限）；
/// - 协议项默认值：URL:&lt;协议名&gt; Protocol；
/// - 设置空值 URL Protocol 标记；
/// - shell\open\command 默认值直接写入 \"目标程序.exe\" [附加参数] "%1"，
///   这样系统/浏览器打开 protocol:xxx 时会直接启动目标程序，并传入完整 URL。
/// </summary>
public static class UrlProtocolService
{
    /// <summary>协议名允许的字符：字母开头，可包含字母、数字、+、-、_（禁止 : / \ . 等）</summary>
    private static readonly Regex ProtocolNamePattern = new(@"^[A-Za-z][A-Za-z0-9+_-]*$", RegexOptions.Compiled);

    /// <summary>匹配命令行末尾的 %1 占位符（允许带引号）</summary>
    private static readonly Regex TrailingPlaceholderPattern =
        new(@"(?:^|\s)""?%1""?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const int MaxProtocolNameLength = 64;

    /// <summary>规范化协议名：允许用户输入 daen、daen:、daen://</summary>
    public static string NormalizeProtocolName(string? input)
    {
        var name = (input ?? "").Trim();
        if (name.EndsWith("://", StringComparison.Ordinal))
            name = name[..^3];
        else if (name.EndsWith(":", StringComparison.Ordinal))
            name = name[..^1];
        return name.Trim();
    }

    /// <summary>校验协议名；合法返回 null，否则返回错误提示语言键</summary>
    public static string? ValidateProtocolName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "UrlProtocol.Validate.NameEmpty";
        if (name.Length > MaxProtocolNameLength) return "UrlProtocol.Validate.NameTooLong";
        if (!ProtocolNamePattern.IsMatch(name)) return "UrlProtocol.Validate.NameInvalid";
        return null;
    }

    /// <summary>清理目标程序路径（去掉首尾空白与可能的引号）</summary>
    public static string CleanProgramPath(string? input) =>
        (input ?? "").Trim().Trim('"').Trim();

    /// <summary>校验目标程序；合法返回 null，否则返回错误提示语言键</summary>
    public static string? ValidateProgram(string program) =>
        string.IsNullOrWhiteSpace(CleanProgramPath(program)) ? "UrlProtocol.Validate.ProgramEmpty" : null;

    /// <summary>未加引号时，用于识别可执行文件路径结尾（兼容含空格的未加引号路径）</summary>
    private static readonly Regex ProgramExtensionPattern =
        new(@"\.(exe|bat|cmd|com|msc|ps1)(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// 解析命令行字符串，返回 (可执行程序路径, 附加参数)。
    /// 支持带引号、不带引号以及含空格但不带引号的程序路径。
    /// </summary>
    public static (string Program, string ExtraArguments) ParseCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return ("", "");

        var text = commandLine.Trim();
        if (text.StartsWith('"'))
        {
            var endQuote = text.IndexOf('"', 1);
            if (endQuote < 0) return (text[1..], "");
            return (text[1..endQuote], text[(endQuote + 1)..].Trim());
        }

        // 兼容历史遗留的未加引号路径（例如 D:\Program Files\Clash Verge\clash-verge.exe "%1"）：
        // 优先以 .exe/.bat/.cmd 等扩展名结尾作为程序路径结束位置。
        var extMatch = ProgramExtensionPattern.Match(text);
        if (extMatch.Success)
        {
            var end = extMatch.Index + extMatch.Length;
            if (end < text.Length)
                return (text[..end], text[end..].Trim());
            return (text, "");
        }

        var firstSpace = text.IndexOf(' ');
        if (firstSpace < 0) return (text, "");
        return (text[..firstSpace], text[(firstSpace + 1)..].Trim());
    }

    /// <summary>生成使用的示例协议链接（如 daen://test）</summary>
    public static string BuildExampleUrl(string protocolName) =>
        $"{NormalizeProtocolName(protocolName)}://{UrlProtocolDefaults.ExampleParameter}";

    /// <summary>
    /// 根据注册表命令解析出目标程序与附加参数（去除末尾的 "%1" 占位符）。
    /// </summary>
    public static (string Program, string ExtraArguments) ParseHandlerCommand(string? commandLine)
    {
        var (program, rest) = ParseCommandLine(commandLine);
        if (!string.IsNullOrWhiteSpace(rest))
            rest = TrailingPlaceholderPattern.Replace(rest, "").Trim();
        return (program, rest);
    }

    /// <summary>
    /// 组合注册表命令：\"目标程序\" [附加参数] "%1"。
    /// 如果附加参数中已包含 %1 占位符，则不再自动追加（允许用户自定义 %1 的位置）。
    /// </summary>
    public static string BuildHandlerCommand(string program, string? extraArguments)
    {
        var cleaned = CleanProgramPath(program);
        var command = $"\"{cleaned}\"";
        var args = (extraArguments ?? "").Trim();
        if (args.Length > 0) command += " " + args;
        if (!args.Contains(UrlProtocolDefaults.UrlPlaceholder, StringComparison.OrdinalIgnoreCase))
            command += $" \"{UrlProtocolDefaults.UrlPlaceholder}\"";
        return command;
    }

    /// <summary>判断附加参数中是否已经手动写了 %1 占位符</summary>
    public static bool HasCustomPlaceholder(string? extraArguments) =>
        (extraArguments ?? "").Contains(UrlProtocolDefaults.UrlPlaceholder, StringComparison.OrdinalIgnoreCase);

    /// <summary>列出当前用户下已注册的 URL 协议</summary>
    public static List<UrlProtocolEntry> ListProtocols()
    {
        var result = new List<UrlProtocolEntry>();

        try
        {
            using var classes = Registry.CurrentUser.OpenSubKey(UrlProtocolDefaults.RegistryClassesPath);
            if (classes == null) return result;

            foreach (var name in classes.GetSubKeyNames())
            {
                // 跳过包含 "." 的项（通常是文件扩展名/程序 ID，不是协议）
                if (name.Contains('.')) continue;

                try
                {
                    using var key = classes.OpenSubKey(name);
                    if (key == null) continue;
                    if (key.GetValue(UrlProtocolDefaults.UrlProtocolValueName) == null) continue;

                    using var cmdKey = key.OpenSubKey(UrlProtocolDefaults.CommandSubKey);
                    if (cmdKey == null) continue;

                    var command = cmdKey.GetValue("") as string ?? "";
                    if (string.IsNullOrWhiteSpace(command)) continue;

                    var (program, extraArgs) = ParseHandlerCommand(command);
                    result.Add(new UrlProtocolEntry
                    {
                        ProtocolName = name,
                        Program = program,
                        ExtraArguments = extraArgs,
                        HandlerCommand = command
                    });
                }
                catch
                {
                    // 跳过无法读取的注册表项
                }
            }
        }
        catch
        {
            // 注册表读取失败返回已有结果
        }

        return result.OrderBy(e => e.ProtocolName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 新增或更新协议注册。
    /// originalProtocol 不为空表示编辑已有协议（允许改协议名，旧项会被移除）。
    /// 校验失败抛 InvalidOperationException（消息为语言键）。
    /// </summary>
    public static void SaveProtocol(string protocolInput, string programInput, string? extraArguments,
        string? originalProtocol = null)
    {
        var protocol = NormalizeProtocolName(protocolInput);
        var nameError = ValidateProtocolName(protocol);
        if (nameError != null) throw new InvalidOperationException(nameError);

        var program = CleanProgramPath(programInput);
        var programError = ValidateProgram(program);
        if (programError != null) throw new InvalidOperationException(programError);

        var original = string.IsNullOrWhiteSpace(originalProtocol)
            ? ""
            : NormalizeProtocolName(originalProtocol);

        using var classes = Registry.CurrentUser.CreateSubKey(UrlProtocolDefaults.RegistryClassesPath)
                           ?? throw new InvalidOperationException("UrlProtocol.Validate.RegistryFailed");

        if (!string.Equals(protocol, original, StringComparison.OrdinalIgnoreCase))
        {
            using var existing = classes.OpenSubKey(protocol);
            if (existing != null)
                throw new InvalidOperationException("UrlProtocol.Validate.NameExists");
        }

        using (var key = classes.CreateSubKey(protocol)
                         ?? throw new InvalidOperationException("UrlProtocol.Validate.RegistryFailed"))
        {
            key.SetValue("", string.Format(UrlProtocolDefaults.ProtocolDisplayNameFormat, protocol),
                RegistryValueKind.String);
            key.SetValue(UrlProtocolDefaults.UrlProtocolValueName, "", RegistryValueKind.String);

            using var cmdKey = key.CreateSubKey(UrlProtocolDefaults.CommandSubKey)
                               ?? throw new InvalidOperationException("UrlProtocol.Validate.RegistryFailed");
            cmdKey.SetValue("", BuildHandlerCommand(program, extraArguments), RegistryValueKind.String);
        }

        // 编辑时修改了协议名：删除旧协议项
        if (original.Length > 0 && !string.Equals(protocol, original, StringComparison.OrdinalIgnoreCase))
            classes.DeleteSubKeyTree(original, throwOnMissingSubKey: false);
    }

    /// <summary>删除当前用户下的协议注册项</summary>
    public static void DeleteProtocol(string protocolInput)
    {
        var protocol = NormalizeProtocolName(protocolInput);
        var nameError = ValidateProtocolName(protocol);
        if (nameError != null) throw new InvalidOperationException(nameError);

        using var classes = Registry.CurrentUser.OpenSubKey(UrlProtocolDefaults.RegistryClassesPath, writable: true)
                           ?? throw new InvalidOperationException("UrlProtocol.Validate.RegistryFailed");

        using (var key = classes.OpenSubKey(protocol))
        {
            if (key == null) throw new InvalidOperationException("UrlProtocol.Validate.NotExists");
            if (key.GetValue(UrlProtocolDefaults.UrlProtocolValueName) == null)
                throw new InvalidOperationException("UrlProtocol.Validate.NotExists");
        }

        classes.DeleteSubKeyTree(protocol, throwOnMissingSubKey: false);
    }

    /// <summary>
    /// 使用系统 Shell 打开协议链接（会完整走注册表协议处理流程，启动目标程序）。
    /// </summary>
    public static void OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }
}
