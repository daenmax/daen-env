using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// Location 添加 / 编辑弹窗：
/// - 右上角“自定义 location”：勾选后直接输入完整 location 配置（不走表单化）；
/// - 表单化：匹配路径、类型（静态文件 / 反向代理 / 重定向）；
///   静态文件：目录指向（无 / root / alias，选了显示目录输入框）+ try_files；
///   反向代理：转发地址；重定向：目标地址 + 状态码；
/// - 顶部两个预设：SPA 前端路由、代理后端。
/// </summary>
public sealed class LocationEditDialog : ContentDialog
{
    private readonly Window _owner;
    private readonly NginxLocation? _existing;

    private readonly CheckBox _customCheck;
    private readonly StackPanel _presetPanel;
    private readonly StackPanel _formPanel;
    private readonly StackPanel _customPanel;
    private readonly TextBox _matchPathBox;
    private readonly ComboBox _typeCombo;

    private readonly StackPanel _staticPanel;
    private readonly ComboBox _rootModeCombo;
    private readonly StackPanel _rootDirPanel;
    private readonly TextBox _rootDirBox;
    private readonly TextBox _tryFilesBox;

    private readonly StackPanel _proxyPanel;
    private readonly TextBox _forwardBox;

    private readonly StackPanel _redirectPanel;
    private readonly TextBox _redirectUrlBox;
    private readonly ComboBox _redirectCodeCombo;

    private readonly TextBox _remarksBox;
    private readonly TextBox _customBox;
    private readonly TextBlock _errorText;

    public NginxLocation? Result { get; private set; }

