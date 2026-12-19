using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// Git 身份服务（基于文件的设计）：
/// - 读取 ~/.gitconfig 的 [user] 段作为全局身份（name/email/HostName）；
/// - 解析 ~/.ssh/config 的所有 Host 配置块，结合 IdentityFile 对应的 .pub 公钥末尾邮箱，
///   得到 Git 身份列表（用户名/邮箱/HostName/默认状态）；
/// - 设置默认身份时写入 ~/.gitconfig 的 name/email，并额外写入 HostName（Git 会忽略该键）；
/// - 管理 ~/.ssh 公私钥（ssh-keygen 创建、删除）；
/// - 读取/修改项目目录 .git\config 的 [user] 段实现项目私有身份切换。
/// </summary>
public sealed class GitIdentityService
{
    public const string DefaultKeyType = "ed25519";
    public const string RsaKeyType = "rsa";
    private const int ProcessTimeoutMs = 20000;
    private const string GlobalHostNameKey = "HostName";
    private const string ProjectSigningKey = "signingkey";

    public static GitIdentityService Instance { get; } = new();

    private readonly string _userProfile;

    /// <summary>可指定用户目录构造（默认当前用户目录，便于测试）</summary>
    public GitIdentityService(string? userProfile = null)
    {
        _userProfile = string.IsNullOrWhiteSpace(userProfile)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Path.GetFullPath(userProfile);
    }

    public string UserProfile => _userProfile;
    public string GitConfigPath => Path.Combine(_userProfile, ".gitconfig");
    public string SshDir => Path.Combine(_userProfile, ".ssh");
    public string SshConfigPath => Path.Combine(SshDir, "config");

    #region 全局 .gitconfig

    public GitGlobalIdentity ReadGlobalIdentity()
    {
        var section = GitConfigFile.ReadSection(GitConfigPath, "user");
        var hostName = GetValue(section, GlobalHostNameKey);
        return new GitGlobalIdentity
        {
            Name = GetValue(section, "name"),
            Email = GetValue(section, "email"),
            HostName = hostName,
            HasHostName = hostName.Trim().Length > 0
        };
    }

    /// <summary>把某个身份设为默认全局身份：写入 .gitconfig 的 name/email/HostName</summary>
    public void SetGlobalIdentity(GitIdentityInfo identity)
    {
        if (string.IsNullOrWhiteSpace(identity.UserName))
            throw new InvalidOperationException("Git.Validate.NameRequired");
        if (!IsValidEmail(identity.Email))
            throw new InvalidOperationException("Git.Validate.EmailInvalid");
        if (!IsValidHost(identity.HostName))
            throw new InvalidOperationException("Git.Validate.HostNameRequired");

        GitConfigFile.SetSectionValues(GitConfigPath, "user", new Dictionary<string, string?>
        {
            ["name"] = identity.UserName.Trim(),
            ["email"] = identity.Email.Trim(),
            [GlobalHostNameKey] = identity.HostName.Trim()
        });
    }

    private static string GetValue(Dictionary<string, string> section, string key) =>
        section.TryGetValue(key, out var value) ? value.Trim() : "";

    #endregion

    #region 身份列表（ssh config + 公钥邮箱）

