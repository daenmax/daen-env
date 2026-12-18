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
/// 数据库 - MySQL 页面：
/// - 顶部：MySQL 图标/标题/官网链接 + “安装”按钮（逻辑同 Java 安装弹窗）；
/// - 左侧（1/3）：已安装版本列表与运行状态；
/// - 右侧（2/3）：选中版本的运行状态、端口、root 密码、字符集、目录等详情，
///   以及常用配置 / 修改配置文件 / 修改端口 / 查看日志 / root 密码 / 打开安装目录 / 卸载等操作。
/// </summary>
public sealed class MySqlPage : UserControl
{
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
    private TextBlock _listHeader = null!;
    private StackPanel _listPanel = null!;
    private TextBlock _emptyText = null!;
    private StackPanel _detailPanel = null!;

    private string? _selectedPath;
    private string _lastStateSignature = "";
    private bool _pageLoaded;
    private bool _operationBusy;
    private string _busyPath = "";
    private string _busyStatusKey = "";

    public XamlRoot? PageXamlRoot => XamlRoot;

    public MySqlPage()
    {
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _operationBusy) return;
            // 只在状态确实变化时重建界面，避免鼠标点击按钮时被刷新打断
            var signature = ComputeStateSignature(MySqlService.Instance.ScanInstalled());
            if (signature != _lastStateSignature)
                RefreshInstalled();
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

        MySqlService.Instance.CatalogChanged += OnCatalogChanged;

        BuildUi();

