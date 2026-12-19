using System.Text;

namespace DaenEnv.Services;

/// <summary>SSH config 中的一个 Host 配置块</summary>
public sealed class SshHostBlock
{
    /// <summary>Host 行在文件中的起始行号（0 开始）</summary>
    public int StartIndex { get; set; }
    /// <summary>下一个 Host 行之前的结束行号（不含）</summary>
    public int EndIndex { get; set; }
    public string HostAlias { get; set; } = "";
    public string HostName { get; set; } = "";
    public string UserName { get; set; } = "";
    /// <summary>已解析为绝对路径的私钥路径</summary>
    public string IdentityFile { get; set; } = "";
}

/// <summary>
/// ~/.ssh/config 读写工具：
/// - 解析所有 Host 配置块（保留原有注释、缩进与其他指令）；
/// - 添加 / 更新 / 删除 Host 块；
/// - 支持 ~、环境变量、带引号路径与 Windows 双反斜杠路径。
/// </summary>
public static class SshConfigFile
{
    public static List<SshHostBlock> ReadBlocks(string configPath, string userProfile = "")
    {
        var blocks = new List<SshHostBlock>();
        if (!File.Exists(configPath)) return blocks;
        var lines = ReadLines(configPath);
        var starts = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (IsHostLine(lines[i])) starts.Add(i);
        }

