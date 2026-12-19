using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 本地代理日志弹窗：
/// - 仅在窗口打开期间开启该代理的日志记录，窗口关闭后立即停止输出并清空内存日志；
/// - 实时显示请求、认证、直连/上级代理转发与 CONNECT 隧道结果。
/// </summary>
public sealed class LocalProxyLogWindow : ToolWindowBase
{
    private readonly LocalProxyConfig _config;
    private readonly TextBox _logBox;
    private readonly DispatcherQueueTimer _refreshTimer;

    public LocalProxyLogWindow(LocalProxyConfig config)
        : base(BuildTitle(config), IconHelper.IconUtilitiesResource, 820, 580)
    {
        _config = config;
        var service = LocalProxyService.Instance;

        var infoText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        };
        infoText.Text = string.Format(LocalizationService.Tr("Proxy.Log.Info"),
            config.Protocol == LocalProxyProtocol.Http ? "HTTP" : "Socks5",
            config.ListenAddress, config.ListenPort,
            LocalProxyService.GetConnectionUrl(config, includeCredentials: false));
        var hint = NginxUiHelpers.Hint(LocalizationService.Tr("Proxy.Log.Hint"));
        hint.Margin = new Thickness(0, 0, 0, 8);

        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Text = LocalizationService.Tr("Proxy.Log.Empty")
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);

        _refreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(150);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => RefreshLog();

        var clearButton = new Button { Content = LocalizationService.Tr("Proxy.Log.Clear") };
        clearButton.Click += (_, _) =>
        {
            service.ClearLogs(_config.Id);
            RefreshLog();
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0)
        };
        buttons.Children.Add(clearButton);
        buttons.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Proxy.Log.ClearHint"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(infoText);
        Grid.SetRow(hint, 1);
        BodyRoot.Children.Add(hint);
        Grid.SetRow(_logBox, 2);
        BodyRoot.Children.Add(_logBox);
        Grid.SetRow(buttons, 3);
        BodyRoot.Children.Add(buttons);

        service.LogsChanged += OnLogsChanged;
        Closed += (_, _) =>
        {
            service.LogsChanged -= OnLogsChanged;
            _refreshTimer.Stop();
            service.DisableLogging(_config.Id);
        };

        service.EnableLogging(_config.Id);
        RefreshLog();
    }

    private static string BuildTitle(LocalProxyConfig config)
    {
        var displayName = string.IsNullOrWhiteSpace(config.Name)
            ? LocalizationService.Tr(config.Protocol == LocalProxyProtocol.Http
                ? "Proxy.DefaultName.Http"
                : "Proxy.DefaultName.Socks5")
            : config.Name;
        return string.Format(LocalizationService.Tr("Proxy.Log.WindowTitle"), displayName);
    }

    private void OnLogsChanged()
    {
        App.RunOnUi(() =>
        {
            if (_refreshTimer.IsRunning) return;
            _refreshTimer.Start();
        });
    }

    private void RefreshLog()
    {
        if (_logBox == null) return;
        var text = LocalProxyService.Instance.GetLogsText(_config.Id);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("Proxy.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}