    /// <summary>读取全部 Git 身份：来自 ~/.ssh/config 的 Host 块 + IdentityFile 对应公钥末尾邮箱</summary>
    public List<GitIdentityInfo> GetIdentities()
    {
        var result = new List<GitIdentityInfo>();
        var blocks = SshConfigFile.ReadBlocks(SshConfigPath, _userProfile);
        foreach (var block in blocks)
        {
            if (block.HostAlias.Length == 0) continue;
            if (block.HostAlias.Contains('*') || block.HostAlias.Contains('?')) continue;
            if (block.IdentityFile.Length == 0) continue;

            result.Add(new GitIdentityInfo
            {
                BlockIndex = block.StartIndex,
                HostAlias = block.HostAlias,
                HostName = block.HostName.Length > 0 ? block.HostName : block.HostAlias,
                UserName = block.UserName,
                Email = ReadPublicKeyEmail(block.IdentityFile),
                IdentityFile = block.IdentityFile,
                KeyName = Path.GetFileName(block.IdentityFile)
            });
        }

        var global = ReadGlobalIdentity();
        var matches = result.Where(i =>
            !string.IsNullOrWhiteSpace(global.Name) &&
            i.UserName.Equals(global.Name, StringComparison.OrdinalIgnoreCase) &&
            i.Email.Equals(global.Email, StringComparison.OrdinalIgnoreCase)).ToList();
        GitIdentityInfo? defaultIdentity = null;
        if (global.HasHostName)
        {
            defaultIdentity = matches.FirstOrDefault(i =>
                i.HostName.Equals(global.HostName, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            // 首次打开没有 HostName：在相同用户名+邮箱的身份里任选一个作为默认展示
            defaultIdentity = matches.FirstOrDefault();
        }
        if (defaultIdentity != null) defaultIdentity.IsDefault = true;
        return result;
    }

    private static readonly Regex EmailRegex = new(
        @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);

    /// <summary>读取公钥文件（IdentityFile + .pub）末尾注释中的邮箱</summary>
    public static string ReadPublicKeyEmail(string identityFile)
    {
        try
        {
            var pubPath = GetPublicKeyPath(identityFile);
            if (!File.Exists(pubPath)) return "";
            var firstLine = File.ReadLines(pubPath).FirstOrDefault() ?? "";
            var parts = firstLine.Split(new[] { ' ', '\t' }, 3, StringSplitOptions.RemoveEmptyEntries);
            var comment = parts.Length >= 3 ? parts[2].Trim() : "";
            var match = EmailRegex.Match(firstLine);
            if (match.Success) return match.Value;
            return comment;
        }
        catch
        {
            return "";
        }
    }

    private static string GetPublicKeyPath(string identityFile) =>
        identityFile.EndsWith(".pub", StringComparison.OrdinalIgnoreCase)
            ? identityFile
            : identityFile + ".pub";

    private static void UpdatePublicKeyComment(string identityFile, string email)
    {
        var pubPath = GetPublicKeyPath(identityFile);
        if (!File.Exists(pubPath))
            throw new InvalidOperationException("Git.Ssh.PublicKeyNotFound");
        var text = File.ReadAllText(pubPath).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = text.Split('\n').ToList();
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(lines[0]))
            throw new InvalidOperationException("Git.Ssh.PublicKeyInvalid");

        var firstLine = lines[0].Trim();
        var parts = firstLine.Split(new[] { ' ', '\t' }, 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new InvalidOperationException("Git.Ssh.PublicKeyInvalid");
        lines[0] = $"{parts[0]} {parts[1]} {email.Trim()}";
        File.WriteAllText(pubPath, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
    }

    #endregion

    #region 新增 / 修改 / 删除身份

    private static bool IsValidEmail(string? email)
    {
        var value = (email ?? "").Trim();
        if (value.Length == 0 || value.Any(char.IsWhiteSpace)) return false;
        return EmailRegex.IsMatch(value);
    }

    private static bool IsValidHost(string? host)
    {
        var value = (host ?? "").Trim();
        if (value.Length == 0 || value.Length > 253) return false;
        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) ||
                           c == '#' || c == ';' || c == '[' || c == ']' || c == '"' || c == '\''))
            return false;
        return true;
    }

    private static string SuggestKeyName(string userName, string email, string keyType)
    {
        var source = (email ?? "").Split('@')[0].Trim();
        if (source.Length == 0) source = (userName ?? "").Trim();
        var cleaned = new string(source
            .Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
            .ToArray()).Trim('_', '-');
        if (cleaned.Length == 0) cleaned = "git";
        var prefix = keyType == RsaKeyType ? "id_rsa_" : "id_ed25519_";
        return prefix + cleaned;
    }

