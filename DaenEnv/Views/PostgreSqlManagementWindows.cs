using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>PostgreSQL 数据库管理：列表（数据库名/编码/所有者/已分配用户）+ 右键分配用户/删除 + 顶部添加数据库</summary>
public sealed class PostgreSqlDatabasesWindow : ToolWindowBase
{
    private sealed class DatabaseRowData
    {
        public required PostgreSqlDatabaseInfo Info;
        public required string AssignedUsersText;
    }

    private readonly InstalledPostgreSql _installed;
    private readonly bool _running;
    private readonly PostgreSqlService _service = PostgreSqlService.Instance;
    private readonly Button _addButton;
    private readonly TextBlock _status;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private bool _busy;
    private bool _dialogOpen;

    public PostgreSqlDatabasesWindow(InstalledPostgreSql installed)
        : base(string.Format(LocalizationService.Tr("PostgreSql.Databases.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 920, 620)
    {
        _installed = installed;
        _running = _service.IsRunning(installed.InstallPath);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("PostgreSql.Databases.Add") }
                }
            },
            IsEnabled = _running
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            _addButton.Style = accentStyle as Style;
        _addButton.Click += async (_, _) => await ShowAddDatabaseDialogAsync();
        BodyRoot.Children.Add(_addButton);

        _status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_status, 1);
        BodyRoot.Children.Add(_status);

