namespace DaenEnv.Services;

/// <summary>
/// 轻量 INI（MySQL my.ini）读写工具：
/// 按行解析、按节（[mysqld] / [client] 等）读写键值，尽量保留原文件中的注释和其他配置。
/// 只用于本项目修改 my.ini 里的少数配置项，不做完整 INI 语法实现。
/// </summary>
public static class IniDocument
{
    /// <summary>读取指定节下的键值（不存在返回 defaultValue；自动去掉值两侧的引号）</summary>
    public static string GetValue(string content, string section, string key, string defaultValue = "")
    {
        var lines = SplitLines(content);
        var inSection = false;
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                inSection = trimmed[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection) continue;

            var eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            var k = trimmed[..eq].Trim();
            if (!k.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            return Unquote(trimmed[(eq + 1)..].Trim());
        }
        return defaultValue;
    }

    /// <summary>设置指定节下的键值（存在则替换，不存在则插入到该节末尾；节不存在则追加到文件末尾）</summary>
    public static string SetValue(string content, string section, string key, string value)
    {
        var lines = SplitLines(content);
        var formatted = FormatValue(value);

        var sectionStart = -1;
        var sectionEnd = lines.Count;
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (!(trimmed.StartsWith('[') && trimmed.EndsWith(']'))) continue;

            if (sectionStart < 0)
            {
                if (trimmed[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase))
                    sectionStart = i;
            }
            else
            {
                sectionEnd = i;
                break;
            }
        }

        if (sectionStart < 0)
        {
            // 节不存在：追加到末尾
            if (lines.Count > 0 && lines[^1].Trim().Length > 0) lines.Add("");
            lines.Add($"[{section}]");
            lines.Add($"{key}={formatted}");
            return JoinLines(lines);
        }

        // 在节内查找已存在的键
        for (var i = sectionStart + 1; i < sectionEnd; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                continue;
            var eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            if (trimmed[..eq].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"{key}={formatted}";
                return JoinLines(lines);
            }
        }

        // 节内没有该键：插入到节内最后一个非空行之后（避免插到下一节前面）
        var insertAt = sectionEnd;
        for (var i = sectionEnd - 1; i > sectionStart; i--)
        {
            if (lines[i].Trim().Length > 0)
            {
                insertAt = i + 1;
                break;
            }
        }
        lines.Insert(insertAt, $"{key}={formatted}");
        return JoinLines(lines);
    }

    /// <summary>把文本按行拆分（去掉行尾 \r）</summary>
    private static List<string> SplitLines(string content)
    {
        if (string.IsNullOrEmpty(content)) return new List<string>();
        return content.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .ToList();
    }

    private static string JoinLines(List<string> lines) => string.Join("\r\n", lines);

    private static string Unquote(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }

    private static string FormatValue(string value)
    {
        if (value.Length == 0) return "";
        // 值和关键字里有空白/注释符号时用双引号包起来，避免 MySQL 解析错误
        var needsQuote = value.Any(c => c is ' ' or '\t' or '#' or ';');
        if (!needsQuote) return value;
        return $"\"{value.Replace("\"", "\\\"")}\"";
    }
}
