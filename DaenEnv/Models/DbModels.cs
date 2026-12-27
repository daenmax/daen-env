using System.Text.Json.Serialization;

namespace DaenEnv.Models;

/// <summary>
/// db.json 根对象：按数据库引擎分类，每个引擎里是“版本号 -> 下载地址”。
/// 目前实现 MySQL，PostgreSQL / Redis 预留。
/// </summary>
public sealed class DbCatalog
{
    /// <summary>MySQL：版本号 -> 下载地址</summary>
    [JsonPropertyName("MySQL")]
    public Dictionary<string, string> MySql { get; set; } = new();

    /// <summary>PostgreSQL（预留）</summary>
    [JsonPropertyName("PostgreSQL")]
    public Dictionary<string, string> PostgreSql { get; set; } = new();

    /// <summary>Redis（预留）</summary>
    [JsonPropertyName("Redis")]
    public Dictionary<string, string> Redis { get; set; } = new();
}

/// <summary>一个可下载的 MySQL 版本（由 db.json 解析得到）</summary>
public sealed class MySqlDownload
{
    /// <summary>版本号（如 8.4.13.1）</summary>
    public string Version { get; set; } = "";

    /// <summary>下载地址（原始地址，不包含 GitHub 加速前缀）</summary>
    public string Url { get; set; } = "";

    /// <summary>从 URL 推导出的文件名（如 mysql-8.4.13.1-winx64.zip）</summary>
    public string FileName
    {
        get
        {
            try
            {
                return Path.GetFileName(new Uri(Url).AbsolutePath);
            }
            catch
            {
                return "";
            }
        }
    }
}

/// <summary>本地扫描到的已安装 MySQL 实例</summary>
public sealed class InstalledMySql
{
    /// <summary>对应 db.json 中的版本号</summary>
    public string Version { get; set; } = "";

    /// <summary>实际安装目录（如 &lt;安装根目录&gt;\8.4.13.1）</summary>
    public string InstallPath { get; set; } = "";

    /// <summary>监听端口（读 my.ini，默认 3306）</summary>
    public int Port { get; set; } = MySqlDefaults.DefaultPort;

    /// <summary>是否正在运行</summary>
    public bool IsRunning { get; set; }

    /// <summary>数据目录是否已初始化</summary>
    public bool IsInitialized { get; set; }

    /// <summary>安装时间文本（yyyy-MM-dd HH:mm）</summary>
    public string InstalledAt { get; set; } = "";

    /// <summary>保存的 root 密码（默认 root）</summary>
    public string RootPassword { get; set; } = MySqlDefaults.DefaultRootPassword;

    /// <summary>服务端字符集（读 my.ini，默认 utf8mb4）</summary>
    public string Charset { get; set; } = MySqlDefaults.DefaultCharset;

    /// <summary>数据目录</summary>
    public string DataDir { get; set; } = "";

    /// <summary>监听地址（my.ini bind-address）</summary>
    public string Bind { get; set; } = "";

    /// <summary>配置文件 my.ini 路径</summary>
    public string ConfigPath { get; set; } = "";

    /// <summary>错误日志文件路径</summary>
    public string LogPath { get; set; } = "";

    /// <summary>安装来源显示文案（当前固定为官方源）</summary>
    public string Source { get; set; } = "";
}

/// <summary>单个 MySQL 实例在 &lt;数据目录&gt;\config\mysql.json 中保存的元数据</summary>
public sealed class MySqlInstanceMeta
{
    /// <summary>root 密码（默认 root）</summary>
    public string RootPassword { get; set; } = MySqlDefaults.DefaultRootPassword;

    /// <summary>安装时间文本（yyyy-MM-dd HH:mm）</summary>
    public string InstalledAt { get; set; } = "";

    /// <summary>
    /// 本软件创建/修改过的用户密码（键为 user@host 小写）。
    /// MySQL 本身不保存明文密码，这里仅用于用户管理列表展示；外部已存在用户没有记录时显示 ******。
    /// </summary>
    public Dictionary<string, string> UserPasswords { get; set; } = new();
}

/// <summary>MySQL 用户账号（user@host）</summary>
public sealed class MySqlUserInfo
{
    public string User { get; set; } = "";
    public string Host { get; set; } = "";
    /// <summary>账号是否被锁定（mysql.user.account_locked = 'Y'）</summary>
    public bool IsLocked { get; set; }
    public string DisplayName => $"{User}@{Host}";
}

/// <summary>MySQL 数据库信息（用于数据库管理列表）</summary>
public sealed class MySqlDatabaseInfo
{
    public string Name { get; set; } = "";
    public string Charset { get; set; } = "";
    public string Collation { get; set; } = "";
}

/// <summary>MySQL 用户已有授权摘要（用于数据库权限编辑界面）</summary>
public sealed class MySqlUserGrants
{
    /// <summary>是否拥有全局权限（ON *.*）</summary>
    public bool HasGlobal { get; set; }

    /// <summary>按数据库授予权限的数据库名集合</summary>
    public HashSet<string> Databases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>一个可下载的 PostgreSQL 版本（由 db.json 解析得到）</summary>
public sealed class PostgreSqlDownload
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";

    public string FileName
    {
        get
        {
            try { return Path.GetFileName(new Uri(Url).AbsolutePath); }
            catch { return ""; }
        }
    }
}

