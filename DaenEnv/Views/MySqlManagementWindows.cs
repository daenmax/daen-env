using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>MySQL 连接权限（host）下拉框与中文显示的统一处理</summary>
internal static class MySqlHostUi
{
    public const string Localhost = "localhost";
    public const string AnyHost = "%";

    /// <summary>创建中文描述的主机下拉框（仅本机 / 任意主机 / 当前自定义主机）</summary>
    public static ComboBox CreateHostComboBox(string? selectedHost = null)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AddOption(combo, Localhost, LocalizationService.Tr("MySql.Host.Localhost"));
        AddOption(combo, AnyHost, LocalizationService.Tr("MySql.Host.Any"));

        var host = string.IsNullOrWhiteSpace(selectedHost) ? AnyHost : selectedHost.Trim();
        var selected = FindOption(combo, host);
        if (selected == null)
        {
            var item = new ComboBoxItem
            {
                Content = string.Format(LocalizationService.Tr("MySql.Host.Custom"), host),
                Tag = host
            };
            combo.Items.Add(item);
            selected = item;
        }
        combo.SelectedItem = selected;
        return combo;
    }

    public static string GetSelectedHost(ComboBox combo, string fallback = AnyHost)
    {
        if (combo.SelectedItem is ComboBoxItem item && item.Tag is string tag && tag.Length > 0)
            return tag;
        return fallback;
    }

    /// <summary>把 host 值转成中文描述用于列表展示</summary>
    public static string FormatHost(string host)
    {
        if (host.Equals(Localhost, StringComparison.OrdinalIgnoreCase))
            return LocalizationService.Tr("MySql.Host.Localhost");
        if (host == AnyHost)
            return LocalizationService.Tr("MySql.Host.Any");
        return string.Format(LocalizationService.Tr("MySql.Host.Custom"), host);
    }

    private static void AddOption(ComboBox combo, string value, string label)
    {
        combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
    }

    private static ComboBoxItem? FindOption(ComboBox combo, string value)
    {
        return combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            item.Tag is string tag && tag.Equals(value, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// MySQL 用户管理子窗口（列表 + 右键菜单 + 弹窗形式）：
/// - 列表展示：用户名、密码、数据库权限、连接权限、锁定状态；
/// - 隐藏 MySQL 默认系统用户和 root；
/// - 列表上方“添加用户”打开弹窗；右键用户可修改密码、数据库权限、连接权限、锁定状态、删除；
/// - 工具栏保留“允许 root 远程连接（%）”开关。
/// </summary>
public sealed class MySqlUsersWindow : ToolWindowBase
{
    private sealed class UserRowData
    {
        public required MySqlUserInfo Info;
        public required string PasswordText;
        public required string DatabasePrivilegesText;
        public required MySqlUserGrants Grants;
    }

    private const string PasswordMask = "******";

    private readonly InstalledMySql _installed;
    private readonly Action? _onChanged;
    private readonly bool _running;
    private readonly MySqlService _service = MySqlService.Instance;

    private readonly Button _addUserButton;
    private readonly CheckBox _rootRemoteCheck;
    private readonly TextBlock _status;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private readonly Grid _headerGrid;

    private bool _loading;
    private bool _busy;
    private bool _dialogOpen;

    public MySqlUsersWindow(InstalledMySql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("MySql.Users.Title"), installed.Version),
            IconHelper.IconMySqlResource, 920, 620)
    {
        _installed = installed;
        _onChanged = onChanged;
        _running = _service.IsRunning(installed.InstallPath);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 工具栏
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 状态/提示
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 表头
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 列表

        // ===== 工具栏：添加用户（左） + root 远程连接开关（右） =====
        var toolbar = new Grid();
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _addUserButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("MySql.Users.Add") }
                }
            },
            IsEnabled = _running
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            _addUserButton.Style = accentStyle as Style;
        _addUserButton.Click += async (_, _) => await ShowAddUserDialogAsync();
        toolbar.Children.Add(_addUserButton);

        _rootRemoteCheck = new CheckBox
        {
            Content = LocalizationService.Tr("MySql.Users.AllowRootRemote"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            IsEnabled = _running
        };
        _rootRemoteCheck.Checked += async (_, _) =>
        {
            if (_loading || _busy) return;
            await SetRootRemoteAsync(true);
        };
        _rootRemoteCheck.Unchecked += async (_, _) =>
        {
            if (_loading || _busy) return;
            await SetRootRemoteAsync(false);
        };
        ToolTipService.SetToolTip(_rootRemoteCheck, LocalizationService.Tr("MySql.Users.ConnectionHint"));
        Grid.SetColumn(_rootRemoteCheck, 2);
        toolbar.Children.Add(_rootRemoteCheck);
        BodyRoot.Children.Add(toolbar);

        // ===== 状态/说明行 =====
        _status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_status, 1);
        BodyRoot.Children.Add(_status);

        // ===== 表头 =====
        _headerGrid = CreateColumnsGrid();
        _headerGrid.Margin = new Thickness(8, 12, 20, 4);
        AddHeaderCell("MySql.Users.Column.User", 0);
        AddHeaderCell("MySql.Users.Column.Password", 1);
        AddHeaderCell("MySql.Users.Column.Databases", 2);
        AddHeaderCell("MySql.Users.Column.Host", 3);
        AddHeaderCell("MySql.Users.Column.Lock", 4);
        Grid.SetRow(_headerGrid, 2);
        BodyRoot.Children.Add(_headerGrid);

        // ===== 列表 =====
        _listPanel = new StackPanel { Spacing = 4 };
        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("MySql.Users.EmptyList"),
            FontSize = 13,
            Opacity = 0.65,
            Margin = new Thickness(8, 24, 8, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var listContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);

        var scroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 3);
        BodyRoot.Children.Add(scroller);

        if (!_running)
        {
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.NotRunning"), false);
            _emptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Users.ContextHint"), null);
            _ = ReloadUsersAsync();
        }
    }

    private static Grid CreateColumnsGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(11, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9, GridUnitType.Star) });
        return grid;
    }

    private void AddHeaderCell(string key, int column)
    {
        var text = new TextBlock
        {
            Text = LocalizationService.Tr(key),
            FontSize = 12,
            Opacity = 0.75,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(text, column);
        _headerGrid.Children.Add(text);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _addUserButton.IsEnabled = _running && !_busy;
        _rootRemoteCheck.IsEnabled = _running && !_busy;
    }

    private static StackPanel LabeledField(string labelKey, FrameworkElement control)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
        stack.Children.Add(control);
        return stack;
    }

    private static TextBlock CreateDialogError()
    {
        return new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
            Visibility = Visibility.Collapsed
        };
    }

    private static void ShowDialogError(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    private static void HideDialogError(TextBlock error)
    {
        error.Visibility = Visibility.Collapsed;
    }

    private static async Task RunDialogAsync(ContentDialog dialog)
    {
        try { await dialog.ShowAsync(); } catch { /* 忽略 */ }
    }

    private async Task ReloadUsersAsync()
    {
        if (!_running) return;

        // 加载期间显示遮罩（查询很快结束时遮罩不会出现）
        ShowLoading();
        try
        {
            // 用户列表与“所有用户的授权”并发读取（各启动一个 mysql.exe）
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var grantsTask = _service.GetAllUserGrantsAsync(_installed.InstallPath);
            await Task.WhenAll(usersTask, grantsTask);

            var result = await usersTask;
            if (!result.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
                return;
            }

            var allUsers = result.Users;
            _loading = true;
            _rootRemoteCheck.IsChecked = allUsers.Any(u =>
                u.User.Equals("root", StringComparison.OrdinalIgnoreCase) && u.Host == "%");
            _loading = false;

            // 授权读取失败时仍然展示列表，但在状态行提示（数据库权限列会按无授权显示）
            var grantsResult = await grantsTask;
            if (!grantsResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), grantsResult.Error), false);
            }
            var grantsMap = grantsResult.Grants;

            var visibleUsers = allUsers
                .Where(u => !MySqlService.IsHiddenDefaultUser(u))
                .ToList();

            var rows = new List<UserRowData>();
            foreach (var user in visibleUsers)
            {
                // 授权来自一次性读取的 grantsMap，不再为每个用户各查一次 SHOW GRANTS
                var grants = grantsMap.TryGetValue(
                    MySqlService.UserMetaKey(user.User, user.Host), out var found)
                    ? found
                    : new MySqlUserGrants();
                var password = _service.GetStoredUserPassword(
                    _installed.InstallPath, user.User, user.Host) ?? PasswordMask;

                string dbText;
                if (grants.HasGlobal)
                {
                    dbText = LocalizationService.Tr("MySql.Users.AllDatabases");
                }
                else
                {
                    var dbs = grants.Databases
                        .Where(db => !MySqlService.IsProtectedDatabase(db))
                        .OrderBy(db => db, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    dbText = dbs.Count == 0
                        ? LocalizationService.Tr("MySql.Users.NoDatabaseAccess")
                        : string.Join("、", dbs);
                }

                rows.Add(new UserRowData
                {
                    Info = user,
                    PasswordText = password,
                    DatabasePrivilegesText = dbText,
                    Grants = grants
                });
            }

            RenderRows(rows);
        }
        finally
        {
            HideLoading();
        }
    }

    private void RenderRows(List<UserRowData> rows)
    {
        _listPanel.Children.Clear();
        if (rows.Count == 0)
        {
            _emptyText.Visibility = Visibility.Visible;
            return;
        }
        _emptyText.Visibility = Visibility.Collapsed;

        foreach (var data in rows)
        {
            _listPanel.Children.Add(BuildUserRow(data));
        }
    }

    private UIElement BuildUserRow(UserRowData data)
    {
        var grid = CreateColumnsGrid();
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        TextBlock Cell(string text, int column, bool wrap = false)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
            };
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
            return block;
        }

        Cell(data.Info.User, 0);
        Cell(data.PasswordText, 1);
        Cell(data.DatabasePrivilegesText, 2, wrap: true);
        Cell(MySqlHostUi.FormatHost(data.Info.Host), 3);
        Cell(LocalizationService.Tr(data.Info.IsLocked
            ? "MySql.Users.StatusLocked"
            : "MySql.Users.StatusUnlocked"), 4);

        var border = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 9, 8, 9)
        };
        border.Child = grid;
        border.ContextFlyout = BuildUserMenu(data);
        return border;
    }

    private MenuFlyout BuildUserMenu(UserRowData data)
    {
        var flyout = new MenuFlyout();

        var copyUser = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.CopyUsername")
        };
        copyUser.Click += (_, _) => CopyToClipboard(data.Info.User);
        flyout.Items.Add(copyUser);

        var copyPassword = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.CopyPassword"),
            IsEnabled = data.PasswordText != PasswordMask
        };
        copyPassword.Click += (_, _) => CopyToClipboard(data.PasswordText);
        flyout.Items.Add(copyPassword);
        flyout.Items.Add(new MenuFlyoutSeparator());

        var changePassword = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.ChangePassword")
        };
        changePassword.Click += async (_, _) => await ShowChangePasswordDialogAsync(data.Info);
        flyout.Items.Add(changePassword);

        var changeDatabases = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.ChangeDatabases")
        };
        changeDatabases.Click += async (_, _) => await ShowChangeDatabasesDialogAsync(data.Info);
        flyout.Items.Add(changeDatabases);

        var changeHost = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.ChangeHost")
        };
        changeHost.Click += async (_, _) => await ShowChangeHostDialogAsync(data.Info);
        flyout.Items.Add(changeHost);

        // 锁定状态菜单根据当前状态动态显示：已锁定 -> 解锁；未锁定 -> 锁定
        var toggleLock = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(data.Info.IsLocked
                ? "MySql.Users.Menu.Unlock"
                : "MySql.Users.Menu.Lock")
        };
        toggleLock.Click += async (_, _) => await ToggleUserLockAsync(data.Info, !data.Info.IsLocked);
        flyout.Items.Add(toggleLock);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var delete = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.Delete")
        };
        delete.Click += async (_, _) => await DeleteUserAsync(data.Info);
        flyout.Items.Add(delete);

        return flyout;
    }

    private static void CopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch
        {
            // 复制失败忽略
        }
    }

    private async Task ToggleUserLockAsync(MySqlUserInfo user, bool locked)
    {
        if (!_running || _busy) return;

        SetBusy(true);
        try
        {
            var result = await _service.SetUserLockedAsync(
                _installed.InstallPath, user.User, user.Host, locked);
            if (!result.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
            }
        }
        finally
        {
            SetBusy(false);
        }
        await ReloadUsersAsync();
    }

    #region 工具栏操作

    private async Task<ComboBox> LoadUserHostComboAsync(string? selectedHost)
    {
        // 目前主机选项是固定的（中文描述下拉框），无需额外请求
        await Task.CompletedTask;
        return MySqlHostUi.CreateHostComboBox(selectedHost);
    }

    private async Task<List<string>> LoadAssignableDatabasesAsync()
    {
        var result = await _service.GetDatabasesAsync(_installed.InstallPath);
        if (!result.Ok) return new List<string>();
        return result.Databases
            .Where(db => !MySqlService.IsProtectedDatabase(db))
            .ToList();
    }

    private async Task SetRootRemoteAsync(bool enabled)
    {
        if (_busy) return;
        SetBusy(true);
        MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Users.Working"), null);
        try
        {
            var result = await _service.SetRootRemoteAccessAsync(_installed.InstallPath, enabled);
            if (result.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    LocalizationService.Tr(enabled ? "MySql.Users.RootRemoteEnabled" : "MySql.Users.RootRemoteDisabled"),
                    true);
            }
            else
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
            }
        }
        finally
        {
            SetBusy(false);
        }
        await ReloadUsersAsync();
    }

    private async Task ShowAddUserDialogAsync()
    {
        if (!_running || _busy || _dialogOpen) return;

        // 弹窗打开前要先读取数据库列表，期间显示遮罩，避免点了按钮没有反应
        List<string> databases;
        ShowLoading();
        try
        {
            databases = await LoadAssignableDatabasesAsync();
        }
        finally
        {
            HideLoading();
        }
        var dbChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

        var userBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.UsernamePlaceholder") };
        var pwdBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.PasswordPlaceholder") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.ConfirmPasswordPlaceholder") };
        var hostCombo = await LoadUserHostComboAsync(MySqlHostUi.AnyHost);

        var dbPanel = new StackPanel { Spacing = 2 };
        if (databases.Count == 0)
        {
            dbPanel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.NoDatabasesToAssign")));
        }
        else
        {
            foreach (var db in databases)
            {
                var check = new CheckBox { Content = db };
                dbChecks[db] = check;
                dbPanel.Children.Add(check);
            }
        }
        var dbScroll = new ScrollViewer
        {
            Content = dbPanel,
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(LabeledField("MySql.Users.Field.Username", userBox));
        panel.Children.Add(LabeledField("MySql.Users.Field.Password", pwdBox));
        panel.Children.Add(LabeledField("MySql.Users.Field.ConfirmPassword", confirmBox));
        panel.Children.Add(LabeledField("MySql.Users.Field.Host", hostCombo));
        panel.Children.Add(LabeledField("MySql.Users.Field.Databases", dbScroll));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr("MySql.Users.AddDialog.Title"),
            Content = new ScrollViewer
            {
                MaxHeight = 500,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel
            },
            PrimaryButtonText = LocalizationService.Tr("MySql.Users.Add"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var created = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            HideDialogError(error);

            var user = userBox.Text.Trim();
            var password = pwdBox.Text;
            if (user.Length == 0)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Users.UsernameRequired"));
                return;
            }
            if (password.Length == 0)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Users.PasswordRequired"));
                return;
            }
            if (password != confirmBox.Text)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Password.Mismatch"));
                return;
            }

            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var host = MySqlHostUi.GetSelectedHost(hostCombo, MySqlHostUi.AnyHost);
                var createResult = await _service.CreateUserAsync(
                    _installed.InstallPath, user, host, password);
                if (!createResult.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), createResult.Error));
                    return;
                }

                var selectedDbs = dbChecks
                    .Where(kv => kv.Value.IsChecked == true)
                    .Select(kv => kv.Key)
                    .ToList();
                if (selectedDbs.Count > 0)
                {
                    var grantResult = await _service.UpdateUserDatabaseAccessAsync(
                        _installed.InstallPath, user, host, selectedDbs);
                    if (!grantResult.Ok)
                    {
                        // 用户已创建但授权失败：关闭弹窗并在主列表上方提示，可右键继续修改
                        created = true;
                        sender.Hide();
                        MySqlWindowHelpers.SetStatus(_status,
                            string.Format(LocalizationService.Tr("MySql.OperationFailed"), grantResult.Error), false);
                        return;
                    }
                }

                created = true;
                sender.Hide();
            }
            finally
            {
                submitting = false;
                sender.IsPrimaryButtonEnabled = true;
            }
        };

        _dialogOpen = true;
        try { await RunDialogAsync(dialog); }
        finally { _dialogOpen = false; }

        if (created) await ReloadUsersAsync();
    }

    private async Task ShowChangePasswordDialogAsync(MySqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;

        var pwdBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.NewPasswordPlaceholder") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.ConfirmPasswordPlaceholder") };
        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(LabeledField("MySql.Users.Field.NewPassword", pwdBox));
        panel.Children.Add(LabeledField("MySql.Users.Field.ConfirmPassword", confirmBox));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("MySql.Users.ChangePassword.Title"), user.DisplayName),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var changed = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            HideDialogError(error);

            var newPassword = pwdBox.Text;
            if (newPassword.Length == 0)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Password.Required"));
                return;
            }
            if (newPassword != confirmBox.Text)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Password.Mismatch"));
                return;
            }

            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var result = await _service.ChangeUserPasswordAsync(
                    _installed.InstallPath, user.User, user.Host, newPassword);
                if (!result.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error));
                    return;
                }
                changed = true;
                sender.Hide();
            }
            finally
            {
                submitting = false;
                sender.IsPrimaryButtonEnabled = true;
            }
        };

        _dialogOpen = true;
        try { await RunDialogAsync(dialog); }
        finally { _dialogOpen = false; }

        if (changed)
        {
            await ReloadUsersAsync();
            if (user.User.Equals("root", StringComparison.OrdinalIgnoreCase) &&
                user.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                _onChanged?.Invoke();
        }
    }

    private async Task ShowChangeDatabasesDialogAsync(MySqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;

        // 弹窗打开前要先读取当前授权和数据库列表（两者并发），期间显示遮罩
        MySqlUserGrants grants;
        List<string> databases;
        ShowLoading();
        try
        {
            var grantsTask = _service.GetUserGrantsAsync(_installed.InstallPath, user.User, user.Host);
            var databasesTask = LoadAssignableDatabasesAsync();
            await Task.WhenAll(grantsTask, databasesTask);

            var grantsResult = await grantsTask;
            if (!grantsResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), grantsResult.Error), false);
                return;
            }
            grants = grantsResult.Grants;
            databases = await databasesTask;
        }
        finally
        {
            HideLoading();
        }

        if (grants.HasGlobal)
        {
            var noteDialog = new ContentDialog
            {
                XamlRoot = BodyRoot.XamlRoot,
                Title = string.Format(LocalizationService.Tr("MySql.Users.ChangeDatabases.Title"), user.DisplayName),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("MySql.Users.GlobalPrivilegeNote"),
                    TextWrapping = TextWrapping.Wrap
                },
                CloseButtonText = LocalizationService.Tr("Common.Close")
            };
            _dialogOpen = true;
            try { await RunDialogAsync(noteDialog); }
            finally { _dialogOpen = false; }
            return;
        }

        var dbChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var checkPanel = new StackPanel { Spacing = 2 };
        if (databases.Count == 0)
        {
            checkPanel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.NoDatabasesToAssign")));
        }
        else
        {
            foreach (var db in databases)
            {
                var check = new CheckBox
                {
                    Content = db,
                    IsChecked = grants.Databases.Contains(db)
                };
                dbChecks[db] = check;
                checkPanel.Children.Add(check);
            }
        }

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.DatabaseAccessHint")));
        panel.Children.Add(new ScrollViewer
        {
            Content = checkPanel,
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("MySql.Users.ChangeDatabases.Title"), user.DisplayName),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var saved = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            HideDialogError(error);

            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var chosen = dbChecks
                    .Where(kv => kv.Value.IsChecked == true)
                    .Select(kv => kv.Key)
                    .ToList();
                var result = await _service.UpdateUserDatabaseAccessAsync(
                    _installed.InstallPath, user.User, user.Host, chosen);
                if (!result.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error));
                    return;
                }
                saved = true;
                sender.Hide();
            }
            finally
            {
                submitting = false;
                sender.IsPrimaryButtonEnabled = true;
            }
        };

        _dialogOpen = true;
        try { await RunDialogAsync(dialog); }
        finally { _dialogOpen = false; }

        if (saved) await ReloadUsersAsync();
    }

    private async Task ShowChangeHostDialogAsync(MySqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;

        var hostCombo = await LoadUserHostComboAsync(user.Host);
        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.ChangeHost.Hint")));
        panel.Children.Add(LabeledField("MySql.Users.Field.Host", hostCombo));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("MySql.Users.ChangeHost.Title"), user.DisplayName),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var saved = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            HideDialogError(error);

            var newHost = MySqlHostUi.GetSelectedHost(hostCombo, user.Host);
            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var result = await _service.ChangeUserHostAsync(
                    _installed.InstallPath, user.User, user.Host, newHost);
                if (!result.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error));
                    return;
                }
                saved = true;
                sender.Hide();
            }
            finally
            {
                submitting = false;
                sender.IsPrimaryButtonEnabled = true;
            }
        };

        _dialogOpen = true;
        try { await RunDialogAsync(dialog); }
        finally { _dialogOpen = false; }

        if (saved) await ReloadUsersAsync();
    }

    private async Task DeleteUserAsync(MySqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;

        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("MySql.Users.DeleteConfirmTitle"),
            string.Format(LocalizationService.Tr("MySql.Users.DeleteConfirm"), user.DisplayName),
            LocalizationService.Tr("MySql.Users.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        SetBusy(true);
        try
        {
            var result = await _service.DropUserAsync(_installed.InstallPath, user.User, user.Host);
            if (!result.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
            }
        }
        finally
        {
            SetBusy(false);
        }
        await ReloadUsersAsync();
    }

    #endregion
}
