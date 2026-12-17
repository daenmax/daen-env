using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// Java 某个厂商（OpenJDK JDK / Oracle JDK / Azul Zulu）页面：
/// - 顶部：JDK 安装目录 + 选择目录 + 安装新 Java（三个厂商共用安装目录）；
/// - 下方：当前安装目录中已安装的 Java 列表（高对比度显示当前默认）；
/// - 右键已安装项：设为默认、打开目录、删除。
/// </summary>
public sealed class JavaPage : UserControl
{
    private readonly string _vendorName;

    private StackPanel _statusPanel = null!;
    private TextBlock _statusText = null!;
    private Button _retryButton = null!;
    private StackPanel _installedPanel = null!;
    private TextBlock _emptyText = null!;
    private TextBlock _installedHeader = null!;

    public JavaPage(string vendorName)
    {
        _vendorName = vendorName;

        BuildUi();

        JavaService.Instance.CatalogChanged += OnCatalogChanged;

        if (!JavaService.Instance.HasLoaded)
        {
            _ = JavaService.Instance.EnsureCatalogLoadedAsync();
        }
        else
        {
            UpdateStatus();
            RefreshInstalled();
        }
    }

    /// <summary>当前生效的 JDK 安装目录（在“设置-数据”里修改）</summary>
    public string GetInstallDir()
    {
        var dir = SettingsService.Instance.Settings.JavaInstallDir;
        if (string.IsNullOrWhiteSpace(dir)) dir = JavaService.DefaultInstallDir;
        return dir.Trim();
    }

