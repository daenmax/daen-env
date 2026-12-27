using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// MySQL 数据库管理子窗口（列表 + 右键菜单 + 弹窗形式）：
/// - 列表展示：数据库名、字符集、已分配用户（多个用“、”隔开）；
/// - 默认 4 个系统数据库（mysql / information_schema / performance_schema / sys）不展示；
/// - 列表上方“添加数据库”打开弹窗；右键某行可“分配用户”或“删除数据库”。
/// </summary>
public sealed class MySqlDatabasesWindow : ToolWindowBase
{
    private sealed class DatabaseRowData
    {
        public required MySqlDatabaseInfo Info;
        public required string AssignedUsersText;
    }

    private readonly InstalledMySql _installed;
    private readonly bool _running;
    private readonly MySqlService _service = MySqlService.Instance;
    private readonly Button _addButton;
    private readonly TextBlock _status;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private bool _busy;
    private bool _dialogOpen;

    public MySqlDatabasesWindow(InstalledMySql installed)
        : base(string.Format(LocalizationService.Tr("MySql.Databases.Title"), installed.Version),
            IconHelper.IconMySqlResource, 920, 620)
    {
        _installed = installed;
        _running = _service.IsRunning(installed.InstallPath);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 工具栏
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 状态/提示
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 表头
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 列表

        _addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("MySql.Databases.Add") }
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

        // 表头：数据库名 | 字符集 | 已分配用户
        var header = CreateColumnsGrid();
        header.Margin = new Thickness(8, 12, 20, 4);
        var headerNames = new[]
        {
            "MySql.Databases.Column.Name",
            "MySql.Databases.Column.Charset",
            "MySql.Databases.Column.Collation",
            "MySql.Databases.Column.Users"
        };
        for (var i = 0; i < headerNames.Length; i++)
        {
            var text = new TextBlock
            {
                Text = LocalizationService.Tr(headerNames[i]),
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
            Text = LocalizationService.Tr("MySql.Databases.EmptyList"),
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
        }
        else
        {
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Databases.ContextHint"), null);
            _ = ReloadAsync();
        }
    }