    public LocationEditDialog(Window owner, XamlRoot xamlRoot, NginxLocation? existing)
    {
        _owner = owner;
        _existing = existing;
        XamlRoot = xamlRoot;
        Title = LocalizationService.Tr(existing == null
            ? "Location.Dialog.AddTitle"
            : "Location.Dialog.EditTitle");
        PrimaryButtonText = LocalizationService.Tr(existing == null ? "Common.Add" : "Common.Save");
        CloseButtonText = LocalizationService.Tr("Common.Cancel");
        DefaultButton = ContentDialogButton.Primary;

        try
        {
            Resources["ContentDialogMaxWidth"] = 640.0;
            Resources["ContentDialogMinWidth"] = 540.0;
        }
        catch { /* 忽略 */ }

        var root = new StackPanel { Spacing = 10, MinWidth = 500 };

        // ===== 顶部：左侧预设，右上角“自定义 location” =====
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _presetPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var spaButton = new Button
        {
            Content = LocalizationService.Tr("Location.Preset.Spa"),
            FontSize = 12,
            Padding = new Thickness(10, 6, 10, 6)
        };
        spaButton.Click += (_, _) => ApplySpaPreset();
        var proxyButton = new Button
        {
            Content = LocalizationService.Tr("Location.Preset.ProxyBackend"),
            FontSize = 12,
            Padding = new Thickness(10, 6, 10, 6)
        };
        proxyButton.Click += (_, _) => ApplyProxyPreset();
        _presetPanel.Children.Add(spaButton);
        _presetPanel.Children.Add(proxyButton);
        topGrid.Children.Add(_presetPanel);

        _customCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Location.Field.Custom"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _customCheck.Checked += (_, _) => UpdateModeVisibility();
        _customCheck.Unchecked += (_, _) => UpdateModeVisibility();
        Grid.SetColumn(_customCheck, 1);
        topGrid.Children.Add(_customCheck);
        root.Children.Add(topGrid);

        // ===== 表单化区域 =====
        _formPanel = new StackPanel { Spacing = 10 };

        _matchPathBox = new TextBox
        {
            Text = existing?.MatchPath ?? NginxDefaults.DefaultMatchPath,
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.MatchPath")
        };
        _formPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Location.Field.MatchPath"), _matchPathBox));

        _typeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _typeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.Type.StaticFiles"),
            Tag = NginxLocationType.StaticFiles
        });
        _typeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.Type.ReverseProxy"),
            Tag = NginxLocationType.ReverseProxy
        });
        _typeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.Type.Redirect"),
            Tag = NginxLocationType.Redirect
        });
        _typeCombo.SelectionChanged += (_, _) => UpdateTypeVisibility();
        _formPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Location.Field.Type"), _typeCombo));

        // ---------- 静态文件 ----------
        _staticPanel = new StackPanel { Spacing = 10 };
        _rootModeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _rootModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.RootMode.None"),
            Tag = NginxRootMode.None
        });
        _rootModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.RootMode.Root"),
            Tag = NginxRootMode.Root
        });
        _rootModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Location.RootMode.Alias"),
            Tag = NginxRootMode.Alias
        });
        _rootModeCombo.SelectionChanged += (_, _) => UpdateRootDirVisibility();
        _staticPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.RootMode"), _rootModeCombo));

        _rootDirBox = new TextBox
        {
            Text = existing?.RootPath ?? "",
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.RootDir")
        };
        var pickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        pickButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(_owner, _rootDirBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) _rootDirBox.Text = picked;
        };
        var rootDirRow = new Grid { ColumnSpacing = 8 };
        rootDirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootDirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rootDirRow.Children.Add(_rootDirBox);
        Grid.SetColumn(pickButton, 1);
        rootDirRow.Children.Add(pickButton);
        _rootDirPanel = NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.RootDir"), rootDirRow);
        _staticPanel.Children.Add(_rootDirPanel);

        _tryFilesBox = new TextBox
        {
            Text = existing?.TryFiles ?? "",
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.TryFiles")
        };
        _staticPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.TryFiles"), _tryFilesBox));
        _formPanel.Children.Add(_staticPanel);

        // ---------- 反向代理 ----------
        _proxyPanel = new StackPanel { Spacing = 10 };
        _forwardBox = new TextBox
        {
            Text = existing?.ForwardUrl ?? NginxDefaults.DefaultForwardUrl,
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.ForwardUrl")
        };
        _proxyPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.ForwardUrl"), _forwardBox));
        _proxyPanel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Site.Hint.ProxyHeaders")));
        _formPanel.Children.Add(_proxyPanel);

        // ---------- 重定向 ----------
        _redirectPanel = new StackPanel { Spacing = 10 };
        _redirectUrlBox = new TextBox
        {
            Text = existing?.RedirectUrl ?? "",
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.RedirectUrl")
        };
        _redirectPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.RedirectUrl"), _redirectUrlBox));
        _redirectCodeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        _redirectCodeCombo.Items.Add(new ComboBoxItem { Content = "301", Tag = 301 });
        _redirectCodeCombo.Items.Add(new ComboBoxItem { Content = "302", Tag = 302 });
        _redirectPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.RedirectCode"), _redirectCodeCombo));
        _formPanel.Children.Add(_redirectPanel);

        _remarksBox = new TextBox
        {
            Text = existing?.Remarks ?? "",
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.Remarks")
        };
        _formPanel.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("Location.Field.Remarks"), _remarksBox));

        root.Children.Add(_formPanel);

        // ===== 自定义 location 区域 =====
        _customBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Height = 300,
            IsSpellCheckEnabled = false,
            PlaceholderText = LocalizationService.Tr("Location.Placeholder.Custom"),
            Text = existing?.CustomConfig ?? ""
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_customBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_customBox, ScrollBarVisibility.Auto);

        _customPanel = new StackPanel { Spacing = 6 };
        _customPanel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Location.Hint.Custom")));
        _customPanel.Children.Add(_customBox);
        root.Children.Add(_customPanel);

        _errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            Visibility = Visibility.Collapsed
        };
        root.Children.Add(_errorText);

        // ===== 回填初始值 =====
        var initialType = existing?.Type ?? NginxLocationType.StaticFiles;
        SelectComboByTag(_typeCombo, initialType);
        SelectComboByTag(_rootModeCombo, existing?.RootMode ?? NginxRootMode.None);
        SelectComboByTag(_redirectCodeCombo,
            existing?.RedirectCode is 301 or 302 ? existing.RedirectCode : NginxDefaults.DefaultRedirectCode);

        _customCheck.IsChecked = existing?.IsCustom == true;
        UpdateModeVisibility();

        Content = new ScrollViewer
        {
            Content = root,
            MaxHeight = 580,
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

    private void UpdateModeVisibility()
    {
        var custom = _customCheck.IsChecked == true;
        _formPanel.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        _presetPanel.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        _customPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (!custom) UpdateTypeVisibility();
    }

    private void UpdateTypeVisibility()
    {
        var type = GetSelectedTag(_typeCombo, NginxLocationType.StaticFiles);
        _staticPanel.Visibility = type == NginxLocationType.StaticFiles ? Visibility.Visible : Visibility.Collapsed;
        _proxyPanel.Visibility = type == NginxLocationType.ReverseProxy ? Visibility.Visible : Visibility.Collapsed;
        _redirectPanel.Visibility = type == NginxLocationType.Redirect ? Visibility.Visible : Visibility.Collapsed;
        if (type == NginxLocationType.StaticFiles) UpdateRootDirVisibility();
    }

    private void UpdateRootDirVisibility()
    {
        var mode = GetSelectedTag(_rootModeCombo, NginxRootMode.None);
        _rootDirPanel.Visibility = mode == NginxRootMode.None ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>预设：SPA 前端路由</summary>
    private void ApplySpaPreset()
    {
        _customCheck.IsChecked = false;
        _matchPathBox.Text = NginxDefaults.PresetSpaMatchPath;
        SelectComboByTag(_typeCombo, NginxLocationType.StaticFiles);
        SelectComboByTag(_rootModeCombo, NginxRootMode.None);
        _rootDirBox.Text = "";
        _tryFilesBox.Text = NginxDefaults.PresetSpaTryFiles;
        _errorText.Visibility = Visibility.Collapsed;
        UpdateModeVisibility();
    }

    /// <summary>预设：代理后端</summary>
    private void ApplyProxyPreset()
    {
        _customCheck.IsChecked = false;
        SelectComboByTag(_typeCombo, NginxLocationType.ReverseProxy);
        _matchPathBox.Text = NginxDefaults.PresetProxyMatchPath;
        _forwardBox.Text = NginxDefaults.PresetProxyForwardUrl;
        _errorText.Visibility = Visibility.Collapsed;
        UpdateModeVisibility();
    }

    private NginxLocation BuildLocation()
    {
        var loc = new NginxLocation
        {
            Id = _existing?.Id ?? "",
            Remarks = _remarksBox.Text.Trim()
        };

        if (_customCheck.IsChecked == true)
        {
            var text = _customBox.Text.Trim();
            if (!NginxConfigBuilder.IsValidCustomLocation(text))
                throw new InvalidOperationException("Nginx.Validate.CustomLocation");
            loc.IsCustom = true;
            loc.CustomConfig = text;
            return loc;
        }

        loc.IsCustom = false;
        loc.CustomConfig = "";

        if (!NginxConfigBuilder.TryNormalizePath(_matchPathBox.Text, out var matchPath))
            throw new InvalidOperationException("Nginx.Validate.LocationPath");
        loc.MatchPath = matchPath;

        loc.Type = GetSelectedTag(_typeCombo, NginxLocationType.StaticFiles);
        switch (loc.Type)
        {
            case NginxLocationType.StaticFiles:
                loc.RootMode = GetSelectedTag(_rootModeCombo, NginxRootMode.None);
                if (loc.RootMode != NginxRootMode.None)
                {
                    if (!NginxConfigBuilder.TryNormalizeDirectory(_rootDirBox.Text, out var rootDir))
                        throw new InvalidOperationException("Nginx.Validate.LocationRootDir");
                    loc.RootPath = rootDir;
                }
                if (!NginxConfigBuilder.TryNormalizeTryFiles(_tryFilesBox.Text, out var tryFiles))
                    throw new InvalidOperationException("Nginx.Validate.TryFiles");
                loc.TryFiles = tryFiles;
                break;
            case NginxLocationType.ReverseProxy:
                if (!NginxConfigBuilder.TryNormalizeForwardUrl(_forwardBox.Text, out var forward))
                    throw new InvalidOperationException("Nginx.Validate.LocationForwardUrl");
                loc.ForwardUrl = forward;
                break;
            case NginxLocationType.Redirect:
                if (!NginxConfigBuilder.TryNormalizeRedirectUrl(_redirectUrlBox.Text, out var redirect))
                    throw new InvalidOperationException("Nginx.Validate.LocationRedirectUrl");
                loc.RedirectUrl = redirect;
                loc.RedirectCode = GetSelectedTag(_redirectCodeCombo, NginxDefaults.DefaultRedirectCode);
                break;
        }
        return loc;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            _errorText.Visibility = Visibility.Collapsed;
            Result = BuildLocation();
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            _errorText.Text = NginxUiHelpers.DescribeError(ex);
            _errorText.Visibility = Visibility.Visible;
        }
    }
}
