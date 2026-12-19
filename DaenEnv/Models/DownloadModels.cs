using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace DaenEnv.Models;

/// <summary>下载任务状态</summary>
public enum DownloadStatus
{
    /// <summary>排队等待</summary>
    Queued,

    /// <summary>下载中</summary>
    Downloading,

    /// <summary>已暂停（保留已下载部分，可继续）</summary>
    Paused,

    /// <summary>已完成</summary>
    Completed,

    /// <summary>失败</summary>
    Failed,

    /// <summary>已取消/已删除</summary>
    Removed
}

/// <summary>
/// 一个下载任务。属性变化会通知界面（进度条、百分比等实时刷新）。
/// 持久化时只保存必要字段到 &lt;数据目录&gt;\download\tasks.json。
/// </summary>
public sealed class DownloadTask : INotifyPropertyChanged
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _url = "";
    private string _fileName = "";
    private long _totalSize;
    private long _downloadedSize;
    private DownloadStatus _status = DownloadStatus.Queued;
    private string _errorMessage = "";
    private string _requestedBy = "";

    /// <summary>任务唯一 ID</summary>
    public string Id
    {
        get => _id;
        set => SetField(ref _id, value);
    }

    /// <summary>原始下载地址（不包含 GitHub 加速前缀）</summary>
    public string Url
    {
        get => _url;
        set => SetField(ref _url, value);
    }

    /// <summary>保存到 temp 目录里的文件名</summary>
    public string FileName
    {
        get => _fileName;
        set => SetField(ref _fileName, value);
    }

    /// <summary>文件总大小（字节，0 = 未知）</summary>
    public long TotalSize
    {
        get => _totalSize;
        set
        {
            if (SetField(ref _totalSize, value))
            {
                OnPropertyChanged(nameof(SizeText));
                OnPropertyChanged(nameof(Percent));
                OnPropertyChanged(nameof(ProgressText));
            }
        }
    }

    /// <summary>已下载大小（字节）</summary>
    public long DownloadedSize
    {
        get => _downloadedSize;
        set
        {
            if (SetField(ref _downloadedSize, value))
            {
                OnPropertyChanged(nameof(Percent));
                OnPropertyChanged(nameof(ProgressText));
            }
        }
    }

    /// <summary>状态</summary>
    public DownloadStatus Status
    {
        get => _status;
        set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsPausedOrQueued));
                OnPropertyChanged(nameof(StatusTextKey));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(CanPause));
                OnPropertyChanged(nameof(CanResume));
            }
        }
    }

    /// <summary>失败原因</summary>
    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    /// <summary>投递方标识（例如 java:OpenJDK JDK:27.0.1.1），仅用于调试/区分</summary>
    public string RequestedBy
    {
        get => _requestedBy;
        set => SetField(ref _requestedBy, value);
    }

    /// <summary>实际请求的下载地址（已应用 GitHub 加速前缀；未开始下载时为空）</summary>
    public string ResolvedUrl { get; set; } = "";

    /// <summary>开始下载时使用的代理模式（null = 历史任务未记录）</summary>
    public ProxyMode? DownloadProxyMode { get; set; }

    /// <summary>开始下载时使用的代理地址（DownloadProxyMode 为 Http/Socks5 时有效）</summary>
    public string DownloadProxyHost { get; set; } = "";

    /// <summary>开始下载时使用的代理端口</summary>
    public int DownloadProxyPort { get; set; }

    /// <summary>开始下载时是否应用了 GitHub 加速前缀</summary>
    public bool DownloadUsedGitHubAccelerator { get; set; }

    /// <summary>是否处于活动状态（排队或下载中）</summary>
    [JsonIgnore]
    public bool IsActive => Status is DownloadStatus.Queued or DownloadStatus.Downloading;

    /// <summary>是否可继续/暂停</summary>
    [JsonIgnore]
    public bool IsPausedOrQueued => Status is DownloadStatus.Paused or DownloadStatus.Queued or DownloadStatus.Failed;

    [JsonIgnore]
    public bool CanPause => Status is DownloadStatus.Queued or DownloadStatus.Downloading;

    [JsonIgnore]
    public bool CanResume => Status is DownloadStatus.Paused or DownloadStatus.Failed;

    /// <summary>进度百分比（0~100；总大小未知时返回 0）</summary>
    [JsonIgnore]
    public double Percent => TotalSize > 0
        ? Math.Clamp(DownloadedSize * 100.0 / TotalSize, 0, 100)
        : 0;

    /// <summary>大小显示：已下载 / 总大小（或未知）</summary>
    [JsonIgnore]
    public string SizeText => TotalSize > 0
        ? $"{FormatSize(DownloadedSize)} / {FormatSize(TotalSize)}"
        : FormatSize(DownloadedSize);

    /// <summary>状态文案的本地化 key</summary>
    [JsonIgnore]
    public string StatusTextKey => Status switch
    {
        DownloadStatus.Queued => "Download.Status.Queued",
        DownloadStatus.Downloading => "Download.Status.Downloading",
        DownloadStatus.Paused => "Download.Status.Paused",
        DownloadStatus.Completed => "Download.Status.Completed",
        DownloadStatus.Failed => "Download.Status.Failed",
        _ => "Download.Status.Removed"
    };

    /// <summary>进度文本（完成百分比或失败信息）</summary>
    [JsonIgnore]
    public string ProgressText => Status switch
    {
        DownloadStatus.Completed => "100%",
        DownloadStatus.Failed => ErrorMessage,
        _ when TotalSize > 0 => $"{Percent:0.0}%",
        _ => SizeText
    };

    /// <summary>把字节数格式化为易读文本</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double value = bytes;
        string[] units = { "KB", "MB", "GB", "TB" };
        var unitIndex = -1;
        do
        {
            value /= 1024;
            unitIndex++;
        } while (value >= 1024 && unitIndex < units.Length - 1);
        return $"{value:0.##} {units[unitIndex]}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