    public async Task<GitIdentityInfo> AddIdentityAsync(GitIdentityCreateRequest request)
    {
        var userName = request.UserName?.Trim() ?? "";
        if (userName.Length == 0) throw new InvalidOperationException("Git.Validate.NameRequired");
        if (!IsValidEmail(request.Email)) throw new InvalidOperationException("Git.Validate.EmailInvalid");
        var hostName = request.HostName?.Trim() ?? "";
        if (!IsValidHost(hostName)) throw new InvalidOperationException("Git.Validate.HostNameRequired");
        var hostAlias = string.IsNullOrWhiteSpace(request.HostAlias)
            ? hostName
            : request.HostAlias.Trim();
        if (!IsValidHost(hostAlias)) throw new InvalidOperationException("Git.Validate.HostAliasInvalid");
        if (SshConfigFile.HostAliasExists(SshConfigPath, hostAlias, -1, _userProfile))
            throw new InvalidOperationException("Git.Validate.HostExists");

        string privateKeyPath;
        string email;
        string? generatedKeyName = null;
        if (request.CreateNewKey)
        {
            var keyType = request.KeyType is RsaKeyType or DefaultKeyType ? request.KeyType : DefaultKeyType;
            var keyName = request.KeyName?.Trim() ?? "";
            if (keyName.Length == 0) keyName = SuggestKeyName(userName, request.Email, keyType);
            email = request.Email.Trim();
            var created = await CreateSshKeyAsync(new SshKeyCreateRequest
            {
                Name = keyName,
                KeyType = keyType,
                Comment = email,
                Passphrase = request.Passphrase ?? ""
            });
            privateKeyPath = created.PrivateKeyPath;
            generatedKeyName = created.Name;
        }
        else
        {
            if (!IsSafeKeyName(request.ExistingKeyName, out var existingName))
                throw new InvalidOperationException("Git.Validate.KeyNameInvalid");
            privateKeyPath = Path.Combine(SshDir, existingName);
            if (!File.Exists(privateKeyPath) || !File.Exists(privateKeyPath + ".pub"))
                throw new InvalidOperationException("Git.Ssh.KeyNotFound");
            email = ReadPublicKeyEmail(privateKeyPath);
            if (!IsValidEmail(email))
            {
                email = request.Email.Trim();
                if (!IsValidEmail(email))
                    throw new InvalidOperationException("Git.Ssh.PublicKeyNoEmail");
                UpdatePublicKeyComment(privateKeyPath, email);
            }
        }

        try
        {
            SshConfigFile.AddBlock(SshConfigPath, hostAlias, hostName, userName, privateKeyPath);
        }
        catch
        {
            if (generatedKeyName != null)
            {
                try { DeleteSshKey(generatedKeyName); } catch { /* 忽略 */ }
            }
            throw;
        }

        var createdIdentity = GetIdentities().FirstOrDefault(i =>
            i.HostAlias.Equals(hostAlias, StringComparison.OrdinalIgnoreCase) &&
            PathsEqual(i.IdentityFile, privateKeyPath));
        return createdIdentity ?? new GitIdentityInfo
        {
            HostAlias = hostAlias,
            HostName = hostName,
            UserName = userName,
            Email = email,
            IdentityFile = privateKeyPath,
            KeyName = Path.GetFileName(privateKeyPath)
        };
    }

    public void UpdateIdentity(GitIdentityInfo original, GitIdentityEditRequest request)
    {
        var userName = request.UserName?.Trim() ?? "";
        if (userName.Length == 0) throw new InvalidOperationException("Git.Validate.NameRequired");
        if (!IsValidEmail(request.Email)) throw new InvalidOperationException("Git.Validate.EmailInvalid");
        var hostName = request.HostName?.Trim() ?? "";
        if (!IsValidHost(hostName)) throw new InvalidOperationException("Git.Validate.HostNameRequired");
        var hostAlias = string.IsNullOrWhiteSpace(request.HostAlias)
            ? hostName
            : request.HostAlias.Trim();
        if (!IsValidHost(hostAlias)) throw new InvalidOperationException("Git.Validate.HostAliasInvalid");
        if (SshConfigFile.HostAliasExists(SshConfigPath, hostAlias, original.BlockIndex, _userProfile))
            throw new InvalidOperationException("Git.Validate.HostExists");

        string keyPath = original.IdentityFile;
        if (!string.IsNullOrWhiteSpace(request.KeyName))
        {
            if (!IsSafeKeyName(request.KeyName, out var keyName))
                throw new InvalidOperationException("Git.Validate.KeyNameInvalid");
            keyPath = Path.Combine(SshDir, keyName);
            if (!File.Exists(keyPath) || !File.Exists(keyPath + ".pub"))
                throw new InvalidOperationException("Git.Ssh.KeyNotFound");
        }

        var block = FindBlock(original);
        if (block == null) throw new InvalidOperationException("Git.Identity.HostBlockNotFound");

        var email = request.Email.Trim();
        var currentPubEmail = ReadPublicKeyEmail(keyPath);
        if (!email.Equals(currentPubEmail, StringComparison.OrdinalIgnoreCase))
            UpdatePublicKeyComment(keyPath, email);

        SshConfigFile.UpdateBlock(SshConfigPath, block, hostAlias, hostName, userName, keyPath, _userProfile);

        // 如果修改的是当前默认身份，同步更新全局 .gitconfig，避免默认状态丢失
        var global = ReadGlobalIdentity();
        var wasDefault = IsDefaultIdentity(original, global);
        if (wasDefault)
        {
            GitConfigFile.SetSectionValues(GitConfigPath, "user", new Dictionary<string, string?>
            {
                ["name"] = userName,
                ["email"] = email,
                [GlobalHostNameKey] = hostName
            });
        }
    }