        for (var n = 0; n < starts.Count; n++)
        {
            var start = starts[n];
            var end = n + 1 < starts.Count ? starts[n + 1] : lines.Count;
            var block = new SshHostBlock { StartIndex = start, EndIndex = end };

            // Host 行：支持 Host a b c，优先取第一个非通配符别名
            var hostDirective = ParseDirective(lines[start].Trim());
            var tokens = hostDirective.Value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var alias = tokens.FirstOrDefault(t => !t.Contains('*') && !t.Contains('?'))
                        ?? tokens.FirstOrDefault() ?? "";
            block.HostAlias = Unquote(alias);

            for (var i = start + 1; i < end; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
                var (key, value) = ParseDirective(trimmed);
                if (key.Equals("HostName", StringComparison.OrdinalIgnoreCase) && block.HostName.Length == 0)
                    block.HostName = Unquote(value);
                else if (key.Equals("User", StringComparison.OrdinalIgnoreCase) && block.UserName.Length == 0)
                    block.UserName = Unquote(value);
                else if (key.Equals("IdentityFile", StringComparison.OrdinalIgnoreCase) && block.IdentityFile.Length == 0)
                    block.IdentityFile = ResolveIdentityFile(value, userProfile);
            }
            if (block.HostName.Length == 0) block.HostName = block.HostAlias;
            blocks.Add(block);
        }
        return blocks;
    }

    public static bool HostAliasExists(
        string configPath, string hostAlias, int excludeStartIndex, string userProfile = "")
    {
        foreach (var block in ReadBlocks(configPath, userProfile))
        {
            if (block.StartIndex == excludeStartIndex) continue;
            if (block.HostAlias.Equals(hostAlias, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public static string ReadHostAliasesForIdentityFile(
        string configPath, string identityFile, string userProfile = "")
    {
        var aliases = new List<string>();
        foreach (var block in ReadBlocks(configPath, userProfile))
        {
            if (!PathsEqual(block.IdentityFile, identityFile)) continue;
            if (block.HostAlias.Length == 0) continue;
            if (!aliases.Any(a => a.Equals(block.HostAlias, StringComparison.OrdinalIgnoreCase)))
                aliases.Add(block.HostAlias);
        }
        return string.Join(", ", aliases);
    }

    public static void AddBlock(
        string configPath, string hostAlias, string hostName, string userName, string identityFile)
    {
        var lines = ReadLines(configPath);
        if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
        lines.Add($"Host {hostAlias}");
        lines.Add($"    HostName {hostName}");
        lines.Add($"    User {userName}");
        lines.Add($"    IdentityFile {FormatIdentityFile(identityFile)}");
        lines.Add("    PreferredAuthentications publickey");
        WriteLines(configPath, lines);
    }

    public static void UpdateBlock(
        string configPath, SshHostBlock original, string hostAlias, string hostName,
        string userName, string identityFile, string userProfile = "")
    {
        var lines = ReadLines(configPath);
        var blocks = ReadBlocks(configPath, userProfile);
        var target = FindBlock(blocks, original);
        if (target == null)
            throw new InvalidOperationException("Git.Identity.HostBlockNotFound");

        var oldBlockLines = lines.GetRange(target.StartIndex, target.EndIndex - target.StartIndex);
        var newBlockLines = new List<string>();
        var hostAdded = false;
        var hostNameAdded = false;
        var userAdded = false;
        var identityAdded = false;

        foreach (var line in oldBlockLines)
        {
            var trimmed = line.Trim();
            if (IsHostLine(line))
            {
                if (!hostAdded) newBlockLines.Add($"Host {hostAlias}");
                hostAdded = true;
                continue;
            }
            if (trimmed.Length > 0 && !trimmed.StartsWith('#') && !trimmed.StartsWith(';'))
            {
                var (key, _) = ParseDirective(trimmed);
                if (key.Equals("HostName", StringComparison.OrdinalIgnoreCase))
                {
                    if (!hostNameAdded) newBlockLines.Add($"    HostName {hostName}");
                    hostNameAdded = true;
                    continue;
                }
                if (key.Equals("User", StringComparison.OrdinalIgnoreCase))
                {
                    if (!userAdded) newBlockLines.Add($"    User {userName}");
                    userAdded = true;
                    continue;
                }
                if (key.Equals("IdentityFile", StringComparison.OrdinalIgnoreCase))
                {
                    if (!identityAdded) newBlockLines.Add($"    IdentityFile {FormatIdentityFile(identityFile)}");
                    identityAdded = true;
                    continue;
                }
            }
            newBlockLines.Add(line);
        }

        if (!hostAdded) newBlockLines.Insert(0, $"Host {hostAlias}");
        var insertIndex = 1;
        if (!hostNameAdded) newBlockLines.Insert(insertIndex++, $"    HostName {hostName}");
        if (!userAdded) newBlockLines.Insert(insertIndex++, $"    User {userName}");
        if (!identityAdded) newBlockLines.Insert(insertIndex, $"    IdentityFile {FormatIdentityFile(identityFile)}");

        lines.RemoveRange(target.StartIndex, target.EndIndex - target.StartIndex);
        lines.InsertRange(target.StartIndex, newBlockLines);
        WriteLines(configPath, lines);
    }

    public static void RemoveBlock(
        string configPath, SshHostBlock original, string userProfile = "")
    {
        var lines = ReadLines(configPath);
        var blocks = ReadBlocks(configPath, userProfile);
        var target = FindBlock(blocks, original);
        if (target == null) return;

        var end = target.EndIndex;
        // 保留紧挨下一个 Host 的尾部注释/空行（通常属于下一个配置块）
        while (end > target.StartIndex + 1)
        {
            var trimmed = lines[end - 1].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                end--;
            else
                break;
        }
        var start = target.StartIndex;
        // 如果前面紧挨着的是纯分隔空行则保留（无害）；删除块本身
        lines.RemoveRange(start, Math.Max(0, end - start));
        WriteLines(configPath, lines);
    }

    private static SshHostBlock? FindBlock(List<SshHostBlock> blocks, SshHostBlock original)
    {
        var direct = blocks.FirstOrDefault(b => b.StartIndex == original.StartIndex);
        if (direct != null &&
            direct.HostAlias.Equals(original.HostAlias, StringComparison.OrdinalIgnoreCase) &&
            PathsEqual(direct.IdentityFile, original.IdentityFile))
            return direct;
        return blocks.FirstOrDefault(b =>
                   b.HostAlias.Equals(original.HostAlias, StringComparison.OrdinalIgnoreCase) &&
                   PathsEqual(b.IdentityFile, original.IdentityFile))
               ?? blocks.FirstOrDefault(b =>
                   b.HostAlias.Equals(original.HostAlias, StringComparison.OrdinalIgnoreCase));
    }

    public static string ResolveIdentityFile(string raw, string userProfile)
    {
        var text = Unquote((raw ?? "").Trim());
        if (text.Length == 0) return "";
        if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = string.IsNullOrEmpty(userProfile)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : userProfile;
            text = Path.Combine(home, text[2..]);
        }
        text = Environment.ExpandEnvironmentVariables(text);
        // 兼容 Windows ssh config 中常见的双反斜杠写法（C:\\Users\\...）
        if (text.Length >= 3 && char.IsLetter(text[0]) && text[1] == ':' && text[2] == '\\')
            text = text.Replace("\\\\", "\\");
        try
        {
            if (!Path.IsPathFullyQualified(text))
            {
                var home = string.IsNullOrEmpty(userProfile)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : userProfile;
                text = Path.Combine(home, text);
            }
            return Path.GetFullPath(text);
        }
        catch
        {
            return text;
        }
    }

    public static string FormatIdentityFile(string fullPath)
    {
        var text = fullPath.Replace('\\', '/');
        if (text.Contains(' ')) return $"\"{text}\"";
        return text;
    }

    private static bool IsHostLine(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.Length < 4) return false;
        if (!trimmed.StartsWith("Host", StringComparison.OrdinalIgnoreCase)) return false;
        if (trimmed.Length == 4) return false;
        var next = trimmed[4];
        return char.IsWhiteSpace(next) || next == '=';
    }

    private static (string Key, string Value) ParseDirective(string trimmed)
    {
        var splitIndex = -1;
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]) || trimmed[i] == '=')
            {
                splitIndex = i;
                break;
            }
        }
        if (splitIndex <= 0) return ("", "");
        var key = trimmed[..splitIndex].Trim();
        var value = trimmed[splitIndex..].TrimStart();
        if (value.StartsWith('=')) value = value[1..].TrimStart();
        return (key, value);
    }

    private static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1];
        return value;
    }

    private static bool PathsEqual(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ReadLines(string path)
    {
        if (!File.Exists(path)) return new List<string>();
        var text = File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = text.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static void WriteLines(string path, List<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var newline = Environment.NewLine;
        var output = lines.Count == 0 ? "" : string.Join(newline, lines) + newline;
        File.WriteAllText(path, output, new UTF8Encoding(false));
    }
}
