using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 文件服务器用户管理窗口（FTP / WebDAV 共用）：
/// - 用户列表展示 用户名 / 密码 / 根目录 / 权限 / 状态；
/// - 支持添加用户、编辑（用户名、密码、根目录、读写权限、启用状态）、单独修改密码、删除；
/// - 支持行右键菜单与工具栏按钮两种操作方式；
/// - 至少保留一个启用的用户账号，防止全部禁用/删除后无法登录。
/// </summary>
public sealed class FileServerUsersWindow : ToolWindowBase
{
    private readonly IFileServerService _service;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private readonly TextBlock _status;
    private readonly Button _editButton;
    private readonly Button _passwordButton;
    private readonly Button _deleteButton;

    private string? _selectedUsername;

    public FileServerUsersWindow(IFileServerService service)
        : base(string.Format(LocalizationService.Tr("FileServer.Users.Title"), service.ProtocolName),
            service.IconResource, 920, 580)
    {
        _service = service;
        _service.ConfigChanged += OnConfigChanged;

        _status = FileServerWindowHelpers.Hint("");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(6, 0, 0, 0);
        _status.Visibility = Visibility.Collapsed;

        // ===== 顶部工具栏 =====
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12)
        };
        var addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("FileServer.Users.Add") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            addButton.Style = accent as Style;
        addButton.Click += (_, _) => _ = ShowUserDialogAsync(null);

        _editButton = new Button { Content = LocalizationService.Tr("FileServer.Users.Edit") };
        _editButton.Click += (_, _) =>
        {
            var user = FindSelected();
            if (user != null) _ = ShowUserDialogAsync(user);
        };

        _passwordButton = new Button { Content = LocalizationService.Tr("FileServer.Users.ChangePassword") };
        _passwordButton.Click += (_, _) =>
        {
            var user = FindSelected();
            if (user != null) _ = ShowPasswordDialogAsync(user);
        };

        _deleteButton = new Button { Content = LocalizationService.Tr("FileServer.Users.Delete") };
        _deleteButton.Click += (_, _) =>
        {
            var user = FindSelected();
            if (user != null) _ = DeleteUserAsync(user);
        };

        toolbar.Children.Add(addButton);
        toolbar.Children.Add(_editButton);
        toolbar.Children.Add(_passwordButton);
        toolbar.Children.Add(_deleteButton);
        toolbar.Children.Add(_status);

        // ===== 列表 =====
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"]
        };
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        cardGrid.Children.Add(BuildHeaderRow());

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("FileServer.Users.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 32, 0, 0)
        };
        _listPanel = new StackPanel { Spacing = 4 };
        var listContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);
        var scroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Grid.SetRow(scroller, 1);
        cardGrid.Children.Add(scroller);
        card.Child = cardGrid;

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.Children.Add(toolbar);
        Grid.SetRow(card, 1);
        BodyRoot.Children.Add(card);

        Closed += (_, _) => _service.ConfigChanged -= OnConfigChanged;
        RefreshList();
    }

    private static Grid BuildHeaderRow()
    {
        var grid = CreateColumns();
        string[] keys =
        {
            "FileServer.Users.Col.Username",
            "FileServer.Users.Col.Password",
            "FileServer.Users.Col.Root",
            "FileServer.Users.Col.Permission",
            "FileServer.Users.Col.Status"
        };
        for (var i = 0; i < keys.Length; i++)
        {
            var text = new TextBlock
            {
                Text = LocalizationService.Tr(keys[i]),
                FontSize = 12,
                Opacity = 0.7,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            Grid.SetColumn(text, i);
            grid.Children.Add(text);
        }
        grid.Margin = new Thickness(10, 0, 10, 4);
        return grid;
    }

    private static Grid CreateColumns()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.7, GridUnitType.Star) });
        return grid;
    }

    private void OnConfigChanged()
    {
        App.RunOnUi(() =>
        {
            if (BodyRoot == null) return;
            RefreshList();
        });
    }

    private void RefreshList()
    {
        var users = _service.GetUsers();
        if (_selectedUsername != null &&
            !users.Any(u => u.Username.Equals(_selectedUsername, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedUsername = null;
        }

        _listPanel.Children.Clear();
        _emptyText.Visibility = users.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var user in users)
            _listPanel.Children.Add(BuildRow(user));

        UpdateToolbarState();
    }

    private UIElement BuildRow(FileServerUser user)
    {
        var selected = _selectedUsername != null &&
                       user.Username.Equals(_selectedUsername, StringComparison.OrdinalIgnoreCase);
        var transparent = new SolidColorBrush(Colors.Transparent);
        var row = new Border
        {
            Background = selected
                ? GetBrush("SubtleFillColorSecondaryBrush") ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7)
        };

        var grid = CreateColumns();
        var strings = new[]
        {
            user.Username,
            string.IsNullOrEmpty(user.Password) ? "-" : user.Password,
            FormatRootDisplay(user.RootDirectory),
            LocalizationService.Tr(user.CanWrite ? "FileServer.Users.Perm.ReadWrite" : "FileServer.Users.Perm.ReadOnly"),
            LocalizationService.Tr(user.Enabled ? "FileServer.Users.Status.Enabled" : "FileServer.Users.Status.Disabled")
        };
        for (var i = 0; i < strings.Length; i++)
        {
            var text = new TextBlock
            {
                Text = strings[i],
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = user.Enabled ? 1.0 : 0.55,
                FontWeight = i == 0 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
            };
            Grid.SetColumn(text, i);
            grid.Children.Add(text);
        }
        row.Child = grid;

        row.Tapped += (_, _) =>
        {
            _selectedUsername = user.Username;
            RefreshList();
        };

        // 右键菜单
        row.ContextFlyout = BuildRowMenu(user);

        return row;
    }

    /// <summary>把规范化后的根目录（/public）显示为 Windows 风格（\public，根目录为 \）</summary>
    private static string FormatRootDisplay(string? rootDirectory)
    {
        var text = (rootDirectory ?? "").Trim().Replace('\\', '/');
        if (!text.StartsWith('/')) text = "/" + text;
        var inner = text.Trim('/');
        return inner.Length == 0 ? "\\" : "\\" + inner.Replace('/', '\\');
    }

    private MenuFlyout BuildRowMenu(FileServerUser user)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => Select(user.Username);

        var copyUser = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.CopyUsername")
        };
        copyUser.Click += (_, _) => CopyToClipboard(user.Username);

        var copyPassword = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.CopyPassword"),
            IsEnabled = !string.IsNullOrEmpty(user.Password)
        };
        copyPassword.Click += (_, _) => CopyToClipboard(user.Password);

        var changePassword = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.ChangePassword")
        };
        changePassword.Click += (_, _) => _ = ShowPasswordDialogAsync(user);

        var editRoot = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.EditRoot")
        };
        editRoot.Click += (_, _) => _ = ShowRootDialogAsync(user);

        var editPermission = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.EditPermission")
        };
        editPermission.Click += (_, _) => _ = ShowPermissionDialogAsync(user);

        var toggleEnabled = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr(user.Enabled
                ? "FileServer.Users.Menu.Disable"
                : "FileServer.Users.Menu.Enable")
        };
        toggleEnabled.Click += (_, _) => _ = ToggleEnabledAsync(user);

        var editItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.Edit")
        };
        editItem.Click += (_, _) => _ = ShowUserDialogAsync(user);

        var deleteItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("FileServer.Users.Menu.Delete"),
            IsEnabled = !FileServerUtils.IsProtectedAdmin(user.Username)
        };
        deleteItem.Click += (_, _) => _ = DeleteUserAsync(user);

        menu.Items.Add(copyUser);
        menu.Items.Add(copyPassword);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(changePassword);
        menu.Items.Add(editRoot);
        menu.Items.Add(editPermission);
        menu.Items.Add(toggleEnabled);
        menu.Items.Add(editItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(deleteItem);
        return menu;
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

    private void Select(string username)
    {
        _selectedUsername = username;
        UpdateToolbarState();
    }

    private FileServerUser? FindSelected()
    {
        if (_selectedUsername == null) return null;
        return _service.GetUsers().FirstOrDefault(u =>
            u.Username.Equals(_selectedUsername, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateToolbarState()
    {
        var selected = FindSelected();
        var hasSelection = selected != null;
        var isProtectedAdmin = selected != null && FileServerUtils.IsProtectedAdmin(selected.Username);
        _editButton.IsEnabled = hasSelection;
        _passwordButton.IsEnabled = hasSelection;
        _deleteButton.IsEnabled = hasSelection && !isProtectedAdmin;
        ToolTipService.SetToolTip(_deleteButton,
            isProtectedAdmin ? LocalizationService.Tr("FileServer.Users.AdminProtected") : null);
    }

    private void SetStatus(string text, bool? success)
    {
        FileServerWindowHelpers.SetStatus(_status, text, success);
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private async Task ShowUserDialogAsync(FileServerUser? existing)
    {
        if (BodyRoot.XamlRoot == null) return;
        var isEdit = existing != null;
        var source = existing?.Clone() ?? new FileServerUser
        {
            RootDirectory = FileServerDefaults.DefaultUserRootDirectory,
            CanWrite = true,
            Enabled = true
        };

        var usernameBox = new TextBox { Text = source.Username };
        if (isEdit && FileServerUtils.IsProtectedAdmin(source.Username))
            usernameBox.IsEnabled = false; // 内置管理员不可改名
        var passwordBox = new TextBox { Text = source.Password };
        var rootBox = new TextBox
        {
            Text = FormatRootDisplay(source.RootDirectory),
            PlaceholderText = LocalizationService.Tr("FileServer.Users.Field.RootPlaceholder")
        };
        if (!isEdit)
        {
            // 添加用户：输入用户名时自动把根目录设为 \用户名；
            // 通过比对 lastAutoRoot 判断是否为用户手动修改，避免 WinUI TextChanged 异步触发误判。
            var rootEditedByUser = false;
            var lastAutoRoot = rootBox.Text;
            rootBox.TextChanged += (_, _) =>
            {
                if (!string.Equals(rootBox.Text, lastAutoRoot, StringComparison.Ordinal))
                    rootEditedByUser = true;
            };
            usernameBox.TextChanged += (_, _) =>
            {
                if (rootEditedByUser) return;
                var name = usernameBox.Text.Trim();
                lastAutoRoot = name.Length == 0 ? "\\" : "\\" + name;
                rootBox.Text = lastAutoRoot;
            };
        }
        var permissionCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var rwItem = new ComboBoxItem
        {
            Content = LocalizationService.Tr("FileServer.Users.Perm.ReadWrite"),
            Tag = "rw"
        };
        var roItem = new ComboBoxItem
        {
            Content = LocalizationService.Tr("FileServer.Users.Perm.ReadOnly"),
            Tag = "ro"
        };
        permissionCombo.Items.Add(rwItem);
        permissionCombo.Items.Add(roItem);
        permissionCombo.SelectedItem = source.CanWrite ? rwItem : roItem;

        var enabledCheck = new CheckBox
        {
            Content = LocalizationService.Tr("FileServer.Users.Field.Enabled"),
            IsChecked = source.Enabled
        };

        var validation = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel { Spacing = 10 };
        void AddField(string labelKey, FrameworkElement control)
        {
            var field = new StackPanel { Spacing = 4 };
            field.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            field.Children.Add(control);
            content.Children.Add(field);
        }

        AddField("FileServer.Users.Field.Username", usernameBox);
        AddField("FileServer.Users.Field.Password", passwordBox);
        AddField("FileServer.Users.Field.Root", rootBox);
        AddField("FileServer.Users.Field.Permission", permissionCombo);
        content.Children.Add(enabledCheck);
        content.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.Users.RootHint")));
        content.Children.Add(validation);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr(isEdit ? "FileServer.Users.Edit.Title" : "FileServer.Users.Add.Title"),
            Content = content,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            void Fail(string message)
            {
                validation.Text = message;
                validation.Visibility = Visibility.Visible;
                args.Cancel = true;
            }

            var username = usernameBox.Text.Trim();
            var password = passwordBox.Text;
            var enabled = enabledCheck.IsChecked == true;

            if (!FileServerUtils.IsValidUsername(username, out var usernameErrorKey))
            {
                Fail(LocalizationService.Tr(usernameErrorKey));
                return;
            }
            if (password.Length == 0)
            {
                Fail(LocalizationService.Tr("FileServer.Users.PasswordRequired"));
                return;
            }
            if (!FileServerUtils.TryNormalizeUserRootDirectory(rootBox.Text, out var normalizedRoot))
            {
                Fail(LocalizationService.Tr("FileServer.Users.RootInvalid"));
                return;
            }

            var users = _service.GetUsers();
            var others = users.Where(u =>
                !isEdit || !u.Username.Equals(existing!.Username, StringComparison.OrdinalIgnoreCase)).ToList();
            if (others.Any(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase)))
            {
                Fail(LocalizationService.Tr("FileServer.Users.UsernameExists"));
                return;
            }
            if (!enabled && !others.Any(u => u.Enabled))
            {
                Fail(LocalizationService.Tr("FileServer.Users.LastEnabled"));
                return;
            }

            var updated = new FileServerUser
            {
                Username = username,
                Password = password,
                RootDirectory = normalizedRoot,
                CanWrite = (permissionCombo.SelectedItem as ComboBoxItem)?.Tag as string == "rw",
                Enabled = enabled
            };
            try
            {
                if (isEdit) _service.UpdateUser(existing!.Username, updated);
                else _service.AddUser(updated);
            }
            catch (Exception ex)
            {
                Fail(FileServerWindowHelpers.MapError(ex));
                return;
            }

            _selectedUsername = username;
            SetStatus(LocalizationService.Tr(isEdit ? "FileServer.Users.Updated" : "FileServer.Users.Added"), true);
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // 忽略
        }
        RefreshList();
    }

    private async Task ShowRootDialogAsync(FileServerUser user)
    {
        if (BodyRoot.XamlRoot == null) return;

        var rootBox = new TextBox
        {
            Text = FormatRootDisplay(user.RootDirectory),
            PlaceholderText = LocalizationService.Tr("FileServer.Users.Field.RootPlaceholder")
        };
        var validation = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(FileServerWindowHelpers.Label(
            LocalizationService.Tr("FileServer.Users.Field.Root")));
        content.Children.Add(rootBox);
        content.Children.Add(FileServerWindowHelpers.Hint(
            LocalizationService.Tr("FileServer.Users.RootHint")));
        content.Children.Add(validation);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("FileServer.Users.Root.Title"), user.Username),
            Content = content,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            void Fail(string message)
            {
                validation.Text = message;
                validation.Visibility = Visibility.Visible;
                args.Cancel = true;
            }

            if (!FileServerUtils.TryNormalizeUserRootDirectory(rootBox.Text, out var normalizedRoot))
            {
                Fail(LocalizationService.Tr("FileServer.Users.RootInvalid"));
                return;
            }
            var updated = user.Clone();
            updated.RootDirectory = normalizedRoot;
            try
            {
                _service.UpdateUser(user.Username, updated);
            }
            catch (Exception ex)
            {
                Fail(FileServerWindowHelpers.MapError(ex));
                return;
            }
            _selectedUsername = updated.Username;
            SetStatus(LocalizationService.Tr("FileServer.Users.Updated"), true);
        };

        try { await dialog.ShowAsync(); } catch { /* 忽略 */ }
        RefreshList();
    }

    private async Task ShowPermissionDialogAsync(FileServerUser user)
    {
        if (BodyRoot.XamlRoot == null) return;

        var permissionCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var rwItem = new ComboBoxItem
        {
            Content = LocalizationService.Tr("FileServer.Users.Perm.ReadWrite"),
            Tag = "rw"
        };
        var roItem = new ComboBoxItem
        {
            Content = LocalizationService.Tr("FileServer.Users.Perm.ReadOnly"),
            Tag = "ro"
        };
        permissionCombo.Items.Add(rwItem);
        permissionCombo.Items.Add(roItem);
        permissionCombo.SelectedItem = user.CanWrite ? rwItem : roItem;

        var validation = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(FileServerWindowHelpers.Label(
            LocalizationService.Tr("FileServer.Users.Field.Permission")));
        content.Children.Add(permissionCombo);
        content.Children.Add(validation);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format(LocalizationService.Tr("FileServer.Users.Permission.Title"), user.Username),
            Content = content,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            var updated = user.Clone();
            updated.CanWrite = (permissionCombo.SelectedItem as ComboBoxItem)?.Tag as string == "rw";
            try
            {
                _service.UpdateUser(user.Username, updated);
            }
            catch (Exception ex)
            {
                validation.Text = FileServerWindowHelpers.MapError(ex);
                validation.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            _selectedUsername = updated.Username;
            SetStatus(LocalizationService.Tr("FileServer.Users.Updated"), true);
        };

        try { await dialog.ShowAsync(); } catch { /* 忽略 */ }
        RefreshList();
    }

    private async Task ToggleEnabledAsync(FileServerUser user)
    {
        var newEnabled = !user.Enabled;
        if (!newEnabled)
        {
            var users = _service.GetUsers();
            if (!users.Any(u => u.Enabled &&
                                !u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus(LocalizationService.Tr("FileServer.Users.LastEnabled"), false);
                return;
            }
        }

        try
        {
            var updated = user.Clone();
            updated.Enabled = newEnabled;
            _service.UpdateUser(user.Username, updated);
            _selectedUsername = updated.Username;
            SetStatus(LocalizationService.Tr("FileServer.Users.Updated"), true);
        }
        catch (Exception ex)
        {
            SetStatus(FileServerWindowHelpers.MapError(ex), false);
        }
        RefreshList();
        await Task.CompletedTask;
    }

    private async Task ShowPasswordDialogAsync(FileServerUser user)    {
        if (BodyRoot.XamlRoot == null) return;

        var newBox = new TextBox { PlaceholderText = LocalizationService.Tr("FileServer.Users.Field.NewPassword") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("FileServer.Users.Field.ConfirmPassword") };
        var validation = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var content = new StackPanel { Spacing = 10 };
        var newField = new StackPanel { Spacing = 4 };
        newField.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr("FileServer.Users.Field.NewPassword")));
        newField.Children.Add(newBox);
        var confirmField = new StackPanel { Spacing = 4 };
        confirmField.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr("FileServer.Users.Field.ConfirmPassword")));
        confirmField.Children.Add(confirmBox);
        content.Children.Add(newField);
        content.Children.Add(confirmField);
        content.Children.Add(validation);

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = string.Format("{0} - {1}",
                LocalizationService.Tr("FileServer.Users.Password.Title"), user.Username),
            Content = content,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            void Fail(string message)
            {
                validation.Text = message;
                validation.Visibility = Visibility.Visible;
                args.Cancel = true;
            }

            if (string.IsNullOrEmpty(newBox.Text))
            {
                Fail(LocalizationService.Tr("FileServer.Users.PasswordRequired"));
                return;
            }
            if (!string.Equals(newBox.Text, confirmBox.Text, StringComparison.Ordinal))
            {
                Fail(LocalizationService.Tr("FileServer.Users.PasswordMismatch"));
                return;
            }

            var updated = user.Clone();
            updated.Password = newBox.Text;
            try
            {
                _service.UpdateUser(user.Username, updated);
            }
            catch (Exception ex)
            {
                Fail(FileServerWindowHelpers.MapError(ex));
                return;
            }

            _selectedUsername = updated.Username;
            SetStatus(LocalizationService.Tr("FileServer.Users.PasswordChanged"), true);
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            // 忽略
        }
        RefreshList();
    }

    private async Task DeleteUserAsync(FileServerUser user)
    {
        if (FileServerUtils.IsProtectedAdmin(user.Username))
        {
            await AdminService.ShowMessageAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("FileServer.Users.Delete.Title"),
                LocalizationService.Tr("FileServer.Users.AdminProtected"));
            return;
        }

        var users = _service.GetUsers();
        if (user.Enabled &&
            !users.Any(u => u.Enabled && !u.Username.Equals(user.Username, StringComparison.OrdinalIgnoreCase)))
        {
            await AdminService.ShowMessageAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("FileServer.Users.Delete.Title"),
                LocalizationService.Tr("FileServer.Users.LastEnabled"));
            return;
        }

        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("FileServer.Users.Delete.Title"),
            string.Format(LocalizationService.Tr("FileServer.Users.Delete.Confirm"), user.Username),
            LocalizationService.Tr("FileServer.Users.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        try
        {
            _service.RemoveUser(user.Username);
            _selectedUsername = null;
            SetStatus(LocalizationService.Tr("FileServer.Users.Deleted"), true);
        }
        catch (Exception ex)
        {
            SetStatus(FileServerWindowHelpers.MapError(ex), false);
        }
        RefreshList();
    }
}
