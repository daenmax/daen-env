using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace DaenEnv.Views;

/// <summary>
/// Java 某个厂商（OpenJDK JDK / Oracle JDK / Azul Zulu）页面（数据库风格双栏布局）：
/// - 左侧：已安装版本列表（底部固定“安装新 Java”按钮）；
/// - 右侧：选中版本的详情（Java 版本、默认状态、发行商、平台、安装时间、net.properties、可执行文件、安装目录）；
/// - 操作：设为默认、卸载（头部）、修改配置文件（net.properties）、打开安装目录。
/// </summary>
public sealed class JavaPage : UserControl
{
    private readonly string _vendorName;
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
    private StackPanel _listPanel = null!;
    private TextBlock _emptyText = null!;
    private StackPanel _detailPanel = null!;

    private string? _selectedPath;
    private string _lastSignature = "";
    private bool _pageLoaded;

    public JavaPage(string vendorName)
    {
        _vendorName = vendorName;
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded) return;
            var signature = ComputeSignature(JavaService.Instance.ScanInstalled(_vendorName, GetInstallDir()));
            if (signature != _lastSignature) RefreshInstalled();
        };

        Loaded += (_, _) =>
        {
            _pageLoaded = true;
            _pollTimer.Start();
            RefreshInstalled();
        };
        Unloaded += (_, _) =>
        {
            _pageLoaded = false;
            _pollTimer.Stop();
        };

        JavaService.Instance.CatalogChanged += OnCatalogChanged;
        BuildUi();

        if (!JavaService.Instance.HasLoaded)
            _ = JavaService.Instance.EnsureCatalogLoadedAsync();
        else
            RefreshInstalled();
    }

    /// <summary>当前生效的 JDK 安装目录（在“设置-数据”里修改）</summary>
    public string GetInstallDir()
    {
        var dir = SettingsService.Instance.Settings.JavaInstallDir;
        if (string.IsNullOrWhiteSpace(dir)) dir = JavaService.DefaultInstallDir;
        return dir.Trim();
    }

    public XamlRoot? PageXamlRoot => XamlRoot;

    private string? VendorIconResource => _vendorName switch
    {
        "OpenJDK JDK" => IconHelper.IconOpenJdkResource,
        "Oracle JDK" => IconHelper.IconOracleResource,
        "Azul Zulu" => IconHelper.IconAzulResource,
        _ => null
    };

    private string VendorWebsite => _vendorName switch
    {
        "Oracle JDK" => "https://www.oracle.com/java/",
        "Azul Zulu" => "https://www.azul.com/downloads/",
        _ => "https://openjdk.org/"
    };

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部：厂商图标 + 名称 + 官网链接 =====
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadVendorIconAsync(iconImage);
        header.Children.Add(iconImage);
        header.Children.Add(new TextBlock
        {
            Text = _vendorName,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var linkButton = new Button
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = UiHelpers.Icon(UiHelpers.GlyphOpen, 14)
        };
        ToolTipService.SetToolTip(linkButton, LocalizationService.Tr("Java.OpenWebsite"));
        linkButton.Click += (_, _) => OpenWebsite();
        header.Children.Add(linkButton);
        _root.Children.Add(header);

        // ===== 主体：左 1/3 + 右 2/3 =====
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        Grid.SetRow(body, 1);

        var listCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 12, 0)
        };
        var listGrid = new Grid();
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listGrid.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Java.InstalledTitle"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        _emptyText = new TextBlock
        {
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        _listPanel = new StackPanel { Spacing = 4 };
        var listContent = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);
        var listScroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 8, 0, 8)
        };
        Grid.SetRow(listScroller, 1);
        listGrid.Children.Add(listScroller);

        var installButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("Java.InstallNew") }
                }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            installButton.Style = accentStyle as Style;
        installButton.Click += (_, _) => ShowInstallDialog();
        Grid.SetRow(installButton, 2);
        listGrid.Children.Add(installButton);
        listCard.Child = listGrid;
        body.Children.Add(listCard);

        var rightScroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _detailPanel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 16, 0) };
        rightScroller.Content = _detailPanel;
        Grid.SetColumn(rightScroller, 1);
        body.Children.Add(rightScroller);

        _root.Children.Add(body);
        Content = _root;
    }

    private async Task LoadVendorIconAsync(Image target)
    {
        var resource = VendorIconResource;
        if (resource == null) return;
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resource);
        if (bitmap != null) target.Source = bitmap;
    }

    private void OpenWebsite()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = VendorWebsite,
                UseShellExecute = true
            });
        }
        catch { /* 忽略 */ }
    }

    private void OnCatalogChanged()
    {
        App.RunOnUi(() => { if (_listPanel != null) RefreshInstalled(); });
    }

    private static string ComputeSignature(List<InstalledJava> list)
    {
        return string.Join("|", list.Select(i =>
            $"{i.Version}:{i.InstallPath}:{i.IsDefault}:{i.JavaVersion}:{i.NetPropertiesPath}:{i.InstalledAt}"));
    }

    /// <summary>刷新已安装列表与右侧详情</summary>
    public void RefreshInstalled()
    {
        if (_listPanel == null) return;

        var list = JavaService.Instance.ScanInstalled(_vendorName, GetInstallDir());
        _lastSignature = ComputeSignature(list);

        if (_selectedPath != null && !list.Any(i => PathsEqual(i.InstallPath, _selectedPath)))
            _selectedPath = null;
        _selectedPath ??= (list.FirstOrDefault(i => i.IsDefault) ?? list.FirstOrDefault())?.InstallPath;

        _listPanel.Children.Clear();
        if (list.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
            if (!JavaService.Instance.HasLoaded)
                _emptyText.Text = LocalizationService.Tr("Java.WaitCatalog");
            else if (JavaService.Instance.Catalog == null)
                _emptyText.Text = string.Format(LocalizationService.Tr("Java.LoadError"), JavaService.Instance.LastError);
            else
                _emptyText.Text = LocalizationService.Tr("Java.NoInstalled");
        }
        else
        {
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var inst in list)
                _listPanel.Children.Add(BuildListRow(inst));
        }

        var selected = list.FirstOrDefault(i => PathsEqual(i.InstallPath, _selectedPath));
        RefreshDetail(selected);
    }

    private UIElement BuildListRow(InstalledJava inst)
    {
        var selected = PathsEqual(inst.InstallPath, _selectedPath);
        var transparent = new SolidColorBrush(Colors.Transparent);
        var border = new Border
        {
            Background = selected ? GetBrush("SubtleFillColorSecondaryBrush") ?? transparent : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8)
        };

        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(new TextBlock
        {
            Text = inst.Version,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        statusRow.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(inst.IsDefault ? ColorDefault : ColorInstalled)
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(inst.IsDefault ? "Java.CurrentDefault" : "Java.Status.Installed"),
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(statusRow);
        border.Child = stack;
        border.Tapped += (_, _) =>
        {
            _selectedPath = inst.InstallPath;
            RefreshInstalled();
        };
        return border;
    }

    private void RefreshDetail(InstalledJava? inst)
    {
        _detailPanel.Children.Clear();
        if (inst == null)
        {
            _detailPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Java.SelectHint"),
                FontSize = 13,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 24, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        // ===== 头部：版本 + 默认徽章 + 卸载/设为默认 =====
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = inst.Version,
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        titleRow.Children.Add(BuildStatusBadge(inst.IsDefault));
        headerGrid.Children.Add(titleRow);

        var setDefaultButton = new Button
        {
            Content = LocalizationService.Tr("Java.Menu.SetDefault"),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !inst.IsDefault
        };
        if (!inst.IsDefault &&
            Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
        {
            setDefaultButton.Style = accent as Style;
        }
        setDefaultButton.Click += async (_, _) => await SetDefaultAsync(inst);
        Grid.SetColumn(setDefaultButton, 2);
        headerGrid.Children.Add(setDefaultButton);

        var uninstallButton = new Button
        {
            Content = LocalizationService.Tr("Java.Action.Uninstall"),
            Style = (Style)Application.Current.Resources["DangerActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = !inst.IsDefault
        };
        if (inst.IsDefault)
            ToolTipService.SetToolTip(uninstallButton, LocalizationService.Tr("Java.Uninstall.DefaultTip"));
        uninstallButton.Click += async (_, _) => await DeleteAsync(inst);
        Grid.SetColumn(uninstallButton, 1);
        headerGrid.Children.Add(uninstallButton);
        _detailPanel.Children.Add(headerGrid);

        _detailPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Java.VersionDetails"),
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(0, -4, 0, 0)
        });

        // ===== 详情卡片 =====
        var detailCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var fieldsGrid = new Grid();
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fieldsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 5; i++)
            fieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var executable = System.IO.Path.Combine(inst.InstallPath, "bin", "java.exe");
        AddField(fieldsGrid, 0, 0, LocalizationService.Tr("Java.Detail.JavaVersion"),
            string.IsNullOrWhiteSpace(inst.JavaVersion) ? inst.Version : inst.JavaVersion);
        AddField(fieldsGrid, 0, 1, LocalizationService.Tr("Java.Detail.IsDefault"),
            LocalizationService.Tr(inst.IsDefault ? "Java.CurrentDefault" : "Common.No"));
        AddField(fieldsGrid, 1, 0, LocalizationService.Tr("Java.Detail.Implementor"), inst.Implementor);
        AddField(fieldsGrid, 1, 1, LocalizationService.Tr("Java.Detail.Platform"), inst.Platform);
        AddField(fieldsGrid, 2, 0, LocalizationService.Tr("Java.Detail.InstallTime"), inst.InstalledAt);
        AddField(fieldsGrid, 2, 1, LocalizationService.Tr("Java.Detail.ConfigFile"),
            string.IsNullOrWhiteSpace(inst.NetPropertiesPath)
                ? LocalizationService.Tr("Java.Detail.ConfigMissing")
                : inst.NetPropertiesPath,
            selectable: true);
        AddField(fieldsGrid, 3, 0, LocalizationService.Tr("Java.Detail.Executable"), executable,
            selectable: true, columnSpan: 2);
        AddField(fieldsGrid, 4, 0, LocalizationService.Tr("Java.Detail.InstallDir"), inst.InstallPath,
            selectable: true, columnSpan: 2);
        detailCard.Child = fieldsGrid;
        _detailPanel.Children.Add(detailCard);

        // ===== 管理操作 =====
        var actionsCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var actionsStack = new StackPanel { Spacing = 10 };
        actionsStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("MySql.Actions"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        var buttonGrid = new Grid();
        buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var configButton = new Button
        {
            Content = LocalizationService.Tr("Java.Action.ConfigFile"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12,
            Padding = new Thickness(6, 6, 6, 6),
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = !string.IsNullOrWhiteSpace(inst.NetPropertiesPath)
        };
        configButton.Click += (_, _) =>
            ShowToolWindow($"javacfg:{inst.InstallPath}",
                () => new JavaConfigFileWindow(inst, _vendorName, VendorIconResource, RefreshInstalled));
        buttonGrid.Children.Add(configButton);

        var openDirButton = new Button
        {
            Content = LocalizationService.Tr("MySql.Action.OpenDir"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 12,
            Padding = new Thickness(6, 6, 6, 6)
        };
        openDirButton.Click += (_, _) => UiHelpers.OpenFolder(inst.InstallPath);
        Grid.SetColumn(openDirButton, 1);
        buttonGrid.Children.Add(openDirButton);
        actionsStack.Children.Add(buttonGrid);
        actionsCard.Child = actionsStack;
        _detailPanel.Children.Add(actionsCard);
    }

    private UIElement BuildStatusBadge(bool isDefault)
    {
        var stack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(isDefault ? ColorDefault : ColorInstalled)
        });
        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(isDefault ? "Java.CurrentDefault" : "Java.Status.Installed"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Child = stack
        };
    }

    private static void AddField(
        Grid grid, int row, int col, string label, string value,
        bool selectable = false, int columnSpan = 1)
    {
        var stack = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 12) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 });
        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = selectable
        });
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, col);
        if (columnSpan > 1) Grid.SetColumnSpan(stack, columnSpan);
        grid.Children.Add(stack);
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try
        {
            return System.IO.Path.GetFullPath(a)
                .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                .Equals(System.IO.Path.GetFullPath(b)
                    .TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task SetDefaultAsync(InstalledJava inst)
    {
        var root = XamlRoot;
        if (!AdminService.IsAdmin())
        {
            await AdminService.RequireAdminAsync(root, "set-default", inst.InstallPath);
            return;
        }
        try
        {
            JavaService.Instance.SetDefault(inst.InstallPath);
            RefreshInstalled();
            await AdminService.ShowMessageAsync(root,
                LocalizationService.Tr("Java.SetDefault.SuccessTitle"),
                string.Format(LocalizationService.Tr("Java.SetDefault.SuccessMessage"), inst.InstallPath));
        }
        catch (Exception ex)
        {
            await AdminService.ShowMessageAsync(root, LocalizationService.Tr("Common.Error"), ex.Message);
        }
    }

    private async Task DeleteAsync(InstalledJava inst)
    {
        if (inst.IsDefault) return;
        var root = XamlRoot;
        var confirmed = await AdminService.ConfirmAsync(root,
            LocalizationService.Tr("Java.Delete.Title"),
            string.Format(LocalizationService.Tr("Java.Delete.Confirm"), inst.Version),
            LocalizationService.Tr("Java.Action.Uninstall"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        var installDir = GetInstallDir();
        if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(installDir))
        {
            await AdminService.RequireAdminAsync(root, "delete-java",
                inst.InstallPath, inst.ZipPath ?? "");
            return;
        }
        try
        {
            JavaService.Instance.DeleteInstalled(inst);
            _selectedPath = null;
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

    /// <summary>重新加载界面文字（语言切换时由 MainWindow 调用）</summary>
    public void RefreshLocalization()
    {
        BuildUi();
        RefreshInstalled();
        if (IsLoaded)
        {
            _pageLoaded = true;
            _pollTimer.Start();
        }
    }

    /// <summary>刷新页面状态与已安装列表</summary>
    public void RefreshAll()
    {
        RefreshInstalled();
    }

    private static readonly Windows.UI.Color ColorDefault = Windows.UI.Color.FromArgb(255, 0, 120, 212);
    private static readonly Windows.UI.Color ColorInstalled = Windows.UI.Color.FromArgb(255, 140, 140, 140);
}
