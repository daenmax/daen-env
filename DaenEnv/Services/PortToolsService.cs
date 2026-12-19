using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using DaenEnv.Models;

namespace DaenEnv.Services;

/// <summary>
/// 端口工具服务：
/// - 端口扫描：对指定 IP/域名的端口范围并发 TCP 连接探测；
/// - 端口检测：通过 GetExtendedTcpTable / GetExtendedUdpTable 获取占用端口的进程信息；
/// - 结束占用进程。
/// </summary>
public static class PortToolsService
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int UdpTableOwnerPid = 1;
    private const uint ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(
        IntPtr pUdpTable, ref int pdwSize, bool bOrder, int ulAf, int tableClass, uint reserved);

    #region 端口扫描

    /// <summary>扫描指定 IP 或域名的开放端口</summary>
    public static async Task<PortScanResult> ScanAsync(
        string target, int startPort, int endPort, int timeoutMs, int concurrency,
        IProgress<int>? progress, CancellationToken token)
    {
        var result = new PortScanResult
        {
            Target = target,
            StartPort = startPort,
            EndPort = endPort
        };
        var sw = Stopwatch.StartNew();
        try
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                result.Error = LocalizationService.Tr("PortScan.TargetRequired");
                return result;
            }
            target = target.Trim();
            if (startPort < 1 || endPort > 65535 || startPort > endPort)
            {
                result.Error = LocalizationService.Tr("PortScan.RangeInvalid");
                return result;
            }

            IPAddress? address;
            if (IPAddress.TryParse(target, out var typed))
            {
                address = typed;
            }
            else
            {
                var addrs = await Task.Run(() => Dns.GetHostAddressesAsync(target), token);
                address = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                          ?? addrs.FirstOrDefault();
                if (address == null)
                {
                    result.Error = LocalizationService.Tr("PortScan.ResolveEmpty");
                    return result;
                }
            }
            result.ResolvedAddress = address.ToString();

            var openPorts = new ConcurrentBag<int>();
            var nextPort = startPort - 1;
            var total = endPort - startPort + 1;
            var workerCount = Math.Clamp(concurrency, 1, Math.Max(1, total));
            var scanned = 0;

            var workers = new Task[workerCount];
            for (var i = 0; i < workerCount; i++)
            {
                workers[i] = Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        var port = Interlocked.Increment(ref nextPort);
                        if (port > endPort) break;
                        using var client = new TcpClient(address.AddressFamily);
                        using var portCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        portCts.CancelAfter(timeoutMs);
                        try
                        {
                            await client.ConnectAsync(address, port, portCts.Token);
                            openPorts.Add(port);
                        }
                        catch (OperationCanceledException)
                        {
                            // 端口超时或整体取消
                        }
                        catch { /* 连接失败即关闭 */ }
                        var done = Interlocked.Increment(ref scanned);
                        if (done == total || done % 32 == 0) progress?.Report(done);
                    }
                }, CancellationToken.None);
            }

            try
            {
                await Task.WhenAll(workers);
            }
            catch (OperationCanceledException)
            {
                // 下面的 token 状态判断取消
            }

            if (token.IsCancellationRequested) result.Cancelled = true;
            result.OpenPorts = openPorts.OrderBy(p => p).ToList();
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
        }
        catch (Exception ex)
        {
            result.Error = LocalizationService.Tr("PortScan.ScanFailed") + " " + ex.Message;
        }
        result.Elapsed = sw.Elapsed;
        return result;
    }

    #endregion

    #region 端口检测（占用进程）

    private sealed record RawPortRow
    {
        public bool IsTcp;
        public bool IsIpv6;
        public string LocalAddress = "";
        public int LocalPort;
        public string State = "";
        public int Pid;
    }

    /// <summary>检测指定端口被哪些进程占用（TCP 监听/连接 + UDP）</summary>
    public static List<PortUsageInfo> GetPortUsage(int port)
    {
        var rows = new List<RawPortRow>();
        try
        {
            ReadTcpTable(AfInet, false, port, rows);
            ReadTcpTable(AfInet6, true, port, rows);
            ReadUdpTable(AfInet, false, port, rows);
            ReadUdpTable(AfInet6, true, port, rows);
        }
        catch
        {
            // 下面继续尝试返回已有结果
        }

        var processCache = new Dictionary<int, (string Name, string Path, string Start, string Memory, string Error)>();
        foreach (var row in rows)
        {
            if (!processCache.TryGetValue(row.Pid, out var info))
            {
                info = GetProcessInfo(row.Pid);
                processCache[row.Pid] = info;
            }
        }

        // 监听状态优先，其次按协议/地址排序
        return rows
            .OrderByDescending(r => r.State == "LISTEN")
            .ThenBy(r => r.IsTcp ? 0 : 1)
            .ThenBy(r => r.LocalAddress)
            .Select(r =>
            {
                var info = processCache[r.Pid];
                return new PortUsageInfo
                {
                    Protocol = r.IsTcp ? "TCP" : "UDP",
                    LocalAddress = r.LocalAddress,
                    LocalPort = r.LocalPort,
                    State = r.State,
                    Pid = r.Pid,
                    ProcessName = info.Name,
                    ProcessPath = info.Path,
                    StartTime = info.Start,
                    MemoryText = info.Memory,
                    ProcessError = info.Error
                };
            })
            .GroupBy(r => (r.Protocol, r.LocalAddress, r.LocalPort, r.State, r.Pid))
            .Select(g => g.First())
            .ToList();
    }

    private static (string Name, string Path, string Start, string Memory, string Error) GetProcessInfo(int pid)
    {
        if (pid <= 0)
            return ("System Idle Process", "", "", "", "");
        try
        {
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            var path = "";
            var error = "";
            try { path = process.MainModule?.FileName ?? ""; }
            catch (Exception ex)
            {
                error = ex is System.ComponentModel.Win32Exception
                    ? LocalizationService.Tr("PortCheck.PathAccessDenied")
                    : ex.Message;
            }
            var start = "";
            try { start = process.StartTime.ToString("yyyy-MM-dd HH:mm:ss"); }
            catch { /* 系统进程可能无权限 */ }
            var memory = "";
            try
            {
                var mb = process.WorkingSet64 / (1024.0 * 1024.0);
                memory = $"{mb:0.0} MB";
            }
            catch { /* 忽略 */ }
            return (name, path, start, memory, error);
        }
        catch
        {
            return (LocalizationService.Tr("PortCheck.ProcessExited"), "", "", "", "");
        }
    }

    private static byte[]? ReadTable(bool isTcp, int af, int tableClass)
    {
        var size = 0;
        var ret = isTcp
            ? GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, tableClass, 0)
            : GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, tableClass, 0);
        if (ret != ErrorInsufficientBuffer && ret != 0) return null;
        if (size <= 0) return null;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            ret = isTcp
                ? GetExtendedTcpTable(buffer, ref size, false, af, tableClass, 0)
                : GetExtendedUdpTable(buffer, ref size, false, af, tableClass, 0);
            if (ret != 0) return null;
            var bytes = new byte[size];
            Marshal.Copy(buffer, bytes, 0, size);
            return bytes;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static int NetworkPort(uint raw) =>
        (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    private static string TcpStateName(uint state) => state switch
    {
        1 => "CLOSED",
        2 => "LISTEN",
        3 => "SYN_SENT",
        4 => "SYN_RCVD",
        5 => "ESTABLISHED",
        6 => "FIN_WAIT1",
        7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT",
        9 => "CLOSING",
        10 => "LAST_ACK",
        11 => "TIME_WAIT",
        12 => "DELETE_TCB",
        _ => state.ToString()
    };

    private static void ReadTcpTable(int af, bool ipv6, int filterPort, List<RawPortRow> rows)
    {
        var bytes = ReadTable(true, af, TcpTableOwnerPidAll);
        if (bytes == null || bytes.Length < 4) return;
        var count = BitConverter.ToInt32(bytes, 0);
        var offset = 4;
        var rowSize = ipv6 ? 56 : 24;
        for (var i = 0; i < count; i++)
        {
            if (offset + rowSize > bytes.Length) break;
            int localPort;
            int pid;
            uint state;
            string localAddress;
            if (ipv6)
            {
                var addr = new byte[16];
                Array.Copy(bytes, offset, addr, 0, 16);
                localAddress = new IPAddress(addr).ToString();
                localPort = NetworkPort(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 20, 4)));
                state = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 48, 4));
                pid = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 52, 4));
            }
            else
            {
                var rawAddr = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
                localAddress = new IPAddress(BitConverter.GetBytes(rawAddr)).ToString();
                localPort = NetworkPort(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 8, 4)));
                state = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 0, 4));
                pid = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 20, 4));
            }
            if (localPort == filterPort)
            {
                rows.Add(new RawPortRow
                {
                    IsTcp = true,
                    IsIpv6 = ipv6,
                    LocalAddress = localAddress,
                    LocalPort = localPort,
                    State = TcpStateName(state),
                    Pid = pid
                });
            }
            offset += rowSize;
        }
    }

    private static void ReadUdpTable(int af, bool ipv6, int filterPort, List<RawPortRow> rows)
    {
        var bytes = ReadTable(false, af, UdpTableOwnerPid);
        if (bytes == null || bytes.Length < 4) return;
        var count = BitConverter.ToInt32(bytes, 0);
        var offset = 4;
        var rowSize = ipv6 ? 28 : 12;
        for (var i = 0; i < count; i++)
        {
            if (offset + rowSize > bytes.Length) break;
            int localPort;
            int pid;
            string localAddress;
            if (ipv6)
            {
                var addr = new byte[16];
                Array.Copy(bytes, offset, addr, 0, 16);
                localAddress = new IPAddress(addr).ToString();
                localPort = NetworkPort(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 20, 4)));
                pid = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 24, 4));
            }
            else
            {
                var rawAddr = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 0, 4));
                localAddress = new IPAddress(BitConverter.GetBytes(rawAddr)).ToString();
                localPort = NetworkPort(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4, 4)));
                pid = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 8, 4));
            }
            if (localPort == filterPort)
            {
                rows.Add(new RawPortRow
                {
                    IsTcp = false,
                    IsIpv6 = ipv6,
                    LocalAddress = localAddress,
                    LocalPort = localPort,
                    State = "BOUND",
                    Pid = pid
                });
            }
            offset += rowSize;
        }
    }

    /// <summary>结束占用端口的进程（含子进程树）；失败抛出异常</summary>
    public static void KillProcess(int pid)
    {
        if (pid <= 0) throw new InvalidOperationException("PortCheck.KillInvalidPid");
        using var process = Process.GetProcessById(pid);
        if (process.HasExited) return;
        process.Kill(entireProcessTree: true);
        try { process.WaitForExit(1500); } catch { /* 忽略 */ }
    }

    #endregion
}
