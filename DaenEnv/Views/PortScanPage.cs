using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - 端口扫描页面：
/// 输入 IP 或域名与端口范围，并发探测开放端口并展示结果。
/// </summary>
public sealed class PortScanPage : UserControl
{
    private static readonly Dictionary<int, string> CommonServices = new()
    {
        [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS",
        [80] = "HTTP", [110] = "POP3", [143] = "IMAP", [443] = "HTTPS", [445] = "SMB",
        [1433] = "SQL Server", [1521] = "Oracle", [3306] = "MySQL", [3389] = "RDP",
        [5432] = "PostgreSQL", [6379] = "Redis", [8080] = "HTTP Alt", [27017] = "MongoDB"
    };

    private TextBox _targetBox = null!;
    private TextBox _startBox = null!;
    private TextBox _endBox = null!;
    private TextBox _timeoutBox = null!;
    private Button _startButton = null!;
    private Button _stopButton = null!;
    private ProgressBar _progressBar = null!;
    private TextBlock _progressText = null!;
    private TextBlock _summaryText = null!;
    private StackPanel _resultPanel = null!;
    private TextBlock _emptyText = null!;

    private CancellationTokenSource? _cts;
    private bool _scanning;
    private int _totalPorts;
    private int _scannedPorts;

    public PortScanPage()
    {
        BuildUi();
        Unloaded += (_, _) => CancelScan();
    }

    public void RefreshNow()
    {
    }

    public void RefreshLocalization()
    {
        CancelScan();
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
            Text = LocalizationService.Tr("Page.PortScan"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PortScan.Subtitle"),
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
        var inputStack = new StackPanel { Spacing = 10 };
        _targetBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("PortScan.Placeholder.Target")
        };
        inputStack.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortScan.Field.Target"), _targetBox));

        _startBox = new TextBox { Text = "1", PlaceholderText = "1" };
        _endBox = new TextBox { Text = "1024", PlaceholderText = "1024" };
        _timeoutBox = new TextBox { Text = "500", PlaceholderText = "500" };
        var rangeGrid = new Grid { ColumnSpacing = 10 };
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rangeGrid.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortScan.Field.StartPort"), _startBox));
        var endField = NginxUiHelpers.Field(LocalizationService.Tr("PortScan.Field.EndPort"), _endBox);
        Grid.SetColumn(endField, 1);
        rangeGrid.Children.Add(endField);
        var timeoutField = NginxUiHelpers.Field(LocalizationService.Tr("PortScan.Field.Timeout"), _timeoutBox);
        Grid.SetColumn(timeoutField, 2);
        rangeGrid.Children.Add(timeoutField);
        inputStack.Children.Add(rangeGrid);
        inputStack.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("PortScan.Hint.Range")));

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _startButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphPlay, 14),
                    new TextBlock { Text = LocalizationService.Tr("PortScan.Action.Start") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _startButton.Style = accent as Style;
        _startButton.Click += async (_, _) => await StartScanAsync();
        _stopButton = new Button
        {
            Content = LocalizationService.Tr("PortScan.Action.Stop"),
            IsEnabled = false
        };
        _stopButton.Click += (_, _) => CancelScan();
        actionRow.Children.Add(_startButton);
        actionRow.Children.Add(_stopButton);
        inputStack.Children.Add(actionRow);

        _progressBar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, Visibility = Visibility.Collapsed };
        _progressText = new TextBlock { FontSize = 12, Opacity = 0.7, Visibility = Visibility.Collapsed };
        inputStack.Children.Add(_progressBar);
        inputStack.Children.Add(_progressText);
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
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        };
        resultGrid.Children.Add(_summaryText);

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("PortScan.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 24)
        };
        _resultPanel = new StackPanel { Spacing = 4 };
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

    private async Task StartScanAsync()
    {
        if (_scanning) return;
        var target = _targetBox.Text.Trim();
        if (target.Length == 0)
        {
            await ShowErrorAsync(LocalizationService.Tr("PortScan.Error.Title"),
                LocalizationService.Tr("PortScan.TargetRequired"));
            return;
        }
        if (!int.TryParse(_startBox.Text.Trim(), out var start) ||
            !int.TryParse(_endBox.Text.Trim(), out var end) ||
            start < 1 || end > 65535 || start > end)
        {
            await ShowErrorAsync(LocalizationService.Tr("PortScan.Error.Title"),
                LocalizationService.Tr("PortScan.RangeInvalid"));
            return;
        }
        if (!int.TryParse(_timeoutBox.Text.Trim(), out var timeout) || timeout < 50 || timeout > 10000)
        {
            await ShowErrorAsync(LocalizationService.Tr("PortScan.Error.Title"),
                LocalizationService.Tr("PortScan.TimeoutInvalid"));
            return;
        }

        _scanning = true;
        _cts = new CancellationTokenSource();
        _totalPorts = end - start + 1;
        _scannedPorts = 0;
        _startButton.IsEnabled = false;
        _stopButton.IsEnabled = true;
        _progressBar.Visibility = Visibility.Visible;
        _progressBar.Maximum = _totalPorts;
        _progressBar.Value = 0;
        _progressText.Visibility = Visibility.Visible;
        _progressText.Text = string.Format(LocalizationService.Tr("PortScan.Progress"), 0, _totalPorts);
        _resultPanel.Children.Clear();
        _emptyText.Visibility = Visibility.Collapsed;
        _summaryText.Text = LocalizationService.Tr("PortScan.Scanning");

        var progress = new Progress<int>(done =>
        {
            _scannedPorts = done;
            if (_progressBar != null && _scanning)
            {
                _progressBar.Value = Math.Min(done, _progressBar.Maximum);
                _progressText.Text = string.Format(LocalizationService.Tr("PortScan.Progress"), done, _totalPorts);
            }
        });

        PortScanResult result;
        try
        {
            result = await PortToolsService.ScanAsync(target, start, end, timeout, 256, progress, _cts.Token);
        }
        catch (Exception ex)
        {
            result = new PortScanResult { Target = target, Error = ex.Message };
        }

        _scanning = false;
        _cts?.Dispose();
        _cts = null;
        _startButton.IsEnabled = true;
        _stopButton.IsEnabled = false;
        _progressBar.Visibility = Visibility.Collapsed;
        _progressText.Visibility = Visibility.Collapsed;

        ShowResult(result);
    }

    private void CancelScan()
    {
        try { _cts?.Cancel(); } catch { /* 忽略 */ }
    }

    private void ShowResult(PortScanResult result)
    {
        _resultPanel.Children.Clear();
        if (!string.IsNullOrEmpty(result.Error))
        {
            _summaryText.Text = LocalizationService.Tr("PortScan.Failed");
            _emptyText.Text = result.Error;
            _emptyText.Visibility = Visibility.Visible;
            return;
        }

        _summaryText.Text = string.Format(LocalizationService.Tr("PortScan.Summary"),
            result.Target,
            string.IsNullOrEmpty(result.ResolvedAddress) ? "-" : result.ResolvedAddress,
            result.OpenPorts.Count,
            result.Elapsed.TotalSeconds.ToString("0.00"));
        if (result.Cancelled)
            _summaryText.Text += " " + LocalizationService.Tr("PortScan.CancelledSuffix");

        if (result.OpenPorts.Count == 0)
        {
            _emptyText.Text = result.Cancelled
                ? LocalizationService.Tr("PortScan.CancelledEmpty")
                : LocalizationService.Tr("PortScan.NoOpenPorts");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }
        _emptyText.Visibility = Visibility.Collapsed;
        foreach (var port in result.OpenPorts)
        {
            var service = CommonServices.TryGetValue(port, out var name) ? name : "";
            var row = new Border
            {
                Background = new SolidColorBrush(Colors.Transparent),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(new TextBlock
            {
                Text = port.ToString(),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 124, 16))
            });
            var serviceText = new TextBlock
            {
                Text = string.IsNullOrEmpty(service)
                    ? LocalizationService.Tr("PortScan.OpenPort")
                    : $"{LocalizationService.Tr("PortScan.OpenPort")}  ·  {service}",
                FontSize = 12,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(serviceText, 1);
            grid.Children.Add(serviceText);
            row.Child = grid;
            NginxUiHelpers.StyleListRow(row);

            var menu = new MenuFlyout();
            var copyPort = new MenuFlyoutItem { Text = LocalizationService.Tr("PortScan.Menu.CopyPort") };
            copyPort.Click += (_, _) => CopyText(port.ToString());
            var copyHostPort = new MenuFlyoutItem { Text = LocalizationService.Tr("PortScan.Menu.CopyHostPort") };
            copyHostPort.Click += (_, _) => CopyText($"{result.Target}:{port}");
            menu.Items.Add(copyPort);
            menu.Items.Add(copyHostPort);
            row.ContextFlyout = menu;
            _resultPanel.Children.Add(row);
        }
    }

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