/// <summary>本地扫描到的已安装 PostgreSQL 实例</summary>
public sealed class InstalledPostgreSql
{
    public string Version { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public int Port { get; set; } = PostgreSqlDefaults.DefaultPort;
    public bool IsRunning { get; set; }
    public bool IsInitialized { get; set; }
    public string InstalledAt { get; set; } = "";
    public string Password { get; set; } = PostgreSqlDefaults.DefaultPassword;
    public string Charset { get; set; } = PostgreSqlDefaults.DefaultCharset;
    /// <summary>监听地址（postgresql.conf listen_addresses）</summary>
    public string Bind { get; set; } = "";
    public string DataDir { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public string LogPath { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>PostgreSQL 数据库信息（数据库管理列表）</summary>
public sealed class PostgreSqlDatabaseInfo
{
    public string Name { get; set; } = "";
    public string Encoding { get; set; } = "";
    public string Owner { get; set; } = "";
}

/// <summary>PostgreSQL 角色权限级别</summary>
public enum PostgreSqlRolePrivilege
{
    /// <summary>普通用户</summary>
    Normal,
    /// <summary>可创建数据库（CREATEDB）</summary>
    CreateDb,
    /// <summary>超级用户（SUPERUSER）</summary>
    Superuser
}

/// <summary>PostgreSQL 用户/角色信息（用户管理列表）</summary>
public sealed class PostgreSqlUserInfo
{
    public string User { get; set; } = "";
    public bool IsSuperuser { get; set; }
    public bool CanCreateDb { get; set; }
    public bool CanLogin { get; set; }
    public string DisplayName => User;
}

/// <summary>PostgreSQL 实例元数据（保存在 data/config/postgresql.json）</summary>
public sealed class PostgreSqlInstanceMeta
{
    public string Password { get; set; } = PostgreSqlDefaults.DefaultPassword;
    public string InstalledAt { get; set; } = "";
    /// <summary>本软件创建/修改过的用户密码（键为小写用户名），用于列表展示</summary>
    public Dictionary<string, string> UserPasswords { get; set; } = new();
}

/// <summary>一个可下载的 Redis 版本（由 db.json 解析得到）</summary>
public sealed class RedisDownload
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";

    public string FileName
    {
        get
        {
            try { return Path.GetFileName(new Uri(Url).AbsolutePath); }
            catch { return ""; }
        }
    }
}

/// <summary>本地扫描到的已安装 Redis 实例</summary>
public sealed class InstalledRedis
{
    public string Version { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public int Port { get; set; } = RedisDefaults.DefaultPort;
    public string Bind { get; set; } = RedisDefaults.DefaultBind;
    public bool IsRunning { get; set; }
    public string InstalledAt { get; set; } = "";
    public string Password { get; set; } = "";
    public string DataDir { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public string LogPath { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>Redis 实例元数据（保存在 data/config/redis.json，记录配置文件中的 requirepass 用于一致性校验）</summary>
public sealed class RedisInstanceMeta
{
    public string Password { get; set; } = "";
}

/// <summary>PostgreSQL 模块常量</summary>
public static class PostgreSqlDefaults
{
    public const int DefaultPort = 5432;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const string DefaultPassword = "postgres";
    public const string DefaultCharset = "UTF8";
    public const string SuperUser = "postgres";
    public const string DefaultDatabase = "postgres";
    public const string DataDirName = "data";
    public const string PgCtlExeName = "pg_ctl.exe";
    public const string InitDbExeName = "initdb.exe";
    public const string PostgresExeName = "postgres.exe";
    public const string PsqlExeName = "psql.exe";
    public const string BinDirName = "bin";
    public const string ConfigFileName = "postgresql.conf";
    public const string LogFileName = "postgresql.log";
    public const string PidFileName = "postmaster.pid";
    public const string PgVersionFileName = "PG_VERSION";
    public const string WebsiteUrl = "https://www.postgresql.org/";
}

/// <summary>Redis 模块常量</summary>
public static class RedisDefaults
{
    public const int DefaultPort = 6379;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const string DefaultBind = "127.0.0.1";
    public const string ConfigFileName = "redis.conf";
    public const string DataDirName = "data";
    public const string LogFileName = "redis.log";
    public const string PidFileName = "redis.pid";
    public const string ServerExeName = "redis-server.exe";
    public const string CliExeName = "redis-cli.exe";
    public const string WebsiteUrl = "https://redis.io/";
}

/// <summary>MySQL 模块常量：集中管理默认值，避免硬编码散落</summary>
public static class MySqlDefaults
{
    public const int DefaultPort = 3306;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const string DefaultRootPassword = "root";
    public const string DefaultCharset = "utf8mb4";
    public const string DefaultCollation = "utf8mb4_unicode_ci";
    public const string DefaultStorageEngine = "InnoDB";
    public const string DefaultMaxConnections = "1000";
    public const string DefaultInnoDbBufferPoolSize = "64M";
    public const string DefaultWaitTimeout = "120";
    public const string DefaultMaxAllowedPacket = "16M";
    public const string DefaultInitConnect = "SET NAMES utf8mb4";
    /// <summary>IPv4 回环地址（本软件连接本机实例的默认主机）</summary>
    public const string LoopbackIPv4 = "127.0.0.1";
    /// <summary>IPv6 回环地址</summary>
    public const string LoopbackIPv6 = "::1";
    /// <summary>my.ini 中多个 bind-address 之间的分隔符（MySQL 8.0.13+ 支持）</summary>
    public const string BindAddressSeparator = ",";
    public const string IniFileName = "my.ini";
    public const string DataDirName = "data";
    public const string ErrorLogFileName = "mysql_error.log";
    public const string PidFileName = "mysqld.pid";
    public const string MysqldExeName = "mysqld.exe";
    public const string MySqlExeName = "mysql.exe";
    public const string MySqlAdminExeName = "mysqladmin.exe";
    public const string BinDirName = "bin";
    public const string WebsiteUrl = "https://www.mysql.com/";
}
