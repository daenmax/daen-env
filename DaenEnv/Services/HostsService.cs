using System.Text;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// HOSTS 服务：
/// - 读取系统 hosts 文件；
/// - 备份到 &lt;数据目录&gt;\hosts\hosts_备份名字（备份名必填）；
/// - 列出、查看、删除与恢复备份（写入系统 hosts，需要管理员权限）。
/// </summary>
public sealed class HostsService
{
    /// <summary>备份文件名前缀：hosts_备份名字</summary>
    public const string BackupPrefix = "hosts_";
    public const int MaxBackupNameLength = 100;

    public static HostsService Instance { get; } = new();

    private HostsService()
    {
    }

    /// <summary>系统 hosts 文件路径</summary>
    public string HostsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>备份目录（数据目录下 hosts）</summary>
    public string BackupsDir => DataPathService.HostsDir;

    #region 读取与写入 hosts

    public string ReadHostsText()
    {
        try
        {
            return File.Exists(HostsPath) ? File.ReadAllText(HostsPath) : "";
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"读取 hosts 失败：{ex.Message}", ex);
        }
    }

    /// <summary>当前进程是否有权限直接写入系统 hosts（不修改文件内容）</summary>
    public bool CanWriteHosts()
    {
        try
        {
            if (!File.Exists(HostsPath)) return false;
            using var stream = new FileStream(HostsPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>保存编辑后的 hosts 内容（行尾统一为 CRLF；无权限时可能抛 UnauthorizedAccessException）</summary>
    public void WriteHostsText(string content)
    {
        var normalized = (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        File.WriteAllText(HostsPath, normalized, new UTF8Encoding(false));
    }

    /// <summary>直接把备份内容写回系统 hosts（可能抛 UnauthorizedAccessException）</summary>
    public void RestoreBackupToHosts(string backupFilePath)
    {
        if (!IsBackupUnderDir(backupFilePath))
            throw new InvalidOperationException("Hosts.Backup.InvalidPath");
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("Backup file not found.", backupFilePath);
        var bytes = File.ReadAllBytes(backupFilePath);
        File.WriteAllBytes(HostsPath, bytes);
    }

    #endregion

    #region 备份管理

    /// <summary>校验备份名字（必填，不能包含路径分隔符/非法字符）</summary>
    public bool TryNormalizeBackupName(string? raw, out string normalized, out string errorKey)
    {
        normalized = "";
        errorKey = "";
        var name = (raw ?? "").Trim();
        if (name.Length == 0)
        {
            errorKey = "Hosts.Backup.NameRequired";
            return false;
        }
        if (name.Length > MaxBackupNameLength)
        {
            errorKey = "Hosts.Backup.NameTooLong";
            return false;
        }
        if (name.EndsWith('.') || name.EndsWith(' ') || name.StartsWith(' '))
        {
            errorKey = "Hosts.Backup.NameInvalid";
            return false;
        }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('\\') || name.Contains('/') || name.Contains("..", StringComparison.Ordinal))
        {
            errorKey = "Hosts.Backup.NameInvalid";
            return false;
        }
        normalized = name;
        return true;
    }

    public string GetBackupFilePath(string backupName) =>
        Path.Combine(BackupsDir, BackupPrefix + backupName);

    public List<HostsBackupInfo> ListBackups()
    {
        var result = new List<HostsBackupInfo>();
        try
        {
            Directory.CreateDirectory(BackupsDir);
            foreach (var file in Directory.GetFiles(BackupsDir))
            {
                var fileName = Path.GetFileName(file);
                if (!fileName.StartsWith(BackupPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                var name = fileName[BackupPrefix.Length..];
                if (name.Length == 0) continue;
                try
                {
                    var info = new FileInfo(file);
                    result.Add(new HostsBackupInfo
                    {
                        Name = name,
                        FileName = fileName,
                        FilePath = file,
                        CreatedAt = info.LastWriteTime,
                        Size = info.Length
                    });
                }
                catch { /* 忽略单个文件 */ }
            }
        }
        catch { /* 忽略 */ }
        return result.OrderByDescending(b => b.CreatedAt).ToList();
    }

    /// <summary>创建备份：备份名必填，文件名为 hosts_备份名字</summary>
    public HostsBackupInfo CreateBackup(string backupName, bool overwrite = false)
    {
        if (!TryNormalizeBackupName(backupName, out var normalized, out var errorKey))
            throw new InvalidOperationException(errorKey);

        Directory.CreateDirectory(BackupsDir);
        var targetPath = GetBackupFilePath(normalized);
        if (File.Exists(targetPath) && !overwrite)
            throw new InvalidOperationException("Hosts.Backup.Exists");

        if (File.Exists(HostsPath))
        {
            File.Copy(HostsPath, targetPath, overwrite: true);
        }
        else
        {
            File.WriteAllText(targetPath, "", new UTF8Encoding(false));
        }

        var info = new FileInfo(targetPath);
        return new HostsBackupInfo
        {
            Name = normalized,
            FileName = info.Name,
            FilePath = targetPath,
            CreatedAt = info.LastWriteTime,
            Size = info.Length
        };
    }

    public string ReadBackupText(string backupFilePath)
    {
        if (!IsBackupUnderDir(backupFilePath))
            throw new InvalidOperationException("Hosts.Backup.InvalidPath");
        if (!File.Exists(backupFilePath))
            throw new FileNotFoundException("Backup file not found.", backupFilePath);
        return File.ReadAllText(backupFilePath);
    }

    public void DeleteBackup(string backupFilePath)
    {
        if (!IsBackupUnderDir(backupFilePath))
            throw new InvalidOperationException("Hosts.Backup.InvalidPath");
        if (File.Exists(backupFilePath)) File.Delete(backupFilePath);
    }

    private bool IsBackupUnderDir(string path)
    {
        try
        {
            var dir = Path.GetFullPath(BackupsDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(path);
            return full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    #endregion
}
