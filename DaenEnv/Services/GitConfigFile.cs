using System.Text;

namespace DaenEnv.Services;

/// <summary>
/// Git 配置文件（.gitconfig / 仓库 .git\config）读写工具：
/// - 读取指定 section 的键值（键名不区分大小写）；
/// - 编辑时保留文件中其他 section、注释与原有顺序；
/// - 仅在目标 section 内更新/新增/删除键。
/// </summary>
public static class GitConfigFile
{
    private static readonly char[] SectionTrim = { ' ', '\t' };

    /// <summary>读取指定 section 的键值字典（键名不区分大小写，重复键后者覆盖前者）</summary>
    public static Dictionary<string, string> ReadSection(string path, string sectionName)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;

        string[] lines;
        try { lines = File.ReadAllText(path).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); }
        catch { return result; }

        var current = "";
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('['))
            {
                current = ParseSectionName(line);
                continue;
            }
            if (!current.Equals(sectionName, StringComparison.OrdinalIgnoreCase)) continue;
            if (TryParseKeyValue(line, out var key, out var value))
                result[key] = value;
        }
        return result;
    }

    /// <summary>
    /// 更新/新增/删除指定 section 的键：
    /// value 为 null 表示删除该键；section 不存在且存在非 null 值时自动创建。
    /// 保留文件其余内容、注释与原有换行风格。
    /// </summary>
    public static void SetSectionValues(string path, string sectionName, IReadOnlyDictionary<string, string?> values)
    {
        var exists = File.Exists(path);
        var rawText = exists ? File.ReadAllText(path) : "";
        var newline = rawText.Contains("\r\n") ? "\r\n" : rawText.Length == 0 ? Environment.NewLine : "\n";
        var normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Length == 0
            ? new List<string>()
            : normalized.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        if (!TryFindSectionRange(lines, sectionName, out var headerIndex, out var endIndex))
        {
            var hasValues = values.Values.Any(v => v != null);
            if (!hasValues)
            {
                if (!exists) return;
            }
            else
            {
                if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
                lines.Add($"[{sectionName}]");
                foreach (var (key, value) in values)
                {
                    if (value == null) continue;
                    lines.Add($"\t{key} = {value}");
                }
            }
        }
        else
        {
            var sectionStart = headerIndex + 1;
            var sectionEnd = endIndex;
            foreach (var (key, value) in values)
            {
                var matches = new List<int>();
                for (var i = sectionStart; i < sectionEnd; i++)
                {
                    var trimmed = lines[i].Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
                    if (TryParseKeyValue(trimmed, out var existingKey, out _) &&
                        existingKey.Equals(key, StringComparison.OrdinalIgnoreCase))
                        matches.Add(i);
                }

                if (value == null)
                {
                    for (var m = matches.Count - 1; m >= 0; m--)
                    {
                        lines.RemoveAt(matches[m]);
                        sectionEnd--;
                    }
                    continue;
                }

                var lineText = $"\t{key} = {value}";
                if (matches.Count > 0)
                {
                    lines[matches[0]] = lineText;
                    for (var m = matches.Count - 1; m >= 1; m--)
                    {
                        lines.RemoveAt(matches[m]);
                        sectionEnd--;
                    }
                }
                else
                {
                    // 插入在 section 最后一个非空行之后（跳过尾部空行）
                    var insertAt = sectionEnd;
                    while (insertAt > sectionStart && lines[insertAt - 1].Trim().Length == 0)
                        insertAt--;
                    lines.Insert(insertAt, lineText);
                    sectionEnd++;
                }
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var output = lines.Count == 0 ? "" : string.Join(newline, lines) + newline;
        File.WriteAllText(path, output, new UTF8Encoding(false));
    }

    private static bool TryFindSectionRange(
        List<string> lines, string sectionName, out int headerIndex, out int endIndex)
    {
        headerIndex = -1;
        endIndex = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (!trimmed.StartsWith('[')) continue;
            var name = ParseSectionName(trimmed);
            if (headerIndex < 0)
            {
                if (name.Equals(sectionName, StringComparison.OrdinalIgnoreCase))
                    headerIndex = i;
                continue;
            }
            // 找到下一个 section 头部
            endIndex = i;
            break;
        }
        if (headerIndex < 0) return false;
        if (endIndex < 0) endIndex = lines.Count;
        return true;
    }

    private static string ParseSectionName(string header)
    {
        var trimmed = header.Trim().TrimStart('[').TrimEnd(']').Trim();
        // 支持 [credential "..."] 之类带子 section 的头部，只取第一个词
        var space = trimmed.IndexOfAny(SectionTrim);
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private static bool TryParseKeyValue(string trimmed, out string key, out string value)
    {
        key = "";
        value = "";
        var eq = trimmed.IndexOf('=');
        if (eq > 0)
        {
            key = trimmed[..eq].Trim();
            value = trimmed[(eq + 1)..].Trim();
        }
        else
        {
            var ws = trimmed.IndexOfAny(SectionTrim);
            if (ws <= 0) return false;
            key = trimmed[..ws].Trim();
            value = trimmed[ws..].Trim();
        }
        if (key.Length == 0) return false;
        value = Unquote(value);
        return true;
    }

    private static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            value = value[1..^1];
        return value.Replace("\\\"", "\"").Replace("\\\\", "\\");
    }
}