    public XamlRoot? PageXamlRoot => XamlRoot;

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部：厂商图标/名称 + 安装按钮 + 数据加载状态 =====
        var headerStack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var vendorIcon = new Image { Width = 22, Height = 22 };
        _ = LoadVendorIconAsync(vendorIcon);
        brand.Children.Add(vendorIcon);
        brand.Children.Add(new TextBlock
        {
            Text = _vendorName,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(brand);

        var installButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("Java.InstallNew") }
                }
            },
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            installButton.Style = accentStyle as Style;
        installButton.Click += (_, _) => ShowInstallDialog();
        Grid.SetColumn(installButton, 1);
        header.Children.Add(installButton);
        headerStack.Children.Add(header);

        // 数据加载状态行
        _statusPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Visibility = Visibility.Collapsed
        };
        _statusText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _retryButton = new Button
        {
            Content = LocalizationService.Tr("Common.Retry"),
            Visibility = Visibility.Collapsed
        };
        _retryButton.Click += async (_, _) =>
        {
            UpdateStatus();
            await JavaService.Instance.EnsureCatalogLoadedAsync(force: true);
        };
        _statusPanel.Children.Add(_statusText);
        _statusPanel.Children.Add(_retryButton);
        headerStack.Children.Add(_statusPanel);
        root.Children.Add(headerStack);

        // ===== 已安装列表 =====
        var listCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var listStack = new StackPanel { Spacing = 8 };
        _installedHeader = new TextBlock
        {
            Text = LocalizationService.Tr("Java.InstalledTitle"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        listStack.Children.Add(_installedHeader);

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("Java.NoInstalled"),
            Opacity = 0.65,
            FontSize = 13,
            Visibility = Visibility.Collapsed
        };
        listStack.Children.Add(_emptyText);

        _installedPanel = new StackPanel { Spacing = 6 };
        listStack.Children.Add(_installedPanel);

        listCard.Child = listStack;

        var listScroller = new ScrollViewer
        {
            Content = listCard,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(listScroller, 1);
        root.Children.Add(listScroller);

        Content = root;

        UpdateStatus();
        RefreshInstalled();
    }

    private async Task LoadVendorIconAsync(Image target)
    {
        var resource = _vendorName switch
        {
            "OpenJDK JDK" => IconHelper.IconOpenJdkResource,
            "Oracle JDK" => IconHelper.IconOracleResource,
            "Azul Zulu" => IconHelper.IconAzulResource,
            _ => null
        };
        if (resource == null) return;
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resource);
        if (bitmap != null) target.Source = bitmap;
    }

    private void OnCatalogChanged()
    {
        App.RunOnUi(() =>
        {
            UpdateStatus();
            RefreshInstalled();
        });
    }

    private void UpdateStatus()
    {
        if (_statusPanel == null) return;
        var service = JavaService.Instance;
        if (!service.HasLoaded)
        {
            _statusPanel.Visibility = Visibility.Visible;
            _statusText.Text = LocalizationService.Tr("Java.Loading");
            _retryButton.Visibility = Visibility.Collapsed;
        }
        else if (service.Catalog == null)
        {
            _statusPanel.Visibility = Visibility.Visible;
            _statusText.Text = string.Format(LocalizationService.Tr("Java.LoadError"), service.LastError);
            _retryButton.Visibility = Visibility.Visible;
        }
        else
        {
            _statusPanel.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>刷新已安装列表（从磁盘重新扫描）</summary>
    public void RefreshInstalled()
    {
        if (_installedPanel == null) return;
        _installedPanel.Children.Clear();

        var installDir = GetInstallDir();
        var list = JavaService.Instance.ScanInstalled(_vendorName, installDir);

        _installedHeader.Text = string.Format(
            LocalizationService.Tr("Java.InstalledTitleCount"), _vendorName, list.Count);

        if (JavaService.Instance.Catalog == null || list.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
            _emptyText.Text = JavaService.Instance.Catalog == null
                ? LocalizationService.Tr("Java.WaitCatalog")
                : LocalizationService.Tr("Java.NoInstalled");
            return;
        }

        _emptyText.Visibility = Visibility.Collapsed;

        foreach (var installed in list)
        {
            _installedPanel.Children.Add(BuildInstalledRow(installed));
        }
    }

    private UIElement BuildInstalledRow(InstalledJava installed)
    {
        var rowBorder = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush
                : null,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2 };
        info.Children.Add(new TextBlock
        {
            Text = installed.Version,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        info.Children.Add(new TextBlock
        {
            Text = installed.InstallPath,
            FontSize = 12,
            Opacity = 0.7,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        grid.Children.Add(info);

        if (installed.IsDefault)
        {
            // 高对比度的“当前默认”标识
            var badge = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 3, 10, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = LocalizationService.Tr("Java.CurrentDefault"),
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                }
            };
            Grid.SetColumn(badge, 1);
            grid.Children.Add(badge);
        }

        rowBorder.Child = grid;

        // 右键菜单
        var flyout = new MenuFlyout();
        var setDefaultItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Java.Menu.SetDefault"),
            IsEnabled = !installed.IsDefault
        };
        setDefaultItem.Click += async (_, _) => await SetDefaultAsync(installed);
        var openDirItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Java.Menu.OpenDir")
        };
        openDirItem.Click += (_, _) => UiHelpers.OpenFolder(installed.InstallPath);
        var deleteItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Java.Menu.Delete"),
            IsEnabled = !installed.IsDefault
        };
        deleteItem.Click += async (_, _) => await DeleteAsync(installed);
        flyout.Items.Add(setDefaultItem);
        flyout.Items.Add(openDirItem);
        flyout.Items.Add(deleteItem);
        rowBorder.ContextFlyout = flyout;

        return rowBorder;
    }

    private async Task SetDefaultAsync(InstalledJava installed)
    {
        var root = XamlRoot;
        if (!AdminService.IsAdmin())
        {
            await AdminService.RequireAdminAsync(root, "set-default", installed.InstallPath);
            return;
        }

        try
        {
            JavaService.Instance.SetDefault(installed.InstallPath);
            RefreshInstalled();
            await AdminService.ShowMessageAsync(root,
                LocalizationService.Tr("Java.SetDefault.SuccessTitle"),
                string.Format(LocalizationService.Tr("Java.SetDefault.SuccessMessage"), installed.InstallPath));
        }
        catch (Exception ex)
        {
            await AdminService.ShowMessageAsync(root, LocalizationService.Tr("Common.Error"), ex.Message);
        }
    }

    private async Task DeleteAsync(InstalledJava installed)
    {
        var root = XamlRoot;
        var confirmed = await AdminService.ConfirmAsync(root,
            LocalizationService.Tr("Java.Delete.Title"),
            string.Format(LocalizationService.Tr("Java.Delete.Confirm"), installed.Version),
            LocalizationService.Tr("Java.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        var installDir = GetInstallDir();
        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installDir))
        {
            await AdminService.RequireAdminAsync(root, "delete-java",
                installed.InstallPath, installed.ZipPath ?? "");
            return;
        }

        try
        {
            JavaService.Instance.DeleteInstalled(installed);
            RefreshInstalled();
        }
        catch (Exception ex)
        {
            await AdminService.ShowMessageAsync(root, LocalizationService.Tr("Common.Error"),
                string.Format(LocalizationService.Tr("Java.Delete.Failed"), ex.Message));
        }
    }

    private void ShowInstallDialog()
    {
        if (XamlRoot == null) return;
        var dialog = new JavaInstallDialog(this, _vendorName, XamlRoot);
        _ = dialog.ShowAsync();
    }

    /// <summary>重新加载界面文字（语言切换时由 MainWindow 调用）</summary>
    public void RefreshLocalization()
    {
        BuildUi();
    }

    /// <summary>刷新页面状态与已安装列表</summary>
    public void RefreshAll()
    {
        UpdateStatus();
        RefreshInstalled();
    }
}