    private static Grid CreateColumnsGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26, GridUnitType.Star) });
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
            // 三个查询并发执行（各启动一个 mysql.exe），不必一个等一个
            var detailsTask = _service.GetDatabaseDetailsAsync(_installed.InstallPath);
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var grantsTask = _service.GetAllUserGrantsAsync(_installed.InstallPath);
            await Task.WhenAll(detailsTask, usersTask, grantsTask);

            var detailsResult = await detailsTask;
            if (!detailsResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), detailsResult.Error), false);
                return;
            }

            var usersResult = await usersTask;
            var grantsResult = await grantsTask;
            // 授权读取失败时不中断列表，只提示；“已分配用户”列会按无授权显示
            if (!grantsResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), grantsResult.Error), false);
            }
            var grantsMap = grantsResult.Grants;

            // 所有用户的授权已经一次性读出（grantsMap），这里直接按 user@host 取，不再逐个查询
            var userGrants = new List<(MySqlUserInfo User, MySqlUserGrants Grants)>();
            if (usersResult.Ok)
            {
                foreach (var user in usersResult.Users.Where(u => !MySqlService.IsHiddenDefaultUser(u)))
                {
                    var grants = grantsMap.TryGetValue(
                        MySqlService.UserMetaKey(user.User, user.Host), out var found)
                        ? found
                        : new MySqlUserGrants();
                    userGrants.Add((user, grants));
                }
            }

            var rows = new List<DatabaseRowData>();
            // 默认 4 个系统数据库不展示
            foreach (var info in detailsResult.Databases.Where(db => !MySqlService.IsProtectedDatabase(db.Name)))
            {
                var assigned = userGrants
                    .Where(ug => ug.Grants.HasGlobal ||
                                 ug.Grants.Databases.Contains(info.Name))
                    .Select(ug => ug.User.DisplayName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var usersText = assigned.Count == 0
                    ? LocalizationService.Tr("MySql.Databases.NoUsers")
                    : string.Join("、", assigned);

                rows.Add(new DatabaseRowData
                {
                    Info = info,
                    AssignedUsersText = usersText
                });
            }

            RenderRows(rows);
        }
        finally
        {
            HideLoading();
        }
    }

    private void RenderRows(List<DatabaseRowData> rows)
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
            _listPanel.Children.Add(BuildDatabaseRow(data));
        }
    }

    private UIElement BuildDatabaseRow(DatabaseRowData data)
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

        Cell(data.Info.Name, 0);
        Cell(data.Info.Charset, 1);
        Cell(data.Info.Collation, 2);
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
        var assignItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Databases.Menu.AssignUsers")
        };
        assignItem.Click += async (_, _) => await ShowAssignUsersDialogAsync(data.Info.Name);
        flyout.Items.Add(assignItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var deleteItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("MySql.Databases.Menu.Delete")
        };
        deleteItem.Click += async (_, _) => await DeleteDatabaseAsync(data.Info.Name);
        flyout.Items.Add(deleteItem);
        border.ContextFlyout = flyout;

        return border;
    }

    private static ComboBox CreateFixedCombo(string current, params string[] options)
    {
        var list = new List<string>();
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(option)) continue;
            if (!list.Any(x => x.Equals(option, StringComparison.OrdinalIgnoreCase)))
                list.Add(option);
        }
        if (!string.IsNullOrWhiteSpace(current) &&
            !list.Any(x => x.Equals(current, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(current);
        }

        var combo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = list
        };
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

        var nameBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("MySql.Databases.NamePlaceholder")
        };
        var charsetCombo = CreateFixedCombo(MySqlService.GetRecommendedCharset(_installed.Version),
            MySqlService.GetRecommendedCharset(_installed.Version), "utf8mb4", "utf8mb3", "gbk", "latin1");
        var collationOptions = MySqlService.GetCollationOptions(_installed.Version);
        var recommendedCollation = MySqlService.GetRecommendedCollation(_installed.Version);
        var collationCombo = CreateFixedCombo(recommendedCollation, collationOptions);

        StackPanel Field(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            return stack;
        }

        var error = CreateDialogError();
        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        panel.Children.Add(Field("MySql.Databases.Field.Name", nameBox));
        panel.Children.Add(Field("MySql.Databases.Field.Charset", charsetCombo));
        panel.Children.Add(Field("MySql.Databases.Field.Collation", collationCombo));
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr("MySql.Databases.AddDialog.Title"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("MySql.Databases.Add"),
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
                var charset = charsetCombo.SelectedItem as string;
                var collation = collationCombo.SelectedItem as string;
                var result = await _service.CreateDatabaseAsync(
                    _installed.InstallPath, name, charset, collation);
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
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Databases.Created"), true);
            await ReloadAsync();
        }
    }

    private async Task ShowAssignUsersDialogAsync(string dbName)
    {
        if (!_running || _busy || _dialogOpen) return;

        // 弹窗打开前要先读取数据，期间显示遮罩，避免点了菜单没有反应
        List<MySqlUserInfo> visibleUsers;
        List<(MySqlUserInfo User, MySqlUserGrants Grants, CheckBox Check)> userStates;
        var checkPanel = new StackPanel { Spacing = 2 };
        ShowLoading();
        try
        {
            var usersTask = _service.GetUsersAsync(_installed.InstallPath);
            var grantsTask = _service.GetAllUserGrantsAsync(_installed.InstallPath);
            await Task.WhenAll(usersTask, grantsTask);

            var usersResult = await usersTask;
            if (!usersResult.Ok)
            {
                MySqlWindowHelpers.SetStatus(_status,
                    string.Format(LocalizationService.Tr("MySql.OperationFailed"), usersResult.Error), false);
                return;
            }

            visibleUsers = usersResult.Users
                .Where(u => !MySqlService.IsHiddenDefaultUser(u))
                .ToList();

            // 授权来自一次性读取的 grantsMap，不再为每个用户各查一次
            var grantsMap = (await grantsTask).Grants;
            userStates = new List<(MySqlUserInfo User, MySqlUserGrants Grants, CheckBox Check)>();
            foreach (var user in visibleUsers)
            {
                var grants = grantsMap.TryGetValue(
                    MySqlService.UserMetaKey(user.User, user.Host), out var found)
                    ? found
                    : new MySqlUserGrants();
                var isGlobal = grants.HasGlobal;
                var alreadyAssigned = isGlobal || grants.Databases.Contains(dbName);

                var content = isGlobal
                    ? $"{user.DisplayName} {LocalizationService.Tr("MySql.Databases.UserGlobalNote")}"
                    : user.DisplayName;
                var check = new CheckBox
                {
                    Content = content,
                    IsChecked = alreadyAssigned,
                    IsEnabled = !isGlobal
                };
                userStates.Add((user, grants, check));
                checkPanel.Children.Add(check);
            }
        }
        finally
        {
            HideLoading();
        }

        if (visibleUsers.Count == 0)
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
                foreach (var (user, grants, check) in userStates)
                {
                    if (grants.HasGlobal) continue;
                    var shouldAssign = check.IsChecked == true;
                    var wasAssigned = grants.Databases.Contains(dbName);
                    if (shouldAssign == wasAssigned) continue;

                    var selected = new HashSet<string>(grants.Databases, StringComparer.OrdinalIgnoreCase);
                    if (shouldAssign) selected.Add(dbName);
                    else selected.Remove(dbName);

                    var result = await _service.UpdateUserDatabaseAccessAsync(
                        _installed.InstallPath, user.User, user.Host, selected);
                    if (!result.Ok)
                        errors.Add($"{user.DisplayName}: {result.Error}");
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
            MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Databases.Assigned"), true);
            await ReloadAsync();
        }
    }

    private async Task DeleteDatabaseAsync(string db)
    {
        if (!_running || _busy || _dialogOpen) return;

        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("MySql.Databases.DeleteConfirmTitle"),
            string.Format(LocalizationService.Tr("MySql.Databases.DeleteConfirm"), db),
            LocalizationService.Tr("MySql.Databases.Menu.Delete"),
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
