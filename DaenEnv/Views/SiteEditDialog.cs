using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 站点添加/编辑弹窗（反向代理 / 静态网站共用）：
/// - 域名或 IP 下拉：默认 IP；选 IP 显示 IPv4 下拉（127 / 局域网 / 0.0.0.0），
///   选域名显示多域名输入框与“同步 HOST”复选框；
/// - IPv6、监听端口、匹配/监听路径、转发地址/根目录、类型、超时、状态、备注；
/// - 保存时调用 NginxService（要求 Nginx 已运行，自动校验 + 重载，失败回滚）。
/// </summary>
public sealed class SiteEditDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly string _installPath;
    private readonly NginxSiteKind _kind;
    private readonly NginxSite? _existing;

    private readonly ComboBox _bindModeCombo;
    private readonly StackPanel _ipPanel;
    private readonly ComboBox _ipCombo;
    private readonly StackPanel _domainPanel;
    private readonly TextBox _domainBox;
    private readonly CheckBox _syncHostCheck;
    private readonly CheckBox _ipv6Check;
    private readonly TextBox _portBox;
    private readonly TextBox _matchPathBox;
    private readonly TextBox _timeoutBox;
    private readonly ComboBox _stateCombo;
    private readonly TextBox _remarksBox;
    private readonly TextBlock _errorText;

    // 反向代理字段
    private readonly TextBox? _forwardBox;
    private readonly ComboBox? _proxyTypeCombo;

    // 静态网站字段
    private readonly TextBox? _rootBox;
    private readonly TextBox? _indexBox;

    public bool Saved { get; private set; }
    public NginxSite? ResultSite { get; private set; }
    public string? HostsWarning { get; private set; }

    public SiteEditDialog(
        Window owner, XamlRoot xamlRoot, string installPath, NginxSiteKind kind, NginxSite? existing)
    {
        _owner = owner;
        _installPath = installPath;
        _kind = kind;
        _existing = existing;

        XamlRoot = xamlRoot;
        Title = LocalizationService.Tr(existing == null
            ? (kind == NginxSiteKind.ReverseProxy
                ? "Site.Dialog.AddProxyTitle"
                : "Site.Dialog.AddStaticTitle")
            : (kind == NginxSiteKind.ReverseProxy
                ? "Site.Dialog.EditProxyTitle"
                : "Site.Dialog.EditStaticTitle"));
        PrimaryButtonText = LocalizationService.Tr("Common.Save");
        CloseButtonText = LocalizationService.Tr("Common.Cancel");
        DefaultButton = ContentDialogButton.Primary;

        try
        {
            Resources["ContentDialogMaxWidth"] = 680.0;
            Resources["ContentDialogMinWidth"] = 560.0;
        }
        catch { /* 忽略 */ }

        var form = new StackPanel { Spacing = 10, MinWidth = 520 };

        // ===== 域名或 IP =====
        _bindModeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _bindModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Site.Field.BindIp"),
            Tag = NginxSiteBindMode.Ip
        });
        _bindModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Site.Field.BindDomain"),
            Tag = NginxSiteBindMode.Domain
        });

        _ipCombo = NginxUiHelpers.CreateIpv4Combo(existing?.BindIp);

        _domainBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 72,
            PlaceholderText = LocalizationService.Tr("Site.Placeholder.Domains"),
            Text = existing?.Domains ?? ""
        };
        _syncHostCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Site.Field.SyncHost"),
            IsChecked = existing?.SyncHost ?? false,
            Margin = new Thickness(0, 2, 0, 0)
        };

        _ipPanel = NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.IpAddress"), _ipCombo);
        _domainPanel = new StackPanel { Spacing = 4 };
        _domainPanel.Children.Add(NginxUiHelpers.Label(LocalizationService.Tr("Site.Field.Domains")));
        _domainPanel.Children.Add(_domainBox);
        _domainPanel.Children.Add(_syncHostCheck);

        _bindModeCombo.SelectionChanged += (_, _) => UpdateBindVisibility();
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.BindMode"), _bindModeCombo));
        form.Children.Add(_ipPanel);
        form.Children.Add(_domainPanel);
        form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Site.Hint.BindMode")));

        // ===== IPv6 =====
        _ipv6Check = new CheckBox
        {
            Content = LocalizationService.Tr("Site.Field.Ipv6"),
            IsChecked = existing?.Ipv6 ?? false
        };
        form.Children.Add(_ipv6Check);

        // ===== 监听端口 / 路径 =====
        _portBox = new TextBox
        {
            Text = (existing?.Port ?? NginxDefaults.DefaultPort).ToString(),
            PlaceholderText = LocalizationService.Tr("Site.Placeholder.Port")
        };
        _matchPathBox = new TextBox
        {
            Text = existing?.MatchPath ?? NginxDefaults.DefaultMatchPath,
            PlaceholderText = LocalizationService.Tr("Site.Placeholder.MatchPath")
        };

        var row1 = new Grid { ColumnSpacing = 10 };
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var portField = NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.Port"), _portBox);
        var pathField = NginxUiHelpers.Field(
            LocalizationService.Tr(kind == NginxSiteKind.ReverseProxy
                ? "Site.Field.MatchPath"
                : "Site.Field.ListenPath"), _matchPathBox);
        row1.Children.Add(portField);
        Grid.SetColumn(pathField, 1);
        row1.Children.Add(pathField);
        form.Children.Add(row1);

        // ===== 类型专属字段 =====
        if (kind == NginxSiteKind.ReverseProxy)
        {
            _forwardBox = new TextBox
            {
                Text = existing?.ForwardUrl ?? "",
                PlaceholderText = LocalizationService.Tr("Site.Placeholder.ForwardUrl")
            };
            form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.ForwardUrl"), _forwardBox!));

            _proxyTypeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            _proxyTypeCombo.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.Tr("Site.ProxyType.Http"),
                Tag = NginxProxyType.Http
            });
            _proxyTypeCombo.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.Tr("Site.ProxyType.WebSocket"),
                Tag = NginxProxyType.WebSocket
            });
            form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.ProxyType"), _proxyTypeCombo));
            form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Site.Hint.ProxyHeaders")));
        }
        else
        {
            _rootBox = new TextBox
            {
                Text = existing?.RootDirectory ??
                       NginxService.Instance.GetDefaultHtmlDir(_installPath),
                PlaceholderText = LocalizationService.Tr("Site.Placeholder.RootDir")
            };
            var pickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
            pickButton.Click += async (_, _) =>
            {
                var picked = await UiHelpers.PickFolderAsync(_owner, _rootBox!.Text.Trim());
                if (!string.IsNullOrWhiteSpace(picked)) _rootBox.Text = picked;
            };
            var rootRow = new Grid { ColumnSpacing = 8 };
            rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rootRow.Children.Add(_rootBox);
            Grid.SetColumn(pickButton, 1);
            rootRow.Children.Add(pickButton);
            form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.RootDirectory"), rootRow));

            _indexBox = new TextBox
            {
                Text = existing?.IndexFiles ?? NginxDefaults.DefaultIndexFiles,
                PlaceholderText = LocalizationService.Tr("Site.Placeholder.IndexFiles")
            };
            form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.IndexFiles"), _indexBox));
            form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Site.Hint.StaticLocations")));
        }

        // ===== 超时 / 状态 =====
        _timeoutBox = new TextBox
        {
            Text = (existing?.TimeoutSeconds ?? NginxDefaults.DefaultTimeoutSeconds).ToString(),
            PlaceholderText = LocalizationService.Tr("Site.Placeholder.Timeout")
        };
        _stateCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _stateCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Site.State.Enabled"),
            Tag = NginxSiteState.Enabled
        });
        _stateCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Site.State.Disabled"),
            Tag = NginxSiteState.Disabled
        });

        var row2 = new Grid { ColumnSpacing = 10 };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.Timeout"), _timeoutBox));
        var stateField = NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.State"), _stateCombo);
        Grid.SetColumn(stateField, 1);
        row2.Children.Add(stateField);
        form.Children.Add(row2);

        _remarksBox = new TextBox
        {
            Text = existing?.Remarks ?? "",
            PlaceholderText = LocalizationService.Tr("Site.Placeholder.Remarks")
        };
        form.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Site.Field.Remarks"), _remarksBox));

        _errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            Visibility = Visibility.Collapsed
        };
        form.Children.Add(_errorText);

        // ===== 回填选中项 =====
        SelectComboByTag(_bindModeCombo, existing?.BindMode ?? NginxSiteBindMode.Ip);
        if (_proxyTypeCombo != null)
            SelectComboByTag(_proxyTypeCombo, existing?.ProxyType ?? NginxProxyType.Http);
        SelectComboByTag(_stateCombo, existing?.State ?? NginxSiteState.Enabled);
        UpdateBindVisibility();

        Content = new ScrollViewer
        {
            Content = form,
            MaxHeight = 560,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private static void SelectComboByTag(ComboBox combo, object tag)
    {
        foreach (var obj in combo.Items)
        {
            if (obj is ComboBoxItem item && Equals(item.Tag, tag))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private static T GetSelectedTag<T>(ComboBox combo, T fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is T value) return value;
        return fallback;
    }

    private NginxSiteBindMode SelectedBindMode =>
        GetSelectedTag(_bindModeCombo, NginxSiteBindMode.Ip);

    private void UpdateBindVisibility()
    {
        var isIp = SelectedBindMode == NginxSiteBindMode.Ip;
        _ipPanel.Visibility = isIp ? Visibility.Visible : Visibility.Collapsed;
        _domainPanel.Visibility = isIp ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowError(string message)
    {
        _errorText.Text = message;
        _errorText.Visibility = Visibility.Visible;
    }

    private NginxSite BuildSite()
    {
        if (!int.TryParse(_portBox.Text.Trim(), out var port))
            throw new InvalidOperationException("Nginx.Validate.Port");
        if (!int.TryParse(_timeoutBox.Text.Trim(), out var timeout))
            throw new InvalidOperationException("Nginx.Validate.Timeout");

        var bindMode = SelectedBindMode;
        var site = new NginxSite
        {
            Id = _existing?.Id ?? "",
            Kind = _kind,
            BindMode = bindMode,
            BindIp = bindMode == NginxSiteBindMode.Ip
                ? NginxUiHelpers.GetComboValue(_ipCombo)
                : NginxDefaults.DefaultBindIp,
            Domains = bindMode == NginxSiteBindMode.Domain ? _domainBox.Text : "",
            SyncHost = bindMode == NginxSiteBindMode.Domain && _syncHostCheck.IsChecked == true,
            Ipv6 = _ipv6Check.IsChecked == true,
            Port = port,
            MatchPath = _matchPathBox.Text,
            TimeoutSeconds = timeout,
            State = GetSelectedTag(_stateCombo, NginxSiteState.Enabled),
            Remarks = _remarksBox.Text,
            Locations = _existing?.Locations.Select(l => l.Clone()).ToList() ?? new List<NginxLocation>()
        };

        if (_kind == NginxSiteKind.ReverseProxy)
        {
            site.ForwardUrl = _forwardBox!.Text;
            site.ProxyType = _proxyTypeCombo != null
                ? GetSelectedTag(_proxyTypeCombo, NginxProxyType.Http)
                : NginxProxyType.Http;
        }
        else
        {
            site.RootDirectory = _rootBox!.Text;
            site.IndexFiles = _indexBox!.Text;
        }
        return site;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            _errorText.Visibility = Visibility.Collapsed;
            var site = BuildSite();
            if (string.IsNullOrEmpty(_existing?.Id))
            {
                var (saved, warning) = await NginxService.Instance.AddSiteAsync(_installPath, site);
                ResultSite = saved;
                HostsWarning = warning;
            }
            else
            {
                HostsWarning = await NginxService.Instance.UpdateSiteAsync(_installPath, site);
                ResultSite = site;
            }
            Saved = true;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ShowError(NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            deferral.Complete();
        }
    }
}