        var header = CreateColumnsGrid();
        header.Margin = new Thickness(8, 12, 20, 4);
        var headerKeys = new[]
        {
            "PostgreSql.Databases.Column.Name",
            "PostgreSql.Databases.Column.Encoding",
            "PostgreSql.Databases.Column.Owner",
            "PostgreSql.Databases.Column.Users"
        };
        for (var i = 0; i < headerKeys.Length; i++)
        {
            var text = new TextBlock
            {
                Text = LocalizationService.Tr(headerKeys[i]),
                FontSize = 12,
                Opacity = 0.75,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(text, i);
            header.Children.Add(text);
        }
        Grid.SetRow(header, 2);
        BodyRoot.Children.Add(header);

        _listPanel = new StackPanel { Spacing = 4 };
        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("PostgreSql.Databases.EmptyList"),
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
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("PostgreSql.NotRunning"), false);
        else
        {
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("PostgreSql.Databases.ContextHint"), null);
            _ = ReloadAsync();
        }
    }

    private static Grid CreateColumnsGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28, GridUnitType.Star) });
        return grid;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _addButton.IsEnabled = _running && !_busy;
    }

    private async Task ReloadAsync()
    {
        if (!_running) return;

        // 加载期间显示遮罩（查询很快结束时遮罩不会出现）
        ShowLoading();
        try
        {
            // 三个查询并发执行（各启动一个 psql.exe），不必一个等一个
            var dbTask = _service.GetDatabasesAsync(_installed.InstallPath);
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var mapTask = _service.GetUserDatabaseAccessMapAsync(_installed.InstallPath);
            await Task.WhenAll(dbTask, usersTask, mapTask);

            var dbResult = await dbTask;
            if (!dbResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), dbResult.Error), false);
                return;
            }
            var usersResult = await usersTask;
            var users = usersResult.Ok ? usersResult.Users : new List<PostgreSqlUserInfo>();
            var mapResult = await mapTask;
            var map = mapResult.Ok ? mapResult.Map : new Dictionary<string, HashSet<string>>();

            var rows = new List<DatabaseRowData>();
            foreach (var db in dbResult.Databases)
            {
                var assigned = users
                    .Where(u => u.IsSuperuser ||
                                (map.TryGetValue(u.User, out var set) &&
                                 set.Contains(db.Name)))
                    .Select(u => u.DisplayName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                rows.Add(new DatabaseRowData
                {
                    Info = db,
                    AssignedUsersText = assigned.Count == 0
                        ? LocalizationService.Tr("PostgreSql.Databases.NoUsers")
                        : string.Join("、", assigned)
                });
            }

            _listPanel.Children.Clear();
            if (rows.Count == 0)
            {
                _emptyText.Visibility = Visibility.Visible;
                return;
            }
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var row in rows) _listPanel.Children.Add(BuildRow(row));
        }
        finally
        {
            HideLoading();
        }
    }

    private UIElement BuildRow(DatabaseRowData data)
    {
        var grid = CreateColumnsGrid();
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        TextBlock Cell(string text, int column, bool wrap = false)
        {
            var block = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(text) ? "-" : text,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
            };
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
            return block;
        }

        Cell(data.Info.Name, 0);
        Cell(data.Info.Encoding, 1);
        Cell(data.Info.Owner, 2);
        Cell(data.AssignedUsersText, 3, wrap: true);

        var border = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 9, 8, 9)
        };
        border.Child = grid;

        var flyout = new MenuFlyout();
        var assign = new MenuFlyoutItem { Text = LocalizationService.Tr("MySql.Databases.Menu.AssignUsers") };
        assign.Click += async (_, _) => await ShowAssignUsersDialogAsync(data.Info.Name);
        flyout.Items.Add(assign);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("PostgreSql.Databases.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteDatabaseAsync(data.Info.Name);
        flyout.Items.Add(delete);
        border.ContextFlyout = flyout;
        return border;
    }

    private static ComboBox CreateFixedCombo(string current, params string[] options)
    {
        var list = new List<string>();
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(option)) continue;
            if (!list.Any(x => x.Equals(option, StringComparison.OrdinalIgnoreCase))) list.Add(option);
        }
        if (!string.IsNullOrWhiteSpace(current) &&
            !list.Any(x => x.Equals(current, StringComparison.OrdinalIgnoreCase)))
            list.Add(current);
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = list };
        combo.SelectedItem = list.FirstOrDefault(x => x.Equals(current, StringComparison.OrdinalIgnoreCase))
                             ?? list.FirstOrDefault();
        return combo;
    }

    private static TextBlock CreateDialogError() => new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
        Visibility = Visibility.Collapsed
    };

    private static void ShowDialogError(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    private static async Task RunDialogAsync(ContentDialog dialog)
    {
        try { await dialog.ShowAsync(); } catch { /* 忽略 */ }
    }

    private async Task ShowAddDatabaseDialogAsync()
    {
        if (!_running || _busy || _dialogOpen) return;
        var nameBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Databases.NamePlaceholder") };
        var encodingCombo = CreateFixedCombo("UTF8", "UTF8", "GBK", "LATIN1");
        var error = CreateDialogError();

        StackPanel Field(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            return stack;
        }

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(Field("MySql.Databases.Field.Name", nameBox));
        panel.Children.Add(Field("PostgreSql.Databases.Field.Encoding", encodingCombo));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr("PostgreSql.Databases.AddDialog.Title"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("PostgreSql.Databases.Add"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var created = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            error.Visibility = Visibility.Collapsed;
            var name = nameBox.Text.Trim();
            if (name.Length == 0)
            {
                ShowDialogError(error, LocalizationService.Tr("MySql.Databases.NameRequired"));
                return;
            }
            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var encoding = encodingCombo.SelectedItem as string ?? "UTF8";
                var result = await _service.CreateDatabaseAsync(_installed.InstallPath, name, encoding);
                if (!result.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error));
                    return;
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

        if (created)
        {
            MySqlWindowHelpers.SetStatus(_status,
                LocalizationService.Tr("PostgreSql.Databases.Created"), true);
            await ReloadAsync();
        }
    }

    private async Task ShowAssignUsersDialogAsync(string dbName)
    {
        if (!_running || _busy || _dialogOpen) return;

        // 弹窗打开前要先读取数据（用户列表 + 访问映射并发读取），期间显示遮罩，避免点了菜单没有反应
        (bool Ok, List<PostgreSqlUserInfo> Users, string Error) usersResult;
        (bool Ok, Dictionary<string, HashSet<string>> Map, string Error) mapResult;
        ShowLoading();
        try
        {
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var mapTask = _service.GetUserDatabaseAccessMapAsync(_installed.InstallPath);
            await Task.WhenAll(usersTask, mapTask);
            usersResult = await usersTask;
            mapResult = await mapTask;
        }
        finally
        {
            HideLoading();
        }

        if (!usersResult.Ok)
        {
            MySqlWindowHelpers.SetStatus(_status,
                string.Format(LocalizationService.Tr("MySql.OperationFailed"), usersResult.Error), false);
            return;
        }
        if (!mapResult.Ok)
        {
            MySqlWindowHelpers.SetStatus(_status,
                string.Format(LocalizationService.Tr("MySql.OperationFailed"), mapResult.Error), false);
            return;
        }
        var users = usersResult.Users;
        if (users.Count == 0)
        {
            var emptyDialog = new ContentDialog
            {
                XamlRoot = BodyRoot.XamlRoot,
                Title = string.Format(LocalizationService.Tr("MySql.Databases.AssignDialog.Title"), dbName),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("MySql.Databases.NoAssignableUsers"),
                    TextWrapping = TextWrapping.Wrap
                },
                CloseButtonText = LocalizationService.Tr("Common.Close")
            };
            _dialogOpen = true;
            try { await RunDialogAsync(emptyDialog); }
            finally { _dialogOpen = false; }
            return;
        }

        var states = new List<(PostgreSqlUserInfo User, HashSet<string> Current, CheckBox Check)>();
        var checkPanel = new StackPanel { Spacing = 2 };
        foreach (var user in users)
        {
            var current = mapResult.Map.TryGetValue(user.User, out var set)
                ? new HashSet<string>(set, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assigned = user.IsSuperuser || current.Contains(dbName);
            var content = user.IsSuperuser
                ? $"{user.DisplayName} {LocalizationService.Tr("MySql.Databases.UserGlobalNote")}"
                : user.DisplayName;
            var check = new CheckBox
            {
                Content = content,
                IsChecked = assigned,
                IsEnabled = !user.IsSuperuser
            };
            states.Add((user, current, check));
            checkPanel.Children.Add(check);
        }

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        panel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Databases.AssignDialog.Hint")));
        panel.Children.Add(new ScrollViewer
        {
            Content = checkPanel,
            MaxHeight = 260,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("MySql.Databases.AssignDialog.Title"), dbName),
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
            error.Visibility = Visibility.Collapsed;
            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var errors = new List<string>();
                foreach (var (user, current, check) in states)
                {
                    if (user.IsSuperuser) continue;
                    var shouldAssign = check.IsChecked == true;
                    var wasAssigned = current.Contains(dbName);
                    if (shouldAssign == wasAssigned) continue;
                    var selected = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
                    if (shouldAssign) selected.Add(dbName);
                    else selected.Remove(dbName);
                    var result = await _service.UpdateUserDatabaseAccessAsync(
                        _installed.InstallPath, user.User, selected);
                    if (!result.Ok) errors.Add($"{user.DisplayName}: {result.Error}");
                }
                if (errors.Count > 0)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), string.Join("\n", errors)));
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

        if (saved)
        {
            MySqlWindowHelpers.SetStatus(_status,
                LocalizationService.Tr("MySql.Databases.Assigned"), true);
            await ReloadAsync();
        }
    }

    private async Task DeleteDatabaseAsync(string db)
    {
        if (!_running || _busy || _dialogOpen) return;
        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("PostgreSql.Databases.DeleteConfirmTitle"),
            string.Format(LocalizationService.Tr("MySql.Databases.DeleteConfirm"), db),
            LocalizationService.Tr("PostgreSql.Databases.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        SetBusy(true);
        try
        {
            var result = await _service.DropDatabaseAsync(_installed.InstallPath, db);
            if (result.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.Databases.Deleted"), db), true);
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
        await ReloadAsync();
    }
}

/// <summary>PostgreSQL 用户管理（列表 + 右键菜单 + 弹窗）</summary>
public sealed class PostgreSqlUsersWindow : ToolWindowBase
{
    private sealed class UserRowData
    {
        public required PostgreSqlUserInfo Info;
        public required string PasswordText;
        public required string DatabaseAccessText;
    }

    private const string PasswordMask = "******";
    private readonly InstalledPostgreSql _installed;
    private readonly Action? _onChanged;
    private readonly bool _running;
    private readonly PostgreSqlService _service = PostgreSqlService.Instance;
    private readonly Button _addButton;
    private readonly TextBlock _status;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private readonly Grid _headerGrid;
    private bool _busy;
    private bool _dialogOpen;

    public PostgreSqlUsersWindow(InstalledPostgreSql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("PostgreSql.Users.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 920, 620)
    {
        _installed = installed;
        _onChanged = onChanged;
        _running = _service.IsRunning(installed.InstallPath);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("PostgreSql.Users.Add") }
                }
            },
            IsEnabled = _running
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentStyle))
            _addButton.Style = accentStyle as Style;
        _addButton.Click += async (_, _) => await ShowAddUserDialogAsync();
        BodyRoot.Children.Add(_addButton);

        _status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_status, 1);
        BodyRoot.Children.Add(_status);

        _headerGrid = CreateColumnsGrid();
        _headerGrid.Margin = new Thickness(8, 12, 20, 4);
        var headerKeys = new[]
        {
            "MySql.Users.Column.User",
            "MySql.Users.Column.Password",
            "MySql.Users.Column.Databases",
            "PostgreSql.Users.Column.Login",
            "PostgreSql.Users.Column.Role"
        };
        for (var i = 0; i < headerKeys.Length; i++)
        {
            var text = new TextBlock
            {
                Text = LocalizationService.Tr(headerKeys[i]),
                FontSize = 12,
                Opacity = 0.75,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(text, i);
            _headerGrid.Children.Add(text);
        }
        Grid.SetRow(_headerGrid, 2);
        BodyRoot.Children.Add(_headerGrid);

        _listPanel = new StackPanel { Spacing = 4 };
        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("PostgreSql.Users.EmptyList"),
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
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("PostgreSql.NotRunning"), false);
        else
        {
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("PostgreSql.Users.ContextHint"), null);
            _ = ReloadAsync();
        }
    }

    private static Grid CreateColumnsGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        return grid;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _addButton.IsEnabled = _running && !_busy;
    }

    private static string RoleText(PostgreSqlUserInfo user)
    {
        if (user.IsSuperuser) return LocalizationService.Tr("PostgreSql.Users.Role.Superuser");
        return user.CanCreateDb
            ? LocalizationService.Tr("PostgreSql.Users.Role.CreateDb")
            : LocalizationService.Tr("PostgreSql.Users.Role.Normal");
    }

    private static string LoginText(PostgreSqlUserInfo user) =>
        LocalizationService.Tr(user.CanLogin
            ? "PostgreSql.Users.Login.Allowed"
            : "PostgreSql.Users.Login.Forbidden");

    private async Task ReloadAsync()
    {
        if (!_running) return;

        // 加载期间显示遮罩（查询很快结束时遮罩不会出现）
        ShowLoading();
        try
        {
            // 用户列表与“用户 -> 可访问数据库”映射并发读取（各启动一个 psql.exe）
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var mapTask = _service.GetUserDatabaseAccessMapAsync(_installed.InstallPath);
            await Task.WhenAll(usersTask, mapTask);

            var usersResult = await usersTask;
            if (!usersResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), usersResult.Error), false);
                return;
            }
            var mapResult = await mapTask;
            var map = mapResult.Ok ? mapResult.Map : new Dictionary<string, HashSet<string>>();

            var rows = new List<UserRowData>();
            foreach (var user in usersResult.Users)
            {
                string dbText;
                if (user.IsSuperuser) dbText = LocalizationService.Tr("MySql.Users.AllDatabases");
                else if (map.TryGetValue(user.User, out var set) && set.Count > 0)
                    dbText = string.Join("、", set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                else dbText = LocalizationService.Tr("MySql.Users.NoDatabaseAccess");

                rows.Add(new UserRowData
                {
                    Info = user,
                    PasswordText = _service.GetStoredUserPassword(_installed.InstallPath, user.User) ?? PasswordMask,
                    DatabaseAccessText = dbText
                });
            }

            _listPanel.Children.Clear();
            if (rows.Count == 0)
            {
                _emptyText.Visibility = Visibility.Visible;
                return;
            }
            _emptyText.Visibility = Visibility.Collapsed;
            foreach (var row in rows) _listPanel.Children.Add(BuildRow(row));
        }
        finally
        {
            HideLoading();
        }
    }

    private UIElement BuildRow(UserRowData data)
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
        Cell(data.DatabaseAccessText, 2, wrap: true);
        Cell(LoginText(data.Info), 3);
        Cell(RoleText(data.Info), 4);

        var border = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 9, 8, 9)
        };
        border.Child = grid;
        border.ContextFlyout = BuildMenu(data);
        return border;
    }

    private MenuFlyout BuildMenu(UserRowData data)
    {
        var flyout = new MenuFlyout();
        var copyUser = new MenuFlyoutItem { Text = LocalizationService.Tr("MySql.Users.Menu.CopyUsername") };
        copyUser.Click += (_, _) => CopyToClipboard(data.Info.User);
        flyout.Items.Add(copyUser);
        var copyPwd = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Users.Menu.CopyPassword"),
            IsEnabled = data.PasswordText != PasswordMask
        };
        copyPwd.Click += (_, _) => CopyToClipboard(data.PasswordText);
        flyout.Items.Add(copyPwd);
        flyout.Items.Add(new MenuFlyoutSeparator());

        var changePwd = new MenuFlyoutItem { Text = LocalizationService.Tr("MySql.Users.Menu.ChangePassword") };
        changePwd.Click += async (_, _) => await ShowChangePasswordDialogAsync(data.Info);
        flyout.Items.Add(changePwd);

        var changeDbs = new MenuFlyoutItem { Text = LocalizationService.Tr("MySql.Users.Menu.ChangeDatabases") };
        changeDbs.Click += async (_, _) => await ShowChangeDatabasesDialogAsync(data.Info);
        flyout.Items.Add(changeDbs);

        var toggleLogin = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(data.Info.CanLogin
                ? "PostgreSql.Users.Menu.ForbidLogin"
                : "PostgreSql.Users.Menu.AllowLogin")
        };
        toggleLogin.Click += async (_, _) => await ToggleLoginAsync(data.Info);
        flyout.Items.Add(toggleLogin);

        var changeRole = new MenuFlyoutItem { Text = LocalizationService.Tr("PostgreSql.Users.Menu.ChangeRole") };
        changeRole.Click += async (_, _) => await ShowChangeRoleDialogAsync(data.Info);
        flyout.Items.Add(changeRole);

        flyout.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("MySql.Users.Menu.Delete") };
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
        catch { /* 忽略 */ }
    }

    private async Task ToggleLoginAsync(PostgreSqlUserInfo user)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var result = await _service.SetUserCanLoginAsync(
                _installed.InstallPath, user.User, !user.CanLogin);
            if (!result.Ok)
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
        }
        finally { SetBusy(false); }
        await ReloadAsync();
    }

    private static ComboBox CreateFixedCombo(string current, params string[] options)
    {
        var list = options.ToList();
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = list };
        combo.SelectedItem = list.FirstOrDefault(x => x.Equals(current, StringComparison.OrdinalIgnoreCase))
                             ?? list.FirstOrDefault();
        return combo;
    }

    private static TextBlock CreateDialogError() => new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
        Visibility = Visibility.Collapsed
    };

    private static void ShowDialogError(TextBlock error, string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
    }

    private static async Task RunDialogAsync(ContentDialog dialog)
    {
        try { await dialog.ShowAsync(); } catch { /* 忽略 */ }
    }

    private async Task<List<string>> LoadDatabaseNamesAsync()
    {
        var result = await _service.GetDatabasesAsync(_installed.InstallPath);
        return result.Ok ? result.Databases.Select(d => d.Name).ToList() : new List<string>();
    }

    private async Task ShowAddUserDialogAsync()
    {
        if (!_running || _busy || _dialogOpen) return;

        // 弹窗打开前要先读取数据库列表，期间显示遮罩，避免点了按钮没有反应
        List<string> databases;
        ShowLoading();
        try
        {
            databases = await LoadDatabaseNamesAsync();
        }
        finally
        {
            HideLoading();
        }
        var dbChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

        var userBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.UsernamePlaceholder") };
        var pwdBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.PasswordPlaceholder") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.ConfirmPasswordPlaceholder") };
        var loginCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                LocalizationService.Tr("PostgreSql.Users.Login.Allowed"),
                LocalizationService.Tr("PostgreSql.Users.Login.Forbidden")
            },
            SelectedIndex = 0
        };
        var roleCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                LocalizationService.Tr("PostgreSql.Users.Role.Normal"),
                LocalizationService.Tr("PostgreSql.Users.Role.CreateDb"),
                LocalizationService.Tr("PostgreSql.Users.Role.Superuser")
            },
            SelectedIndex = 0
        };

        var dbPanel = new StackPanel { Spacing = 2 };
        if (databases.Count == 0)
            dbPanel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.NoDatabasesToAssign")));
        else
        {
            foreach (var db in databases)
            {
                var check = new CheckBox { Content = db };
                dbChecks[db] = check;
                dbPanel.Children.Add(check);
            }
        }

        StackPanel Field(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            return stack;
        }

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(Field("MySql.Users.Field.Username", userBox));
        panel.Children.Add(Field("MySql.Users.Field.Password", pwdBox));
        panel.Children.Add(Field("MySql.Users.Field.ConfirmPassword", confirmBox));
        panel.Children.Add(Field("PostgreSql.Users.Field.Login", loginCombo));
        panel.Children.Add(Field("PostgreSql.Users.Field.Role", roleCombo));
        panel.Children.Add(Field("MySql.Users.Field.Databases", new ScrollViewer
        {
            Content = dbPanel,
            MaxHeight = 130,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        }));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr("PostgreSql.Users.AddDialog.Title"),
            Content = new ScrollViewer
            {
                MaxHeight = 500,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = panel
            },
            PrimaryButtonText = LocalizationService.Tr("PostgreSql.Users.Add"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        var created = false;
        var submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            args.Cancel = true;
            if (submitting) return;
            error.Visibility = Visibility.Collapsed;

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
                var canLogin = loginCombo.SelectedIndex == 0;
                var privilege = roleCombo.SelectedIndex switch
                {
                    2 => PostgreSqlRolePrivilege.Superuser,
                    1 => PostgreSqlRolePrivilege.CreateDb,
                    _ => PostgreSqlRolePrivilege.Normal
                };
                var result = await _service.CreateUserAsync(
                    _installed.InstallPath, user, password, canLogin, privilege);
                if (!result.Ok)
                {
                    ShowDialogError(error,
                        string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error));
                    return;
                }

                if (privilege != PostgreSqlRolePrivilege.Superuser)
                {
                    var selected = dbChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                    if (selected.Count > 0)
                    {
                        var grant = await _service.UpdateUserDatabaseAccessAsync(
                            _installed.InstallPath, user, selected);
                        if (!grant.Ok)
                        {
                            created = true;
                            sender.Hide();
                            MySqlWindowHelpers.SetStatus(_status,
                                string.Format(LocalizationService.Tr("MySql.OperationFailed"), grant.Error), false);
                            return;
                        }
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
        if (created) await ReloadAsync();
    }

    private async Task ShowChangePasswordDialogAsync(PostgreSqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;
        var pwdBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.NewPasswordPlaceholder") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Users.ConfirmPasswordPlaceholder") };
        var error = CreateDialogError();
        StackPanel Field(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            return stack;
        }
        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(Field("MySql.Users.Field.NewPassword", pwdBox));
        panel.Children.Add(Field("MySql.Users.Field.ConfirmPassword", confirmBox));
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
            error.Visibility = Visibility.Collapsed;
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
                    _installed.InstallPath, user.User, newPassword);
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
        if (changed) await ReloadAsync();
    }

    private async Task ShowChangeDatabasesDialogAsync(PostgreSqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;
        if (user.IsSuperuser)
        {
            var note = new ContentDialog
            {
                XamlRoot = BodyRoot.XamlRoot,
                Title = string.Format(LocalizationService.Tr("MySql.Users.ChangeDatabases.Title"), user.DisplayName),
                Content = new TextBlock
                {
                    Text = LocalizationService.Tr("PostgreSql.Users.SuperuserNote"),
                    TextWrapping = TextWrapping.Wrap
                },
                CloseButtonText = LocalizationService.Tr("Common.Close")
            };
            _dialogOpen = true;
            try { await RunDialogAsync(note); }
            finally { _dialogOpen = false; }
            return;
        }

        // 弹窗打开前要先读取访问映射，期间显示遮罩，避免点了菜单没有反应
        (bool Ok, Dictionary<string, HashSet<string>> Map, string Error) mapResult;
        ShowLoading();
        try
        {
            mapResult = await _service.GetUserDatabaseAccessMapAsync(_installed.InstallPath);
        }
        finally
        {
            HideLoading();
        }
        if (!mapResult.Ok)
        {
            MySqlWindowHelpers.SetStatus(_status,
                string.Format(LocalizationService.Tr("MySql.OperationFailed"), mapResult.Error), false);
            return;
        }
        var currentSet = mapResult.Map.TryGetValue(user.User, out var s)
            ? s : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var databases = await LoadDatabaseNamesAsync();
        var checks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var checkPanel = new StackPanel { Spacing = 2 };
        if (databases.Count == 0)
            checkPanel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Users.NoDatabasesToAssign")));
        else
        {
            foreach (var db in databases)
            {
                var check = new CheckBox { Content = db, IsChecked = currentSet.Contains(db) };
                checks[db] = check;
                checkPanel.Children.Add(check);
            }
        }

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 8, MinWidth = 380 };
        panel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("PostgreSql.Users.DatabaseAccessHint")));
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
            error.Visibility = Visibility.Collapsed;
            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var chosen = checks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var result = await _service.UpdateUserDatabaseAccessAsync(
                    _installed.InstallPath, user.User, chosen);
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
        if (saved) await ReloadAsync();
    }

    private async Task ShowChangeRoleDialogAsync(PostgreSqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;
        var roleCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                LocalizationService.Tr("PostgreSql.Users.Role.Normal"),
                LocalizationService.Tr("PostgreSql.Users.Role.CreateDb"),
                LocalizationService.Tr("PostgreSql.Users.Role.Superuser")
            }
        };
        roleCombo.SelectedIndex = user.IsSuperuser ? 2 : user.CanCreateDb ? 1 : 0;
        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("PostgreSql.Users.Field.Role")));
        panel.Children.Add(roleCombo);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("PostgreSql.Users.ChangeRole.Title"), user.DisplayName),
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
            error.Visibility = Visibility.Collapsed;
            submitting = true;
            sender.IsPrimaryButtonEnabled = false;
            try
            {
                var privilege = roleCombo.SelectedIndex switch
                {
                    2 => PostgreSqlRolePrivilege.Superuser,
                    1 => PostgreSqlRolePrivilege.CreateDb,
                    _ => PostgreSqlRolePrivilege.Normal
                };
                var result = await _service.ChangeUserPrivilegeAsync(
                    _installed.InstallPath, user.User, privilege);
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
        if (saved) await ReloadAsync();
    }

    private async Task DeleteUserAsync(PostgreSqlUserInfo user)
    {
        if (!_running || _busy || _dialogOpen) return;
        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("MySql.Users.DeleteConfirmTitle"),
            string.Format(LocalizationService.Tr("MySql.Users.DeleteConfirm"), user.DisplayName),
            LocalizationService.Tr("PostgreSql.Users.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        SetBusy(true);
        try
        {
            var result = await _service.DropUserAsync(_installed.InstallPath, user.User);
            if (!result.Ok)
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), result.Error), false);
        }
        finally { SetBusy(false); }
        await ReloadAsync();
    }
}