    public void DeleteIdentity(GitIdentityInfo identity)
    {
        var block = FindBlock(identity);
        if (block == null) return;
        SshConfigFile.RemoveBlock(SshConfigPath, block, _userProfile);
    }

    private static bool IsDefaultIdentity(GitIdentityInfo identity, GitGlobalIdentity global)
    {
        if (string.IsNullOrWhiteSpace(global.Name) || string.IsNullOrWhiteSpace(global.Email)) return false;
        if (!identity.UserName.Equals(global.Name, StringComparison.OrdinalIgnoreCase)) return false;
        if (!identity.Email.Equals(global.Email, StringComparison.OrdinalIgnoreCase)) return false;
        return !global.HasHostName ||
               identity.HostName.Equals(global.HostName, StringComparison.OrdinalIgnoreCase);
    }

    private SshHostBlock? FindBlock(GitIdentityInfo identity)
    {
        var blocks = SshConfigFile.ReadBlocks(SshConfigPath, _userProfile);
        return blocks.FirstOrDefault(b =>
                   b.StartIndex == identity.BlockIndex &&
                   b.HostAlias.Equals(identity.HostAlias, StringComparison.OrdinalIgnoreCase) &&
                   PathsEqual(b.IdentityFile, identity.IdentityFile))
               ?? blocks.FirstOrDefault(b =>
                   b.HostAlias.Equals(identity.HostAlias, StringComparison.OrdinalIgnoreCase) &&
                   PathsEqual(b.IdentityFile, identity.IdentityFile))
               ?? blocks.FirstOrDefault(b =>
                   b.HostAlias.Equals(identity.HostAlias, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    #region SSH 密钥管理

    private static bool IsSafeKeyName(string? name, out string normalized)
    {
        normalized = (name ?? "").Trim();
        if (normalized.Length == 0 || normalized.Length > 80) return false;
        if (normalized.StartsWith('.') || normalized.EndsWith('.') || normalized.EndsWith(' ')) return false;
        if (normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        if (normalized.Contains('/') || normalized.Contains('\\') ||
            normalized.Contains("..", StringComparison.Ordinal))
            return false;
        return true;
    }

    /// <summary>扫描 ~/.ssh 下所有公私钥对</summary>
    public List<SshKeyInfo> GetSshKeys()
    {
        var result = new List<SshKeyInfo>();
        try
        {
            if (!Directory.Exists(SshDir)) return result;
            foreach (var pubFile in Directory.GetFiles(SshDir, "*.pub"))
            {
                var pubName = Path.GetFileName(pubFile);
                var name = pubName[..^4];
                var privatePath = Path.Combine(SshDir, name);
                if (!File.Exists(privatePath)) continue;

                var publicKey = "";
                var keyType = "";
                var comment = "";
                try
                {
                    publicKey = File.ReadAllText(pubFile).Trim();
                    var firstLine = publicKey.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault() ?? "";
                    var parts = firstLine.Split(new[] { ' ', '\t' }, 3, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0) keyType = parts[0];
                    if (parts.Length > 2) comment = parts[2].Trim();
                }
                catch { /* 忽略单个密钥读取错误 */ }

                result.Add(new SshKeyInfo
                {
                    Name = name,
                    PrivateKeyPath = privatePath,
                    PublicKeyPath = pubFile,
                    KeyType = keyType,
                    Comment = comment,
                    PublicKey = publicKey,
                    HostAlias = SshConfigFile.ReadHostAliasesForIdentityFile(SshConfigPath, privatePath, _userProfile)
                });
            }
        }
        catch { /* 忽略目录读取错误 */ }
        return result.OrderBy(k => k.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>使用 ssh-keygen 创建公私钥对（自定义文件名）</summary>
    public async Task<SshKeyInfo> CreateSshKeyAsync(SshKeyCreateRequest request)
    {
        if (!IsSafeKeyName(request.Name, out var name))
            throw new InvalidOperationException("Git.Validate.KeyNameInvalid");
        if (request.KeyType != DefaultKeyType && request.KeyType != RsaKeyType)
            throw new InvalidOperationException("Git.Validate.KeyTypeInvalid");
        // 公钥注释必须为邮箱：Git 身份列表依赖公钥末尾注释中的邮箱关联身份
        if (!IsValidEmail(request.Comment))
            throw new InvalidOperationException("Git.Ssh.EmailRequired");

        Directory.CreateDirectory(SshDir);
        var privatePath = Path.Combine(SshDir, name);
        var publicPath = privatePath + ".pub";
        if (File.Exists(privatePath) || File.Exists(publicPath))
            throw new InvalidOperationException("Git.Ssh.KeyExists");

        var args = new List<string>
        {
            "-t", request.KeyType,
            "-f", privatePath,
            "-N", request.Passphrase ?? "",
            "-q"
        };
        if (request.KeyType == RsaKeyType)
        {
            args.Add("-b");
            args.Add("4096");
        }
        if (!string.IsNullOrWhiteSpace(request.Comment))
        {
            args.Add("-C");
            args.Add(request.Comment.Trim());
        }

        var (code, stdout, stderr) = await RunProcessAsync(ResolveSshKeygenExe(), args);
        if (code != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            if (string.IsNullOrWhiteSpace(detail)) detail = $"exit code {code}";
            throw new InvalidOperationException(string.Format(
                LocalizationService.Tr("Git.Ssh.GenerateFailed"), detail.Trim()));
        }
        if (!File.Exists(privatePath) || !File.Exists(publicPath))
            throw new InvalidOperationException("Git.Ssh.GenerateFailedNoFiles");

        return GetSshKeys().FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
               ?? new SshKeyInfo
               {
                   Name = name,
                   PrivateKeyPath = privatePath,
                   PublicKeyPath = publicPath,
                   KeyType = request.KeyType,
                   Comment = request.Comment?.Trim() ?? "",
                   PublicKey = File.ReadAllText(publicPath).Trim()
               };
    }

    /// <summary>删除 SSH 密钥对，并移除 ~/.ssh/config 中引用该密钥的 Host 配置块</summary>
    public void DeleteSshKey(string keyName)
    {
        if (!IsSafeKeyName(keyName, out var name))
            throw new InvalidOperationException("Git.Validate.KeyNameInvalid");
        var privatePath = Path.Combine(SshDir, name);
        var publicPath = privatePath + ".pub";
        if (File.Exists(privatePath)) File.Delete(privatePath);
        if (File.Exists(publicPath)) File.Delete(publicPath);

        // 移除引用该密钥的 ssh config 块（避免留下失效身份）
        for (var guard = 0; guard < 100; guard++)
        {
            var blocks = SshConfigFile.ReadBlocks(SshConfigPath, _userProfile);
            var referencing = blocks.FirstOrDefault(b => PathsEqual(b.IdentityFile, privatePath));
            if (referencing == null) break;
            SshConfigFile.RemoveBlock(SshConfigPath, referencing, _userProfile);
        }
    }

    #endregion

    #region 项目身份（直接读写 .git\config）

    /// <summary>解析项目文件夹下的 .git\config 路径（支持 .git 为目录或 gitdir 文件）</summary>
    public static string? ResolveProjectConfigPath(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return null;
        try
        {
            var gitPath = Path.Combine(folderPath, ".git");
            if (Directory.Exists(gitPath))
            {
                var config = Path.Combine(gitPath, "config");
                return File.Exists(config) ? config : null;
            }
            if (File.Exists(gitPath))
            {
                var firstLine = File.ReadLines(gitPath).FirstOrDefault()?.Trim() ?? "";
                if (firstLine.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    var dir = firstLine[7..].Trim();
                    if (!Path.IsPathFullyQualified(dir))
                        dir = Path.GetFullPath(Path.Combine(folderPath, dir));
                    var config = Path.Combine(dir, "config");
                    return File.Exists(config) ? config : null;
                }
            }
        }
        catch { /* 忽略 */ }
        return null;
    }

    /// <summary>读取项目文件夹当前 Git 身份（.git\config 中 user.name/email 为空则使用全局身份）</summary>
    public GitProjectIdentityInfo ReadProjectIdentity(string folderPath)
    {
        var info = new GitProjectIdentityInfo { FolderPath = folderPath ?? "" };
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            info.Error = "Git.Project.FolderNotFound";
            return info;
        }
        var full = Path.GetFullPath(folderPath);
        info.FolderPath = full;
        var configPath = ResolveProjectConfigPath(full);
        if (configPath == null)
        {
            info.Error = "Git.Project.NotRepo";
            return info;
        }
        info.ConfigPath = configPath;
        info.IsGitRepo = true;

        var local = GitConfigFile.ReadSection(configPath, "user");
        info.LocalName = GetValue(local, "name");
        info.LocalEmail = GetValue(local, "email");
        info.UsesPrivateIdentity = info.LocalName.Length > 0 || info.LocalEmail.Length > 0;

        var global = ReadGlobalIdentity();
        info.GlobalName = global.Name;
        info.GlobalEmail = global.Email;
        info.GlobalHostName = global.HostName;
        info.EffectiveName = info.LocalName.Length > 0 ? info.LocalName : global.Name;
        info.EffectiveEmail = info.LocalEmail.Length > 0 ? info.LocalEmail : global.Email;

        if (info.UsesPrivateIdentity)
        {
            var matched = GetIdentities().FirstOrDefault(i =>
                i.UserName.Equals(info.LocalName, StringComparison.OrdinalIgnoreCase) &&
                i.Email.Equals(info.LocalEmail, StringComparison.OrdinalIgnoreCase));
            info.MatchedIdentityHost = matched?.HostName ?? "";
        }
        return info;
    }

    /// <summary>
    /// 设置项目身份：
    /// identity 为 null 时清除本地 user.name/user.email（恢复使用全局身份）；
    /// 否则写入本地 [user] name/email，并在缺少时补充 signingkey =。
    /// </summary>
    public void SetProjectIdentity(string folderPath, GitIdentityInfo? identity)
    {
        var full = Path.GetFullPath(folderPath ?? "");
        var configPath = ResolveProjectConfigPath(full)
                         ?? throw new InvalidOperationException("Git.Project.NotRepo");
        if (identity == null)
        {
            GitConfigFile.SetSectionValues(configPath, "user", new Dictionary<string, string?>
            {
                ["name"] = null,
                ["email"] = null
            });
            return;
        }
        if (string.IsNullOrWhiteSpace(identity.UserName))
            throw new InvalidOperationException("Git.Validate.NameRequired");
        if (!IsValidEmail(identity.Email))
            throw new InvalidOperationException("Git.Validate.EmailInvalid");

        var current = GitConfigFile.ReadSection(configPath, "user");
        var updates = new Dictionary<string, string?>
        {
            ["name"] = identity.UserName.Trim(),
            ["email"] = identity.Email.Trim()
        };
        if (!current.ContainsKey(ProjectSigningKey))
            updates[ProjectSigningKey] = "";
        GitConfigFile.SetSectionValues(configPath, "user", updates);
    }

    #endregion

    #region 进程工具（ssh-keygen）

    private static string ResolveSshKeygenExe()
    {
        var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new[]
        {
            Path.Combine(systemDir, "OpenSSH", "ssh-keygen.exe"),
            Path.Combine(programFiles, "Git", "usr", "bin", "ssh-keygen.exe"),
            Path.Combine(programFiles, "Git", "usr", "bin", "ssh-keygen")
        };
        foreach (var candidate in candidates)
        {
            try { if (File.Exists(candidate)) return candidate; }
            catch { /* 忽略 */ }
        }
        return "ssh-keygen";
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, IEnumerable<string> args, int timeoutMs = ProcessTimeoutMs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start: {fileName}");
        var outTask = process.StandardOutput.ReadToEndAsync();
        var errTask = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* 忽略 */ }
            throw new TimeoutException($"{Path.GetFileName(fileName)} timed out.");
        }
        return (process.ExitCode, (await outTask).Trim(), (await errTask).Trim());
    }

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return Path.GetFullPath(a)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Equals(Path.GetFullPath(b)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
    }

    #endregion
}
