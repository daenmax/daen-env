using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Dispatching;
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
    private readonly Window _owner;

    private TextBox _dirBox = null!;
    private StackPanel _statusPanel = null!;
    private TextBlock _statusText = null!;
    private Button _retryButton = null!;
    private StackPanel _installedPanel = null!;
    private TextBlock _emptyText = null!;
    private TextBlock _installedHeader = null!;

    private DispatcherQueueTimer? _dirDebounceTimer;

    public JavaPage(string vendorName, Window owner)
    {
        _vendorName = vendorName;
        _owner = owner;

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

    /// <summary>当前生效的 JDK 安装目录</summary>
    public string GetInstallDir()
    {
        // 用户正在输入时以输入框为准（输入框在构造初期为 null 时使用设置值）
        if (_dirBox != null && !string.IsNullOrWhiteSpace(_dirBox.Text))
            return _dirBox.Text.Trim();
        var settings = SettingsService.Instance.Settings;
        var dir = settings.JavaInstallDir;
        if (string.IsNullOrWhiteSpace(dir)) dir = JavaService.DefaultInstallDir;
        return dir.Trim();
    }

    public XamlRoot? PageXamlRoot => XamlRoot;

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部操作卡片 =====
        var topCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"]
        };
        var topStack = new StackPanel { Spacing = 10 };

        var dirRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        dirRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Java.InstallDir"),
            VerticalAlignment = VerticalAlignment.Center
        });
        _dirBox = new TextBox
        {
            MinWidth = 380,
            Text = GetInstallDir()
        };
        _dirBox.TextChanged += OnDirTextChanged;
        dirRow.Children.Add(_dirBox);

        var pickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        pickButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(_owner, GetInstallDir());
            if (!string.IsNullOrWhiteSpace(picked))
            {
                _dirBox.Text = picked;
            }
        };
        dirRow.Children.Add(pickButton);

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
            }
        };
        installButton.Click += (_, _) => ShowInstallDialog();
        dirRow.Children.Add(installButton);
        topStack.Children.Add(dirRow);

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
        topStack.Children.Add(_statusPanel);

        topCard.Child = topStack;
        root.Children.Add(topCard);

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

        _dirDebounceTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _dirDebounceTimer.Interval = TimeSpan.FromMilliseconds(350);
        _dirDebounceTimer.IsRepeating = false;
        _dirDebounceTimer.Tick += (_, _) =>
        {
            var settings = SettingsService.Instance.Settings;
            var newDir = _dirBox.Text.Trim();
            if (settings.JavaInstallDir != newDir)
            {
                settings.JavaInstallDir = newDir;
                SettingsService.Instance.Save();
            }
            RefreshInstalled();
        };

        UpdateStatus();
        RefreshInstalled();
    }

    private void OnDirTextChanged(object sender, TextChangedEventArgs e)
    {
        // 设置立即保存（弹窗里读取的目录始终是最新值），列表刷新稍作防抖
        var settings = SettingsService.Instance.Settings;
        var newDir = _dirBox.Text.Trim();
        if (settings.JavaInstallDir != newDir)
        {
            settings.JavaInstallDir = newDir;
            SettingsService.Instance.Save();
        }
        if (_dirDebounceTimer == null) return;
        _dirDebounceTimer.Stop();
        _dirDebounceTimer.Start();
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
