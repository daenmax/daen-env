namespace DaenEnv.Services;

/// <summary>数据库服务端口已被占用时抛出的通用异常（PostgreSQL / Redis 使用）</summary>
public sealed class PortOccupiedException : Exception
{
    public int Port { get; }

    public PortOccupiedException(int port)
        : base($"Port {port} is already in use.")
    {
        Port = port;
    }
}
