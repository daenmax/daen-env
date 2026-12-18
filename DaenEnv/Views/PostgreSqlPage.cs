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
/// 数据库 - PostgreSQL 页面：
/// - 顶部：PostgreSQL 图标/标题/官网链接；
/// - 左侧：已安装版本列表（底部固定“安装”按钮）；
/// - 右侧：版本详情、启动/停止、卸载（启动按钮左侧）以及常用配置/配置文件/端口/日志/密码/打开目录等操作。
/// </summary>
public sealed class PostgreSqlPage : UserControl
{
    private readonly DispatcherQueueTimer _pollTimer;
    private readonly Dictionary<string, ToolWindowBase> _toolWindows = new();

    private Grid _root = null!;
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

    public PostgreSqlPage()
    {
        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) =>
        {
            if (!_pageLoaded || _operationBusy) return;
            var signature = ComputeStateSignature(PostgreSqlService.Instance.ScanInstalled());
            if (signature != _lastStateSignature) RefreshInstalled();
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

        PostgreSqlService.Instance.CatalogChanged += OnCatalogChanged;
        BuildUi();

        if (!PostgreSqlService.Instance.HasLoaded)
            _ = PostgreSqlService.Instance.EnsureCatalogLoadedAsync();
    }

    private void BuildUi()
    {
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 顶部：图标 + 标题 + 官网链接 =====
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        var iconImage = new Image { Width = 22, Height = 22 };
        _ = LoadIconAsync(iconImage, IconHelper.IconPostgreSqlResource);
        header.Children.Add(iconImage);
        header.Children.Add(new TextBlock
        {
            Text = "PostgreSQL",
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
        ToolTipService.SetToolTip(linkButton, LocalizationService.Tr("PostgreSql.OpenWebsite"));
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
            Text = LocalizationService.Tr("MySql.InstalledVersions"),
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
                FileName = PostgreSqlDefaults.WebsiteUrl,
                UseShellExecute = true
            });
        }
        catch { /* 忽略 */ }
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshInstalled();
    }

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
        App.RunOnUi(() => { if (_listPanel != null) RefreshInstalled(); });
    }

    private static string ComputeStateSignature(List<InstalledPostgreSql> installed)
    {
        return string.Join("|", installed.Select(i =>
            $"{i.Version}:{i.InstallPath}:{i.IsRunning}:{i.Port}:{i.Password}:{i.InstalledAt}:{i.IsInitialized}"));
    }

    private void RefreshInstalled()
    {
        if (_listPanel == null) return;

        var installed = PostgreSqlService.Instance.ScanInstalled();
        _lastStateSignature = ComputeStateSignature(installed);

        if (_selectedPath != null && !installed.Any(i => PathsEqual(i.InstallPath, _selectedPath)))
            _selectedPath = null;
        if (_selectedPath == null && installed.Count > 0)
            _selectedPath = installed[0].InstallPath;

        _listPanel.Children.Clear();
        if (installed.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
            if (!PostgreSqlService.Instance.HasLoaded)
                _emptyText.Text = LocalizationService.Tr("PostgreSql.Loading");
            else if (PostgreSqlService.Instance.Catalog == null)
                _emptyText.Text = string.Format(LocalizationService.Tr("PostgreSql.LoadError"), PostgreSqlService.Instance.LastError);
            else
                _emptyText.Text = LocalizationService.Tr("PostgreSql.NoInstalled");
        }
        else
        {
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var inst in installed)
                _listPanel.Children.Add(BuildListRow(inst));
        }

        var selected = installed.FirstOrDefault(i => PathsEqual(i.InstallPath, _selectedPath));
        RefreshDetail(selected);
    }

    private UIElement BuildListRow(InstalledPostgreSql inst)
    {
        var selected = PathsEqual(inst.InstallPath, _selectedPath);
        var busyForThis = _operationBusy && PathsEqual(_busyPath, inst.InstallPath);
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

    private void RefreshDetail(InstalledPostgreSql? inst)
    {
        _detailPanel.Children.Clear();
        if (inst == null)
        {
            _detailPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("PostgreSql.SelectHint"),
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

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(new TextBlock
        {
            Text = inst.Version,
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        titleRow.Children.Add(BuildStatusBadge(statusText, isRunning, busyForThis));
        headerGrid.Children.Add(titleRow);

        var toggleButton = new Button { MinWidth = 88, VerticalAlignment = VerticalAlignment.Center };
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
            Text = LocalizationService.Tr("PostgreSql.VersionDetails"),
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(0, -4, 0, 0)
        });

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
        AddField(fieldsGrid, 1, 1, LocalizationService.Tr("PostgreSql.Detail.SuperuserPassword"), inst.Password, selectable: true);
        AddField(fieldsGrid, 2, 0, LocalizationService.Tr("PostgreSql.Detail.ConnectionAccount"), "postgres@127.0.0.1");
        AddField(fieldsGrid, 2, 1, LocalizationService.Tr("PostgreSql.Detail.DefaultDatabase"),
            PostgreSqlDefaults.DefaultDatabase);
        AddField(fieldsGrid, 3, 0, LocalizationService.Tr("MySql.Detail.InstallTime"), inst.InstalledAt);
        AddField(fieldsGrid, 3, 1, LocalizationService.Tr("Db.Detail.Bind"), inst.Bind, selectable: true);
        AddField(fieldsGrid, 4, 0, LocalizationService.Tr("MySql.Detail.DataDir"), inst.DataDir, selectable: true);
        AddField(fieldsGrid, 4, 1, LocalizationService.Tr("MySql.Detail.ConfigFile"), inst.ConfigPath, selectable: true);
        AddField(fieldsGrid, 5, 0, LocalizationService.Tr("MySql.Detail.InstallDir"), inst.InstallPath, selectable: true, columnSpan: 2);
        detailCard.Child = fieldsGrid;
        _detailPanel.Children.Add(detailCard);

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

        Button MakeActionButton(string labelKey, int row, int col, Action click)
        {
            var button = new Button
            {
                Content = LocalizationService.Tr(labelKey),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FontSize = 12,
                Padding = new Thickness(6, 6, 6, 6),
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) => click();
            Grid.SetRow(button, row);
            Grid.SetColumn(button, col);
            buttonGrid.Children.Add(button);
            return button;
        }

        MakeActionButton("MySql.Action.CommonConfig", 0, 0, () =>
            ShowToolWindow($"pgcommon:{inst.InstallPath}",
                () => new PostgreSqlCommonConfigWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.ConfigFile", 0, 1, () =>
            ShowToolWindow($"pgconfig:{inst.InstallPath}",
                () => new PostgreSqlConfigFileWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Port", 0, 2, () =>
            ShowToolWindow($"pgport:{inst.InstallPath}",
                () => new PostgreSqlPortWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Log", 0, 3, () =>
            ShowToolWindow($"pglog:{inst.InstallPath}",
                () => new PostgreSqlLogWindow(inst)));
        MakeActionButton("PostgreSql.Action.Password", 1, 0, () =>
            ShowToolWindow($"pgpwd:{inst.InstallPath}",
                () => new PostgreSqlPasswordWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.Databases", 1, 1, () =>
            ShowToolWindow($"pgdbs:{inst.InstallPath}",
                () => new PostgreSqlDatabasesWindow(inst)));
        MakeActionButton("MySql.Action.Users", 1, 2, () =>
            ShowToolWindow($"pgusers:{inst.InstallPath}",
                () => new PostgreSqlUsersWindow(inst, RefreshNow)));
        MakeActionButton("MySql.Action.OpenDir", 1, 3, () => UiHelpers.OpenFolder(inst.InstallPath));
        actionsStack.Children.Add(buttonGrid);
        actionsCard.Child = actionsStack;
        _detailPanel.Children.Add(actionsCard);
    }

    private UIElement BuildStatusBadge(string text, bool running, bool busy)
    {
        var dotColor = busy ? ColorBusy : running ? ColorRunning : ColorStopped;
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = new SolidColorBrush(dotColor)
        });
        stack.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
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

    private async Task ToggleRunningAsync(InstalledPostgreSql inst)
    {
        if (_operationBusy) return;

        var wasRunning = PostgreSqlService.Instance.IsRunning(inst.InstallPath);
        _operationBusy = true;
        _busyPath = inst.InstallPath;
        _busyStatusKey = wasRunning ? "MySql.Status.Stopping" : "MySql.Status.Starting";
        RefreshInstalled();

        string? error = null;
        try
        {
            if (wasRunning)
                await Task.Run(() => PostgreSqlService.Instance.StopAsync(inst.InstallPath));
            else
                await Task.Run(() => PostgreSqlService.Instance.StartAsync(inst.InstallPath));
        }
        catch (PortOccupiedException ex)
        {
            error = string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port);
        }
        catch (Exception ex)
        {
            error = string.Format(
                LocalizationService.Tr(wasRunning ? "PostgreSql.StopFailed" : "PostgreSql.StartFailed"), ex.Message);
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
            var titleKey = wasRunning ? "PostgreSql.StopFailedTitle" : "PostgreSql.StartFailedTitle";
            await ErrorDialogHelper.ShowCopyableAsync(XamlRoot, LocalizationService.Tr(titleKey), error);
        }
    }

    private async Task UninstallAsync(InstalledPostgreSql inst)
    {
        if (_operationBusy) return;

        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            string.Format(LocalizationService.Tr("Db.Uninstall.Title"), "PostgreSQL"),
            string.Format(LocalizationService.Tr("PostgreSql.Uninstall.Confirm"), inst.Version),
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
            await Task.Run(() => PostgreSqlService.Instance.UninstallAsync(inst.InstallPath));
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
            await AdminService.ShowMessageAsync(XamlRoot, LocalizationService.Tr("Common.Error"), error);
    }

    private async Task ShowInstallDialogAsync()
    {
        if (XamlRoot == null) return;

        var installRoot = PostgreSqlService.Instance.ResolveInstallRoot();
        if (string.IsNullOrEmpty(installRoot))
        {
            var tipDialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = LocalizationService.Tr("Db.InstallDirRequired.Title"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("Db.InstallDirRequired.Message"), "PostgreSQL"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = LocalizationService.Tr("Db.InstallDirRequired.GoSettings"),
                CloseButtonText = LocalizationService.Tr("Common.Close"),
                DefaultButton = ContentDialogButton.Primary
            };
            try
            {
                if (await tipDialog.ShowAsync() == ContentDialogResult.Primary)
                    App.Instance.ShowSettingsWindow("Data");
            }
            catch { /* 忽略 */ }
            return;
        }

        var dialog = new PostgreSqlInstallDialog(this, XamlRoot);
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

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorStopped = Windows.UI.Color.FromArgb(255, 140, 140, 140);
    private static readonly Windows.UI.Color ColorBusy = Windows.UI.Color.FromArgb(255, 202, 120, 0);
}
