using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - 端口检测页面：
/// 输入端口检测是否被占用，展示占用进程的协议、地址、状态、PID、名称、路径、启动时间、内存等信息，并可结束进程。
/// </summary>
public sealed class PortCheckPage : UserControl
{
    private TextBox _portBox = null!;
    private Button _checkButton = null!;
    private TextBlock _summaryText = null!;
    private StackPanel _resultPanel = null!;
    private TextBlock _emptyText = null!;

    private int _lastPort;
    private List<PortUsageInfo> _lastResults = new();
    private bool _busy;

    public PortCheckPage()
    {
        BuildUi();
    }

    public void RefreshNow()
    {
    }

    public void RefreshLocalization()
    {
        BuildUi();
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.PortCheck"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PortCheck.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // ===== 输入卡片 =====
        var inputCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 16, 12)
        };
        var inputStack = new StackPanel { Spacing = 8 };
        inputStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PortCheck.Field.Port"),
            FontSize = 12,
            Opacity = 0.78
        });
        var inputRow = new Grid { ColumnSpacing = 8 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _portBox = new TextBox { PlaceholderText = LocalizationService.Tr("PortCheck.Placeholder.Port") };
        inputRow.Children.Add(_portBox);
        _checkButton = new Button
        {
            Content = LocalizationService.Tr("PortCheck.Action.Check"),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 88
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _checkButton.Style = accent as Style;
        _checkButton.Click += async (_, _) => await CheckAsync(_portBox.Text);
        Grid.SetColumn(_checkButton, 1);
        inputRow.Children.Add(_checkButton);
        inputStack.Children.Add(inputRow);
        inputStack.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("PortCheck.Hint")));
        inputCard.Child = inputStack;
        Grid.SetRow(inputCard, 1);
        root.Children.Add(inputCard);

        // ===== 结果卡片 =====
        var resultCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 16, 0)
        };
        var resultGrid = new Grid();
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _summaryText = new TextBlock
        {
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        resultGrid.Children.Add(_summaryText);

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("PortCheck.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 28, 0, 28)
        };
        _resultPanel = new StackPanel { Spacing = 6 };
        var resultContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        resultContent.Children.Add(_emptyText);
        resultContent.Children.Add(_resultPanel);
        var scroller = new ScrollViewer
        {
            Content = resultContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 1);
        resultGrid.Children.Add(scroller);
        resultCard.Child = resultGrid;
        Grid.SetRow(resultCard, 2);
        root.Children.Add(resultCard);

        Content = root;
    }

    private async Task CheckAsync(string? portText)
    {
        if (_busy) return;
        if (!int.TryParse((portText ?? "").Trim(), out var port) || port < 1 || port > 65535)
        {
            await ShowErrorAsync(LocalizationService.Tr("PortCheck.Error.Title"),
                LocalizationService.Tr("PortCheck.InvalidPort"));
            return;
        }

        _busy = true;
        _checkButton.IsEnabled = false;
        _summaryText.Text = LocalizationService.Tr("PortCheck.Checking");
        try
        {
            _lastPort = port;
            var results = await Task.Run(() => PortToolsService.GetPortUsage(port));
            _lastResults = results;
            RenderResults();
        }
        catch (Exception ex)
        {
            _summaryText.Text = LocalizationService.Tr("PortCheck.Failed");
            _emptyText.Text = ex.Message;
            _emptyText.Visibility = Visibility.Visible;
            _resultPanel.Children.Clear();
        }
        finally
        {
            _busy = false;
            _checkButton.IsEnabled = true;
        }
    }

    private void RenderResults()
    {
        _resultPanel.Children.Clear();
        if (_lastResults.Count == 0)
        {
            _summaryText.Text = string.Format(LocalizationService.Tr("PortCheck.Free"), _lastPort);
            _emptyText.Text = LocalizationService.Tr("PortCheck.FreeHint");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }
        _emptyText.Visibility = Visibility.Collapsed;
        _summaryText.Text = string.Format(LocalizationService.Tr("PortCheck.Occupied"), _lastPort, _lastResults.Count);
        foreach (var item in _lastResults)
            _resultPanel.Children.Add(BuildRow(item));
    }

    private UIElement BuildRow(PortUsageInfo item)
    {
        var card = new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 4 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock
        {
            Text = item.Protocol,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(item.Protocol == "TCP"
                ? Windows.UI.Color.FromArgb(255, 0, 120, 212)
                : Windows.UI.Color.FromArgb(255, 136, 90, 180)),
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(new TextBlock
        {
            Text = $"{item.LocalAddress}:{item.LocalPort}",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(new TextBlock
        {
            Text = item.State,
            FontSize = 12,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center
        });
        info.Children.Add(head);

        var fields = new List<(string Label, string Value, bool Wrap)>
        {
            (LocalizationService.Tr("PortCheck.Field.Pid"), item.Pid.ToString(), false),
            (LocalizationService.Tr("PortCheck.Field.ProcessName"), string.IsNullOrEmpty(item.ProcessName) ? "-" : item.ProcessName, false),
            (LocalizationService.Tr("PortCheck.Field.StartTime"), string.IsNullOrEmpty(item.StartTime) ? "-" : item.StartTime, false),
            (LocalizationService.Tr("PortCheck.Field.Memory"), string.IsNullOrEmpty(item.MemoryText) ? "-" : item.MemoryText, false),
            // 进程路径放到最下方并允许换行，避免长路径撑破布局或显示不全
            (LocalizationService.Tr("PortCheck.Field.ProcessPath"),
                string.IsNullOrEmpty(item.ProcessPath)
                    ? (string.IsNullOrEmpty(item.ProcessError) ? "-" : item.ProcessError)
                    : item.ProcessPath, true)
        };
        foreach (var (label, value, wrap) in fields)
        {
            var fieldGrid = new Grid();
            fieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            fieldGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fieldGrid.Children.Add(new TextBlock
            {
                Text = label + "：",
                FontSize = 12,
                Opacity = 0.62
            });
            var valueText = new TextBlock
            {
                Text = value,
                FontSize = 12,
                Opacity = 0.85,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                IsTextSelectionEnabled = true,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            Grid.SetColumn(valueText, 1);
            fieldGrid.Children.Add(valueText);
            info.Children.Add(fieldGrid);
        }
        grid.Children.Add(info);

        var killButton = new Button
        {
            Content = LocalizationService.Tr("PortCheck.Action.Kill"),
            Style = (Style)Application.Current.Resources["DangerActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 0, 0, 0),
            IsEnabled = item.Pid > 0 && item.Pid != 4
        };
        killButton.Click += async (_, _) => await KillProcessAsync(item);
        Grid.SetColumn(killButton, 1);
        grid.Children.Add(killButton);
        card.Child = grid;
        NginxUiHelpers.StyleListRow(card);

        var menu = new MenuFlyout();
        var killItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("PortCheck.Menu.Kill"),
            IsEnabled = item.Pid > 0 && item.Pid != 4
        };
        killItem.Click += async (_, _) => await KillProcessAsync(item);
        var copyPid = new MenuFlyoutItem { Text = LocalizationService.Tr("PortCheck.Menu.CopyPid") };
        copyPid.Click += (_, _) => CopyText(item.Pid.ToString());
        var copyPath = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("PortCheck.Menu.CopyPath"),
            IsEnabled = !string.IsNullOrEmpty(item.ProcessPath)
        };
        copyPath.Click += (_, _) => CopyText(item.ProcessPath);
        var copyAddress = new MenuFlyoutItem { Text = LocalizationService.Tr("PortCheck.Menu.CopyAddress") };
        copyAddress.Click += (_, _) => CopyText($"{item.LocalAddress}:{item.LocalPort}");
        menu.Items.Add(killItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(copyPid);
        menu.Items.Add(copyPath);
        menu.Items.Add(copyAddress);
        card.ContextFlyout = menu;
        return card;
    }

    private async Task KillProcessAsync(PortUsageInfo item)
    {
        if (_busy) return;
        var name = string.IsNullOrEmpty(item.ProcessName) ? item.Pid.ToString() : item.ProcessName;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("PortCheck.KillTitle"),
            string.Format(LocalizationService.Tr("PortCheck.KillConfirm"), name, item.Pid),
            LocalizationService.Tr("PortCheck.Action.Kill"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        _busy = true;
        try
        {
            await Task.Run(() => PortToolsService.KillProcess(item.Pid));
            _busy = false;
            await CheckAsync(_lastPort.ToString());
        }
        catch (Exception ex)
        {
            _busy = false;
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"),
                string.Format(LocalizationService.Tr("PortCheck.KillFailed"), ex.Message));
        }
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text ?? "");
            Clipboard.SetContent(package);
        }
        catch { /* 忽略 */ }
    }

    private Task ShowErrorAsync(string title, string message) =>
        ErrorDialogHelper.ShowCopyableAsync(XamlRoot, title, message);
}
