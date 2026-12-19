using DaenEnv.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 端口转发日志弹窗：
/// - 仅在窗口打开期间记录该规则的日志，关闭窗口后立即停止输出并清空内存日志；
/// - 日志不写入磁盘。
/// </summary>
public sealed class PortForwardLogWindow : ToolWindowBase
{
    private readonly string _ruleId;
    private readonly TextBox _logBox;
    private readonly DispatcherQueueTimer _refreshTimer;

    public PortForwardLogWindow(string ruleId, string displayName)
        : base(string.Format(LocalizationService.Tr("PortForward.Log.WindowTitle"), displayName),
            IconHelper.IconUtilitiesResource, 820, 580)
    {
        _ruleId = ruleId;
        var service = PortForwardService.Instance;

        var hint = NginxUiHelpers.Hint(LocalizationService.Tr("PortForward.Log.Hint"));
        hint.Margin = new Thickness(0, 0, 0, 8);

        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Text = LocalizationService.Tr("PortForward.Log.Empty")
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);

        _refreshTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(150);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => RefreshLog();

        var clearButton = new Button { Content = LocalizationService.Tr("PortForward.Log.Clear") };
        clearButton.Click += (_, _) =>
        {
            service.ClearLogs(_ruleId);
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
            Text = LocalizationService.Tr("PortForward.Log.CloseHint"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(hint);
        Grid.SetRow(_logBox, 1);
        BodyRoot.Children.Add(_logBox);
        Grid.SetRow(buttons, 2);
        BodyRoot.Children.Add(buttons);

        service.LogsChanged += OnLogsChanged;
        Closed += (_, _) =>
        {
            service.LogsChanged -= OnLogsChanged;
            _refreshTimer.Stop();
            service.DisableLogging(_ruleId);
        };

        service.EnableLogging(_ruleId);
        RefreshLog();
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
        var text = PortForwardService.Instance.GetLogsText(_ruleId);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("PortForward.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}
