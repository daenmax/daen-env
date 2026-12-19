using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - 端口转发页面：
/// - 管理多条 TCP / UDP 转发规则（监听地址、监听端口、转发地址、转发端口）；
/// - 启动/停止/编辑/复制/删除，右键菜单；
/// - 右键“查看日志”打开独立日志窗口，仅在窗口打开期间记录内存日志，关闭窗口即停止输出。
/// </summary>
public sealed class PortForwardPage : UserControl
{
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private StackPanel _listPanel = null!;
    private TextBlock _emptyText = null!;
    private TextBlock _status = null!;

    private string _lastSignature = "";
    private bool _pageLoaded;
    private bool _busy;

    public PortForwardPage()
    {
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _busy) return;
            RefreshIfChanged();
        };
        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshAll();
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };
        PortForwardService.Instance.Changed += OnServiceChanged;
        BuildUi();
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshAll();
    }

    public void RefreshLocalization()
    {
        BuildUi();
        RefreshAll();
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    private void OnServiceChanged()
    {
        App.RunOnUi(() =>
        {
            if (_pageLoaded && !_busy && _listPanel != null) RefreshIfChanged();
        });
    }

    private void BuildUi()
    {
        var root = new Grid();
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
            Text = LocalizationService.Tr("Page.PortForward"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PortForward.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // ===== 工具栏 + 列表 =====
        var bodyGrid = new Grid { Margin = new Thickness(0, 0, 16, 0) };
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new Grid();
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("PortForward.List.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("PortForward.Action.Add") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            addButton.Style = accent as Style;
        addButton.Click += async (_, _) => await ShowEditDialogAsync(null);
        var refreshButton = new Button { Content = LocalizationService.Tr("Common.Refresh") };
        refreshButton.Click += (_, _) => RefreshAll();
        _status = NginxUiHelpers.Hint("");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Visibility = Visibility.Collapsed;
        actionRow.Children.Add(addButton);
        actionRow.Children.Add(refreshButton);
        actionRow.Children.Add(_status);
        Grid.SetColumn(actionRow, 1);
        toolbar.Children.Add(actionRow);
        bodyGrid.Children.Add(toolbar);

        var listCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 8, 0, 0)
        };
        var cardGrid = new Grid();
        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("PortForward.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 36),
            Visibility = Visibility.Collapsed
        };
        _listPanel = new StackPanel { Spacing = 4 };
        var listContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);
        var scroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        cardGrid.Children.Add(scroller);
        listCard.Child = cardGrid;
        Grid.SetRow(listCard, 1);
        bodyGrid.Children.Add(listCard);
        Grid.SetRow(bodyGrid, 1);
        root.Children.Add(bodyGrid);

        Content = root;
    }

    private string ComputeSignature()
    {
        var service = PortForwardService.Instance;
        return string.Join("|", service.GetRules().Select(r =>
            $"{r.Id}:{r.Name}:{r.ListenAddress}:{r.ListenPort}:{r.Protocol}:{r.TargetAddress}:{r.TargetPort}:{service.IsRunning(r.Id)}"));
    }

    private void RefreshIfChanged()
    {
        if (ComputeSignature() == _lastSignature) return;
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_listPanel == null) return;
        _lastSignature = ComputeSignature();
        var service = PortForwardService.Instance;
        var rules = service.GetRules();

        _listPanel.Children.Clear();
        if (rules.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
        }
        else
        {
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var rule in rules)
                _listPanel.Children.Add(BuildRow(rule));
        }

    }

    private UIElement BuildRow(PortForwardRule rule)
    {
        var running = PortForwardService.Instance.IsRunning(rule.Id);
        var row = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 6, 8)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = rule.Protocol == PortForwardProtocol.Tcp ? "TCP" : "UDP",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(rule.Protocol == PortForwardProtocol.Tcp
                ? Windows.UI.Color.FromArgb(255, 0, 120, 212)
                : Windows.UI.Color.FromArgb(255, 136, 90, 180)),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = $"{rule.ListenAddress}:{rule.ListenPort}",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = "→",
            FontSize = 13,
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = $"{rule.TargetAddress}:{rule.TargetPort}",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        info.Children.Add(titleRow);

        var detailRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        detailRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(running ? "MySql.Status.Running" : "MySql.Status.Stopped"),
            FontSize = 12,
            Foreground = new SolidColorBrush(running
                ? Windows.UI.Color.FromArgb(255, 16, 124, 16)
                : Windows.UI.Color.FromArgb(255, 140, 140, 140))
        });
        if (!string.IsNullOrWhiteSpace(rule.Name))
        {
            detailRow.Children.Add(new TextBlock
            {
                Text = rule.Name,
                FontSize = 12,
                Opacity = 0.65
            });
        }
        info.Children.Add(detailRow);
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var toggleButton = new Button
        {
            Content = LocalizationService.Tr(running ? "MySql.Stop" : "MySql.Start"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        if (running && Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
            toggleButton.Style = stopStyle as Style;
        else if (!running && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            toggleButton.Style = accent as Style;
        toggleButton.Click += async (_, _) => await ToggleAsync(rule);
        var editButton = new Button
        {
            Content = LocalizationService.Tr("Site.Menu.Edit"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        editButton.Click += async (_, _) => await ShowEditDialogAsync(rule);
        actions.Children.Add(toggleButton);
        actions.Children.Add(editButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;

        NginxUiHelpers.StyleListRow(row);
        row.ContextFlyout = BuildMenu(rule, running);
        row.DoubleTapped += async (_, _) => await ShowEditDialogAsync(rule);
        return row;
    }

    private MenuFlyout BuildMenu(PortForwardRule rule, bool running)
    {
        var menu = new MenuFlyout();
        var toggle = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(running ? "Proxy.Menu.Stop" : "Proxy.Menu.Start")
        };
        toggle.Click += async (_, _) => await ToggleAsync(rule);
        menu.Items.Add(toggle);

        if (running)
        {
            var restart = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.Restart") };
            restart.Click += async (_, _) => await RestartAsync(rule);
            menu.Items.Add(restart);
        }

        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Edit") };
        edit.Click += async (_, _) => await ShowEditDialogAsync(rule);
        menu.Items.Add(edit);

        var duplicate = new MenuFlyoutItem { Text = LocalizationService.Tr("Proxy.Menu.Duplicate") };
        duplicate.Click += async (_, _) => await DuplicateAsync(rule);
        menu.Items.Add(duplicate);

        menu.Items.Add(new MenuFlyoutSeparator());

        var copyListen = new MenuFlyoutItem { Text = LocalizationService.Tr("PortForward.Menu.CopyListen") };
        copyListen.Click += (_, _) => CopyText($"{rule.ListenAddress}:{rule.ListenPort}");
        var copyTarget = new MenuFlyoutItem { Text = LocalizationService.Tr("PortForward.Menu.CopyTarget") };
        copyTarget.Click += (_, _) => CopyText($"{rule.TargetAddress}:{rule.TargetPort}");
        var copyRule = new MenuFlyoutItem { Text = LocalizationService.Tr("PortForward.Menu.CopyRule") };
        copyRule.Click += (_, _) => CopyText(
            $"{rule.Protocol.ToString().ToUpperInvariant()} {rule.ListenAddress}:{rule.ListenPort} -> {rule.TargetAddress}:{rule.TargetPort}");
        menu.Items.Add(copyListen);
        menu.Items.Add(copyTarget);
        menu.Items.Add(copyRule);

        menu.Items.Add(new MenuFlyoutSeparator());
        var viewLog = new MenuFlyoutItem { Text = LocalizationService.Tr("PortForward.Menu.ViewLog") };
        viewLog.Click += (_, _) =>
        {
            var display = string.IsNullOrWhiteSpace(rule.Name)
                ? $"{rule.ListenAddress}:{rule.ListenPort} → {rule.TargetAddress}:{rule.TargetPort}"
                : rule.Name;
            ShowToolWindow($"pflog:{rule.Id}", () => new PortForwardLogWindow(rule.Id, display));
        };
        menu.Items.Add(viewLog);

        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteAsync(rule);
        menu.Items.Add(delete);
        return menu;
    }

    private void SetStatus(string text, bool success)
    {
        if (_status == null) return;
        _status.Text = text;
        _status.Foreground = new SolidColorBrush(success ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        _status.Visibility = Visibility.Visible;
    }

    private async Task ToggleAsync(PortForwardRule rule)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (PortForwardService.Instance.IsRunning(rule.Id))
                await PortForwardService.Instance.StopAsync(rule.Id);
            else
                await PortForwardService.Instance.StartAsync(rule.Id);
        }
        catch (PortOccupiedException ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("FileServer.StartFailedTitle"),
                string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task RestartAsync(PortForwardRule rule)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await PortForwardService.Instance.StopAsync(rule.Id);
            await PortForwardService.Instance.StartAsync(rule.Id);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task DuplicateAsync(PortForwardRule rule)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var copy = rule.Clone();
            copy.Id = "";
            copy.Name = string.IsNullOrWhiteSpace(rule.Name)
                ? LocalizationService.Tr("Proxy.CopyNameSuffix")
                : rule.Name + LocalizationService.Tr("Proxy.CopyNameSuffix");
            if (copy.ListenPort < PortForwardDefaults.MaxPort) copy.ListenPort++;
            PortForwardService.Instance.AddRule(copy);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task DeleteAsync(PortForwardRule rule)
    {
        if (_busy) return;
        var label = string.IsNullOrWhiteSpace(rule.Name)
            ? $"{rule.ListenAddress}:{rule.ListenPort}"
            : rule.Name;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("PortForward.DeleteTitle"),
            string.Format(LocalizationService.Tr("PortForward.DeleteConfirm"), label),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;
        _busy = true;
        try
        {
            await PortForwardService.Instance.DeleteRuleAsync(rule.Id);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task ShowEditDialogAsync(PortForwardRule? existing)
    {
        if (_busy) return;
        var nameBox = new TextBox
        {
            Text = existing?.Name ?? "",
            PlaceholderText = LocalizationService.Tr("PortForward.Placeholder.Name")
        };
        var ipCombo = NginxUiHelpers.CreateIpv4Combo(existing?.ListenAddress ?? PortForwardDefaults.DefaultListenAddress);
        var listenPortBox = new TextBox
        {
            Text = (existing?.ListenPort ?? PortForwardDefaults.DefaultListenPort).ToString(),
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Port")
        };
        var protocolCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        protocolCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("PortForward.Protocol.Tcp"),
            Tag = PortForwardProtocol.Tcp
        });
        protocolCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("PortForward.Protocol.Udp"),
            Tag = PortForwardProtocol.Udp
        });
        var currentProtocol = existing?.Protocol ?? PortForwardProtocol.Tcp;
        protocolCombo.SelectedItem = protocolCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => Equals(i.Tag, currentProtocol)) ?? protocolCombo.Items.FirstOrDefault();

        var targetAddressBox = new TextBox
        {
            Text = existing?.TargetAddress ?? PortForwardDefaults.DefaultTargetAddress,
            PlaceholderText = LocalizationService.Tr("PortForward.Placeholder.TargetAddress")
        };
        var targetPortBox = new TextBox
        {
            Text = (existing?.TargetPort ?? PortForwardDefaults.DefaultTargetPort).ToString(),
            PlaceholderText = LocalizationService.Tr("Proxy.Placeholder.Port")
        };
        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var form = new StackPanel { Spacing = 10, MinWidth = 430 };
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.Name"), nameBox));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.ListenAddress"), ipCombo));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.ListenPort"), listenPortBox));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.Protocol"), protocolCombo));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.TargetAddress"), targetAddressBox));
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("PortForward.Field.TargetPort"), targetPortBox));
        form.Children.Add(errorText);

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr(existing == null ? "PortForward.Dialog.AddTitle" : "PortForward.Dialog.EditTitle"),
            Content = form,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                if (!int.TryParse(listenPortBox.Text.Trim(), out var listenPort))
                    throw new InvalidOperationException("PortForward.Validate.ListenPort");
                if (!int.TryParse(targetPortBox.Text.Trim(), out var targetPort))
                    throw new InvalidOperationException("PortForward.Validate.TargetPort");
                var rule = new PortForwardRule
                {
                    Id = existing?.Id ?? "",
                    Name = nameBox.Text,
                    ListenAddress = NginxUiHelpers.GetComboValue(ipCombo),
                    ListenPort = listenPort,
                    Protocol = (protocolCombo.SelectedItem as ComboBoxItem)?.Tag as PortForwardProtocol?
                               ?? PortForwardProtocol.Tcp,
                    TargetAddress = targetAddressBox.Text,
                    TargetPort = targetPort
                };
                if (existing == null)
                    PortForwardService.Instance.AddRule(rule);
                else
                    await PortForwardService.Instance.UpdateRuleAsync(rule);
                saved = true;
            }
            catch (PortOccupiedException ex)
            {
                args.Cancel = true;
                errorText.Text = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
                errorText.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };
        try { await dialog.ShowAsync(); } catch { return; }
        if (saved) RefreshAll();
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

    private void ShowToolWindow(string key, Func<ToolWindowBase> factory)
    {
        if (_toolWindows.TryGetValue(key, out var existing))
        {
            try { existing.ActivateAndBringToFront(); return; }
            catch { _toolWindows.Remove(key); }
        }
        try
        {
            var window = factory();
            _toolWindows[key] = window;
            window.Closed += (_, _) =>
            {
                if (_toolWindows.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                    _toolWindows.Remove(key);
            };
            window.ActivateAndBringToFront();
        }
        catch { /* 忽略 */ }
    }

    private Task ShowErrorAsync(string title, string message) =>
        ErrorDialogHelper.ShowCopyableAsync(XamlRoot, title, message);
}
