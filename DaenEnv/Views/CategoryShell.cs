using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能页面外壳：
/// - 左侧为当前功能页面内容；
/// - 右侧为与设置窗口 NavigationView 同风格的纵向菜单（图标 + 文字 + 左侧选中指示条）；
/// - 仅常用功能使用该右侧菜单，其他一级分类仍在侧边栏保留可展开二级菜单。
/// </summary>
public sealed class CategoryShell : UserControl
{
    private const double MenuWidth = 168;

    private readonly List<(string TitleKey, string PageTag, string? IconResource)> _items;
    private readonly Action<string> _onSelect;
    private readonly Grid _contentHost;
    private readonly NavigationView _navigation;
    private readonly Dictionary<string, NavigationViewItem> _navItems = new();
    private string _selectedTag;

    public CategoryShell(
        string titleKey,
        IEnumerable<(string TitleKey, string PageTag, string? IconResource)> items,
        string selectedTag,
        Action<string> onSelect)
    {
        _items = items.ToList();
        _onSelect = onSelect;
        _selectedTag = selectedTag;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // ===== 左侧内容区 =====
        _contentHost = new Grid { Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(_contentHost, 0);
        root.Children.Add(_contentHost);

        // ===== 右侧菜单：复用设置窗口的 NavigationView 风格（图标 + 左侧选中指示条 + 悬停/选中背景） =====
        _navigation = new NavigationView
        {
            PaneDisplayMode = NavigationViewPaneDisplayMode.Left,
            IsPaneOpen = true,
            IsPaneToggleButtonVisible = false,
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = false,
            AlwaysShowHeader = false,
            IsTitleBarAutoPaddingEnabled = false,
            SelectionFollowsFocus = NavigationViewSelectionFollowsFocus.Disabled,
            OpenPaneLength = MenuWidth,
            CompactPaneLength = 48,
            Width = MenuWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
        };
        _navigation.ItemInvoked += OnItemInvoked;
        Grid.SetColumn(_navigation, 1);
        root.Children.Add(_navigation);

        Content = root;
        BuildMenu();
        SetSelected(_selectedTag);
    }

    private static string GetNavGlyph(string pageTag) => pageTag switch
    {
        "hosts" => "\uE774",          // 地球
        "gitidentity" => "\uE77B",    // 联系人
        "proxy" => "\uE701",          // 网络
        "portforward" => "\uE895",    // 转发
        "portscan" => "\uE721",       // 搜索
        "portcheck" => "\uE73E",      // 检测
        "nodemodules" => "\uE74D",    // 删除
        "urlprotocol" => "\uE71B",    // 链接
        "jetbrains" => "\uE943",      // 代码
        _ => "\uE8B7"
    };

    private void BuildMenu()
    {
        _navigation.MenuItems.Clear();
        _navItems.Clear();

        foreach (var (titleKey, pageTag, iconResource) in _items)
        {
            var item = new NavigationViewItem
            {
                Tag = pageTag,
                Content = LocalizationService.Tr(titleKey),
                Icon = new FontIcon
                {
                    Glyph = GetNavGlyph(pageTag),
                    FontFamily = new FontFamily(ThemeService.IconFontFamilyName)
                }
            };
            if (!string.IsNullOrEmpty(iconResource))
            {
                _ = ApplyImageIconAsync(item, iconResource);
            }
            AutomationProperties.SetName(item, LocalizationService.Tr(titleKey));
            _navItems[pageTag] = item;
            _navigation.MenuItems.Add(item);
        }
    }

    private static async Task ApplyImageIconAsync(NavigationViewItem item, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null)
        {
            item.Icon = new ImageIcon
            {
                Source = bitmap,
                Width = 16,
                Height = 16
            };
        }
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            _selectedTag = tag;
            _onSelect(tag);
        }
    }

    /// <summary>设置左侧内容</summary>
    public void SetContent(UIElement element)
    {
        _contentHost.Children.Clear();
        _contentHost.Children.Add(element);
    }

    /// <summary>更新当前选中的菜单项（由 NavigationView 原生绘制选中指示条与背景）</summary>
    public void SetSelected(string pageTag)
    {
        _selectedTag = pageTag;
        if (_navItems.TryGetValue(pageTag, out var item))
            _navigation.SelectedItem = item;
    }

    /// <summary>语言切换后刷新菜单文字</summary>
    public void RefreshLocalization(string titleKey)
    {
        foreach (var (titleKey2, pageTag, _) in _items)
        {
            var text = LocalizationService.Tr(titleKey2);
            if (_navItems.TryGetValue(pageTag, out var item))
            {
                item.Content = text;
                AutomationProperties.SetName(item, text);
            }
        }
        SetSelected(_selectedTag);
    }
}