        if (!MySqlService.Instance.HasLoaded)
        {
            _ = MySqlService.Instance.EnsureCatalogLoadedAsync();
        }
    }

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部：图标 + 标题 + 官网链接（安装按钮放到左侧列表底部） =====
        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadIconAsync(iconImage, IconHelper.IconMySqlResource);
        brand.Children.Add(iconImage);
        brand.Children.Add(new TextBlock
        {
            Text = "MySQL",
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
        ToolTipService.SetToolTip(linkButton, LocalizationService.Tr("MySql.OpenWebsite"));
        linkButton.Click += (_, _) => OpenWebsite();
        brand.Children.Add(linkButton);
        header.Children.Add(brand);
        _root.Children.Add(header);

        // ===== 主体：左 1/3 列表 + 右 2/3 详情 =====
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        Grid.SetRow(body, 1);

        // 左侧已安装列表卡片（标题 + 可滚动列表 + 底部固定安装按钮）
        var listCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 12, 0)
        };
        var listGrid = new Grid();
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _listHeader = new TextBlock
        {
            Text = LocalizationService.Tr("MySql.InstalledVersions"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        listGrid.Children.Add(_listHeader);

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

        // 安装按钮：始终固定在已安装版本列表的最底部，宽度与列表一致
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
                    new TextBlock { Text = LocalizationService.Tr("MySql.Install") }
                }
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            installButton.Style = accentStyle as Style;
        installButton.Click += (_, _) => _ = ShowInstallDialogAsync();
        Grid.SetRow(installButton, 2);
        listGrid.Children.Add(installButton);

        listCard.Child = listGrid;
        body.Children.Add(listCard);

        // 右侧详情（按需重建）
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

    private async Task LoadIconAsync(Image target, string resourceName)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(resourceName);
        if (bitmap != null) target.Source = bitmap;
    }

    private static void OpenWebsite()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = MySqlDefaults.WebsiteUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // 忽略
        }
    }

    #region 列表与详情刷新

    /// <summary>刷新页面（可从后台线程调用）</summary>
    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshInstalled();
    }

    /// <summary>刷新列表与详情（立即）</summary>
    public void RefreshAll() => RefreshNow();

    /// <summary>语言切换时重建界面文字</summary>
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

    private void OnCatalogChanged()
    {
        App.RunOnUi(() =>
        {
            if (_listPanel != null) RefreshInstalled();
        });
    }

    private static string ComputeStateSignature(List<InstalledMySql> installed)
    {
        return string.Join("|", installed.Select(i =>
            $"{i.Version}:{i.InstallPath}:{i.IsRunning}:{i.Port}:{i.RootPassword}:{i.Charset}:{i.InstalledAt}"));
    }

    private void RefreshInstalled()
    {
        if (_listPanel == null) return;

        var installed = MySqlService.Instance.ScanInstalled();
        _lastStateSignature = ComputeStateSignature(installed);

        // 保持选中项；失效则回退到第一个
        if (_selectedPath != null &&
            !installed.Any(i => PathsEqual(i.InstallPath, _selectedPath)))
        {
            _selectedPath = null;
        }
        if (_selectedPath == null && installed.Count > 0)
        {
            _selectedPath = installed[0].InstallPath;
        }

        _listPanel.Children.Clear();
        if (installed.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
            if (!MySqlService.Instance.HasLoaded)
                _emptyText.Text = LocalizationService.Tr("MySql.Loading");
            else if (MySqlService.Instance.Catalog == null)
                _emptyText.Text = string.Format(
                    LocalizationService.Tr("MySql.LoadError"), MySqlService.Instance.LastError);
            else
                _emptyText.Text = LocalizationService.Tr("MySql.NoInstalled");
        }
        else
        {
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var inst in installed)
            {
                _listPanel.Children.Add(BuildListRow(inst));
            }
        }

        var selected = installed.FirstOrDefault(i => PathsEqual(i.InstallPath, _selectedPath));
        RefreshDetail(selected);
    }

    private UIElement BuildListRow(InstalledMySql inst)
    {
        var selected = PathsEqual(inst.InstallPath, _selectedPath);
        var busyForThis = _operationBusy && PathsEqual(_busyPath, inst.InstallPath);
        var transparent = new SolidColorBrush(Colors.Transparent);
        var border = new Border
        {
            // 未选中也用透明背景，保证整行都能响应点击
            Background = selected
                ? GetBrush("SubtleFillColorSecondaryBrush") ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Tag = inst.InstallPath
        };

        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(new TextBlock
        {
            Text = inst.Version,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        var dotColor = busyForThis ? ColorBusy : inst.IsRunning ? ColorRunning : ColorStopped;
        statusRow.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(dotColor)
        });
        var statusText = busyForThis
            ? LocalizationService.Tr(_busyStatusKey)
            : LocalizationService.Tr(inst.IsRunning ? "MySql.Status.Running" : "MySql.Status.Stopped");
        statusRow.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("MySql.StatusLine"), statusText, inst.Port),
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

    private void RefreshDetail(InstalledMySql? inst)
    {
        _detailPanel.Children.Clear();

        if (inst == null)
        {
            _detailPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("MySql.SelectHint"),
                FontSize = 13,
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 24, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        var busyForThis = _operationBusy && PathsEqual(_busyPath, inst.InstallPath);
        var isRunning = inst.IsRunning;
        var statusText = busyForThis
            ? LocalizationService.Tr(_busyStatusKey)
            : LocalizationService.Tr(isRunning ? "MySql.Status.Running" : "MySql.Status.Stopped");

        // ===== 头部：版本 + 状态徽章 + 启动/停止按钮 =====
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
        titleRow.Children.Add(BuildStatusBadge(statusText, isRunning, busyForThis));
        headerGrid.Children.Add(titleRow);

        var toggleButton = new Button
        {
            MinWidth = 88,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (busyForThis)
        {
            toggleButton.Content = LocalizationService.Tr(_busyStatusKey);
            toggleButton.IsEnabled = false;
        }
        else if (isRunning)
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Stop");
            if (Application.Current.Resources.TryGetValue("StopActionButtonStyle", out var stopStyle))
                toggleButton.Style = stopStyle as Style;
        }
        else
        {
            toggleButton.Content = LocalizationService.Tr("MySql.Start");
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
                toggleButton.Style = accent as Style;
        }
        toggleButton.Click += async (_, _) => await ToggleRunningAsync(inst);
        Grid.SetColumn(toggleButton, 2);
        headerGrid.Children.Add(toggleButton);

        // 卸载按钮放在启动/停止按钮左侧
        var uninstallHeaderButton = new Button
        {
            Content = LocalizationService.Tr("MySql.Action.Uninstall"),
            Style = (Style)Application.Current.Resources["DangerActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = !busyForThis && !isRunning
        };
        ToolTipService.SetToolTip(uninstallHeaderButton, LocalizationService.Tr("Db.Uninstall.NeedStop"));
        uninstallHeaderButton.Click += (_, _) => _ = UninstallAsync(inst);
        Grid.SetColumn(uninstallHeaderButton, 1);
        headerGrid.Children.Add(uninstallHeaderButton);
        _detailPanel.Children.Add(headerGrid);

        _detailPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("MySql.VersionDetails"),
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
        for (var i = 0; i < 6; i++)
            fieldsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        AddField(fieldsGrid, 0, 0, LocalizationService.Tr("MySql.Detail.RunStatus"), statusText);
        AddField(fieldsGrid, 0, 1, LocalizationService.Tr("MySql.Detail.Port"), inst.Port.ToString());
        AddField(fieldsGrid, 1, 0, LocalizationService.Tr("MySql.Detail.Charset"), inst.Charset);
        AddField(fieldsGrid, 1, 1, LocalizationService.Tr("MySql.Detail.RootPassword"), inst.RootPassword, selectable: true);
        AddField(fieldsGrid, 2, 0, LocalizationService.Tr("MySql.Detail.InstallTime"), inst.InstalledAt);
        AddField(fieldsGrid, 2, 1, LocalizationService.Tr("MySql.Detail.ConnectionAccount"),
            MySqlService.RootConnectionAccount);
        AddField(fieldsGrid, 3, 0, LocalizationService.Tr("MySql.Detail.DataDir"), inst.DataDir, selectable: true);
        AddField(fieldsGrid, 3, 1, LocalizationService.Tr("MySql.Detail.ConfigFile"), inst.ConfigPath, selectable: true);
        AddField(fieldsGrid, 4, 0, LocalizationService.Tr("Db.Detail.Bind"), inst.Bind, selectable: true, columnSpan: 2);
        AddField(fieldsGrid, 5, 0, LocalizationService.Tr("MySql.Detail.InstallDir"), inst.InstallPath,
            selectable: true, columnSpan: 2);
        detailCard.Child = fieldsGrid;
        _detailPanel.Children.Add(detailCard);

        // ===== 管理操作卡片 =====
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
        for (var i = 0; i < 4; i++)
            buttonGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 2; i++)
            buttonGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Button MakeActionButton(string labelKey, int row, int col, Action click, bool danger = false)
        {
            var button = new Button
            {
                Content = LocalizationService.Tr(labelKey),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                Padding = new Thickness(6, 6, 6, 6),
                Margin = new Thickness(0, 0, 8, 8)
            };
            if (danger)
                button.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28));
            button.Click += (_, _) => click();
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            buttonGrid.Children.Add(button);
            return button;
        }

        MakeActionButton("MySql.Action.CommonConfig", 0, 0, () =>
            ShowToolWindow($"common:{inst.InstallPath}",
                () => new MySqlCommonConfigWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.ConfigFile", 0, 1, () =>
            ShowToolWindow($"config:{inst.InstallPath}",
                () => new MySqlConfigFileWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Port", 0, 2, () =>
            ShowToolWindow($"port:{inst.InstallPath}",
                () => new MySqlPortWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Log", 0, 3, () =>
            ShowToolWindow($"log:{inst.InstallPath}",
                () => new MySqlLogWindow(inst)));
        MakeActionButton("MySql.Action.RootPassword", 1, 0, () =>
            ShowToolWindow($"password:{inst.InstallPath}",
                () => new MySqlRootPasswordWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Databases", 1, 1, () =>
            ShowToolWindow($"databases:{inst.InstallPath}",
                () => new MySqlDatabasesWindow(inst)));
        MakeActionButton("MySql.Action.Users", 1, 2, () =>
            ShowToolWindow($"users:{inst.InstallPath}",
                () => new MySqlUsersWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.OpenDir", 1, 3, () => UiHelpers.OpenFolder(inst.InstallPath));

        actionsStack.Children.Add(buttonGrid);
        actionsCard.Child = actionsStack;
        _detailPanel.Children.Add(actionsCard);
    }

    private UIElement BuildStatusBadge(string text, bool running, bool busy)
    {
        var dotColor = busy ? ColorBusy : running ? ColorRunning : ColorStopped;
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
            Fill = new SolidColorBrush(dotColor)
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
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
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            Opacity = 0.7
        });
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

    private static Brush? GetBrush(string key)
    {
        return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
    }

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

    #endregion

    #region 启动/停止/卸载与子窗口

    private async Task ToggleRunningAsync(InstalledMySql inst)
    {
        if (_operationBusy) return;

        var wasRunning = MySqlService.Instance.IsRunning(inst.InstallPath);
        _operationBusy = true;
        _busyPath = inst.InstallPath;
        _busyStatusKey = wasRunning ? "MySql.Status.Stopping" : "MySql.Status.Starting";
        RefreshInstalled();

        string? error = null;
        try
        {
            if (wasRunning)
                await Task.Run(() => MySqlService.Instance.StopAsync(inst.InstallPath));
            else
                await Task.Run(() => MySqlService.Instance.StartAsync(inst.InstallPath));
        }
        catch (MySqlPortOccupiedException ex)
        {
            error = string.Format(LocalizationService.Tr("MySql.PortOccupied"), ex.Port);
        }
        catch (Exception ex)
        {
            error = string.Format(
                LocalizationService.Tr(wasRunning ? "MySql.StopFailed" : "MySql.StartFailed"), ex.Message);
        }
        finally
        {
            _operationBusy = false;
            _busyPath = "";
            _busyStatusKey = "";
            RefreshInstalled();
        }

        if (error != null)
        {
            var titleKey = wasRunning ? "MySql.StopFailedTitle" : "MySql.StartFailedTitle";
            await ErrorDialogHelper.ShowCopyableAsync(
                XamlRoot, LocalizationService.Tr(titleKey), error);
        }
    }

    private async Task UninstallAsync(InstalledMySql inst)
    {
        if (_operationBusy) return;

        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("MySql.Uninstall.Title"),
            string.Format(LocalizationService.Tr("MySql.Uninstall.Confirm"), inst.Version),
            LocalizationService.Tr("MySql.Action.Uninstall"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        _operationBusy = true;
        _busyPath = inst.InstallPath;
        _busyStatusKey = "MySql.Status.Uninstalling";
        RefreshInstalled();

        string? error = null;
        try
        {
            await Task.Run(() => MySqlService.Instance.UninstallAsync(inst.InstallPath));
        }
        catch (Exception ex)
        {
            error = string.Format(LocalizationService.Tr("MySql.Uninstall.Failed"), ex.Message);
        }
        finally
        {
            _operationBusy = false;
            _busyPath = "";
            _busyStatusKey = "";
            _selectedPath = null;
            RefreshInstalled();
        }

        if (error != null)
        {
            await AdminService.ShowMessageAsync(XamlRoot, LocalizationService.Tr("Common.Error"), error);
        }
    }

    private async Task ShowInstallDialogAsync()
    {
        if (XamlRoot == null) return;

        // 安装目录为空或包含不可用特殊字符时，先提示用户去设置安装目录
        var installRoot = MySqlService.Instance.ResolveInstallRoot();
        if (string.IsNullOrEmpty(installRoot))
        {
            var tipDialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = LocalizationService.Tr("MySql.InstallDirRequired.Title"),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("MySql.InstallDirRequired.Message"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = LocalizationService.Tr("MySql.InstallDirRequired.GoSettings"),
                CloseButtonText = LocalizationService.Tr("Common.Close"),
                DefaultButton = ContentDialogButton.Primary
            };
            try
            {
                if (await tipDialog.ShowAsync() == ContentDialogResult.Primary)
                    App.Instance.ShowSettingsWindow("Data");
            }
            catch
            {
                // 忽略
            }
            return;
        }

        var dialog = new MySqlInstallDialog(this, XamlRoot);
        _ = dialog.ShowAsync();
    }

    private void ShowToolWindow(string key, Func<ToolWindowBase> factory)
    {
        if (_toolWindows.TryGetValue(key, out var existing))
        {
            try
            {
                existing.ActivateAndBringToFront();
                return;
            }
            catch
            {
                _toolWindows.Remove(key);
            }
        }

        try
        {
            var window = factory();
            _toolWindows[key] = window;
            window.Closed += (_, _) =>
            {
                if (_toolWindows.TryGetValue(key, out var current) &&
                    ReferenceEquals(current, window))
                {
                    _toolWindows.Remove(key);
                }
            };
            window.ActivateAndBringToFront();
        }
        catch
        {
            // 打开子窗口失败忽略
        }
    }

    #endregion

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorStopped = Windows.UI.Color.FromArgb(255, 140, 140, 140);
    private static readonly Windows.UI.Color ColorBusy = Windows.UI.Color.FromArgb(255, 202, 120, 0);
}
