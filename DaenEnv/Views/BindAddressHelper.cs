using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Views;

/// <summary>监听地址下拉项</summary>
public sealed record BindOption(string Value, string Label);

/// <summary>
/// 数据库服务监听地址（bind）编辑辅助：
/// 支持 127.0.0.1、localhost、本机局域网 IPv4 地址，以及叠加 IPv6（本机 ::1 / 局域网 ::）。
/// </summary>
public sealed class BindEditor
{
    public ComboBox Combo { get; private init; } = null!;
    public CheckBox Ipv6Check { get; private init; } = null!;

    /// <summary>当前选中的 IPv4/基础地址</summary>
    public string GetBase() =>
        (Combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "127.0.0.1";

    /// <summary>是否勾选同时支持 IPv6</summary>
    public bool Ipv6Enabled => Ipv6Check.IsChecked == true;

    public static BindEditor Create(string? rawCurrent)
    {
        var parsed = BindAddressHelper.Parse(rawCurrent);

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var selectedItem = (ComboBoxItem?)null;
        foreach (var option in BindAddressHelper.GetOptions(parsed.Base))
        {
            var item = new ComboBoxItem { Content = option.Label, Tag = option.Value };
            combo.Items.Add(item);
            if (selectedItem == null &&
                option.Value.Equals(parsed.Base, StringComparison.OrdinalIgnoreCase))
            {
                selectedItem = item;
            }
        }
        combo.SelectedItem = selectedItem ?? combo.Items.FirstOrDefault();

        var ipv6 = new CheckBox
        {
            Content = LocalizationService.Tr("Bind.Ipv6"),
            IsChecked = parsed.Ipv6,
            Margin = new Thickness(0, 4, 0, 0)
        };

        return new BindEditor { Combo = combo, Ipv6Check = ipv6 };
    }
}

/// <summary>监听地址解析/组合工具</summary>
public static class BindAddressHelper
{
    public static (string Base, bool Ipv6) Parse(string? raw)
    {
        var tokens = Tokens(raw);
        var baseAddr = tokens.FirstOrDefault(t => !t.Contains(':'))
                       ?? tokens.FirstOrDefault()
                       ?? "127.0.0.1";
        var hasIpv6 = tokens.Any(t => t.Contains(':'));
        return (baseAddr, hasIpv6);
    }

    public static string Compose(string baseAddr, bool ipv6, string separator)
    {
        if (!ipv6) return baseAddr;
        var loopback = IsLoopback(baseAddr);
        return baseAddr + separator + (loopback ? "::1" : "::");
    }

    public static List<BindOption> GetOptions(string baseAddr)
    {
        var options = new List<BindOption>();
        void Add(string value, string label)
        {
            if (options.Any(o => o.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) return;
            options.Add(new BindOption(value, label));
        }

        Add("127.0.0.1", LocalizationService.Tr("Bind.Option.LocalhostIpv4"));
        Add("localhost", LocalizationService.Tr("Bind.Option.LocalhostName"));
        Add("0.0.0.0", LocalizationService.Tr("Bind.Option.All"));

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    var ip = ua.Address.ToString();
                    Add(ip, string.Format(LocalizationService.Tr("Bind.Option.Lan"), ip));
                }
            }
        }
        catch
        {
            // 枚举网卡失败时只保留本机选项
        }

        if (!string.IsNullOrWhiteSpace(baseAddr) &&
            !options.Any(o => o.Value.Equals(baseAddr, StringComparison.OrdinalIgnoreCase)))
        {
            Add(baseAddr, string.Format(LocalizationService.Tr("Bind.Option.Current"), baseAddr));
        }
        return options;
    }

    public static bool IsLoopback(string value)
    {
        return value.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("::1", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> Tokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        return raw.Replace("\"", "").Replace("'", "")
            .Split(new[] { ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.TrimStart('-'))
            .Where(t => t.Length > 0)
            .ToList();
    }
}
