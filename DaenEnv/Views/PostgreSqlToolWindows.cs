using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>PostgreSQL 常用配置子窗口（下拉选择为主）</summary>
public sealed class PostgreSqlCommonConfigWindow : ToolWindowBase
{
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

    public PostgreSqlCommonConfigWindow(InstalledPostgreSql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("PostgreSql.CommonConfig.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 620, 660)
    {
        var service = PostgreSqlService.Instance;
        var form = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0) };

        var valueGetters = new Dictionary<string, Func<string>>();

        void AddComboField(string key, string labelKey, string defaultValue, params string[] options)
        {
            var current = service.GetConfigValue(installed.InstallPath, key, defaultValue);
            var combo = CreateFixedCombo(current, options);
            valueGetters[key] = () => combo.SelectedItem as string ?? "";
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(combo);
            form.Children.Add(stack);
        }

        // 监听地址 + IPv6（放在窗口最上方，支持 127.0.0.1 / localhost / 0.0.0.0 / 局域网 IP）
        var bindEditor = BindEditor.Create(service.GetConfigValue(installed.InstallPath, "listen_addresses", "localhost"));
        var bindStack = new StackPanel { Spacing = 4 };
        bindStack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("Db.Bind.Address")));
        bindStack.Children.Add(bindEditor.Combo);
        bindStack.Children.Add(bindEditor.Ipv6Check);
        form.Children.Add(bindStack);

        AddComboField("max_connections", "PostgreSql.Config.MaxConnections", "100", "100", "200", "500", "1000", "2000");
        AddComboField("shared_buffers", "PostgreSql.Config.SharedBuffers", "128MB", "64MB", "128MB", "256MB", "512MB", "1GB", "2GB", "4GB");
        AddComboField("work_mem", "PostgreSql.Config.WorkMem", "4MB", "4MB", "16MB", "32MB", "64MB", "128MB");
        AddComboField("maintenance_work_mem", "PostgreSql.Config.MaintenanceWorkMem", "64MB", "64MB", "128MB", "256MB", "512MB", "1GB");
        AddComboField("effective_cache_size", "PostgreSql.Config.EffectiveCacheSize", "4GB", "512MB", "1GB", "2GB", "4GB", "8GB");
        AddComboField("wal_level", "PostgreSql.Config.WalLevel", "replica", "minimal", "replica", "logical");
        AddComboField("password_encryption", "PostgreSql.Config.PasswordEncryption", "scram-sha-256", "scram-sha-256", "md5");

        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var saveButton = new Button { Content = LocalizationService.Tr("MySql.CommonConfig.Save") };
        saveButton.Click += (_, _) =>
        {
            try
            {
                var values = valueGetters.ToDictionary(kv => kv.Key, kv => kv.Value());
                var bindBase = bindEditor.GetBase();
                var listen = bindBase == "*"
                    ? "*"
                    : BindAddressHelper.Compose(bindBase, bindEditor.Ipv6Enabled, ",");
                values["listen_addresses"] = $"'{listen}'";
                service.UpdateCommonConfig(installed.InstallPath, values);
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Db.Config.Saved"), "PostgreSQL"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status, string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        bottom.Children.Add(saveButton);
        bottom.Children.Add(status);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Grid.SetRow(bottom, 1);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>PostgreSQL 原始配置文件子窗口（postgresql.conf）</summary>
public sealed class PostgreSqlConfigFileWindow : ToolWindowBase
{
    public PostgreSqlConfigFileWindow(InstalledPostgreSql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("PostgreSql.ConfigFile.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 780, 640)
    {
        var service = PostgreSqlService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        // 先设置多行属性再赋值 Text，避免只显示第一行
        var editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            IsSpellCheckEnabled = false,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 420
        };
        editor.Text = service.GetConfigText(installed.InstallPath);
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Disabled);

        var saveButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.Save") };
        saveButton.Click += (_, _) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(editor.Text))
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.ConfigFile.Empty"), false);
                    return;
                }
                service.SaveConfigText(installed.InstallPath, editor.Text);
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Db.ConfigFile.Saved"), "PostgreSQL"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status, string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var openDirButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openDirButton.Click += (_, _) => UiHelpers.OpenFolder(installed.DataDir);

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        bottom.Children.Add(saveButton);
        bottom.Children.Add(openDirButton);
        bottom.Children.Add(status);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hint = MySqlWindowHelpers.Hint(
            string.Format(LocalizationService.Tr("Db.Config.RestartHint"), "PostgreSQL"));
        hint.Margin = new Thickness(0, 0, 0, 8);
        BodyRoot.Children.Add(hint);
        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);
        Grid.SetRow(bottom, 2);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>PostgreSQL 修改端口子窗口</summary>
public sealed class PostgreSqlPortWindow : ToolWindowBase
{
    public PostgreSqlPortWindow(InstalledPostgreSql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("PostgreSql.Port.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 520, 300)
    {
        var service = PostgreSqlService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        var portBox = new TextBox
        {
            Text = installed.Port.ToString(),
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var saveButton = new Button { Content = LocalizationService.Tr("MySql.Port.Save") };
        saveButton.Click += async (_, _) =>
        {
            var text = portBox.Text.Trim();
            if (!int.TryParse(text, out var port) ||
                port < PostgreSqlDefaults.MinPort || port > PostgreSqlDefaults.MaxPort)
            {
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Port.Invalid"), false);
                return;
            }
            if (port == installed.Port)
            {
                MySqlWindowHelpers.SetStatus(status, string.Format(LocalizationService.Tr("MySql.Port.Saved"), port), true);
                return;
            }

            saveButton.IsEnabled = false;
            try
            {
                var wasRunning = service.IsRunning(installed.InstallPath);
                if (wasRunning)
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Status.Stopping"), null);
                    await Task.Run(() => service.StopAsync(installed.InstallPath));
                }

                service.UpdatePort(installed.InstallPath, port);
                installed.Port = port;
                portBox.Text = port.ToString();

                if (wasRunning)
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Status.Starting"), null);
                    await Task.Run(() => service.StartAsync(installed.InstallPath));
                }

                MySqlWindowHelpers.SetStatus(status, string.Format(LocalizationService.Tr("MySql.Port.Saved"), port), true);
                onChanged?.Invoke();
            }
            catch (PortOccupiedException ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Db.PortOccupied"), ex.Port), false);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("MySql.Port.RestartFailed"), ex.Message), false);
                onChanged?.Invoke();
            }
            finally
            {
                saveButton.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(MySqlWindowHelpers.Hint(
            string.Format(LocalizationService.Tr("Db.Port.Sub"), "PostgreSQL")));
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Detail.Port")));
        panel.Children.Add(portBox);
        panel.Children.Add(saveButton);
        panel.Children.Add(status);
        BodyRoot.Children.Add(panel);
    }
}

/// <summary>PostgreSQL 日志子窗口</summary>
public sealed class PostgreSqlLogWindow : ToolWindowBase
{
    private readonly InstalledPostgreSql _installed;
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;

    public PostgreSqlLogWindow(InstalledPostgreSql installed)
        : base(string.Format(LocalizationService.Tr("Db.Log.Title"), "PostgreSQL", installed.Version),
            IconHelper.IconPostgreSqlResource, 780, 600)
    {
        _installed = installed;
        _pathText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);

        var refreshButton = new Button { Content = LocalizationService.Tr("MySql.Log.Refresh") };
        refreshButton.Click += (_, _) => LoadLog();
        var openFolderButton = new Button { Content = LocalizationService.Tr("MySql.Log.OpenFolder") };
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(PostgreSqlService.Instance.GetLogPath(_installed.InstallPath));
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttonRow.Children.Add(refreshButton);
        buttonRow.Children.Add(openFolderButton);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(_pathText);
        Grid.SetRow(_logBox, 1);
        BodyRoot.Children.Add(_logBox);
        Grid.SetRow(buttonRow, 2);
        BodyRoot.Children.Add(buttonRow);
        LoadLog();
    }

    private void LoadLog()
    {
        var logPath = PostgreSqlService.Instance.GetLogPath(_installed.InstallPath);
        _pathText.Text = string.Format(LocalizationService.Tr("MySql.Log.Path"), logPath);
        var text = PostgreSqlService.ReadLogTail(_installed.InstallPath, 200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text) ? LocalizationService.Tr("MySql.Log.Empty") : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}

/// <summary>PostgreSQL 修改 postgres 密码子窗口</summary>
public sealed class PostgreSqlPasswordWindow : ToolWindowBase
{
    public PostgreSqlPasswordWindow(InstalledPostgreSql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("PostgreSql.Password.Title"), installed.Version),
            IconHelper.IconPostgreSqlResource, 540, 420)
    {
        var service = PostgreSqlService.Instance;
        var running = service.IsRunning(installed.InstallPath);

        var currentBox = new TextBox { Text = installed.Password };
        var newBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Password.New") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Password.Confirm") };
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var saveOnlyButton = new Button { Content = LocalizationService.Tr("Db.Password.SaveOnly") };
        saveOnlyButton.Click += (_, _) =>
        {
            var password = currentBox.Text;
            if (password.Length == 0)
            {
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Db.Password.EnterRequired"), false);
                return;
            }
            try
            {
                service.SavePasswordWithoutChange(installed.InstallPath, password);
                installed.Password = password;
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Db.Password.SaveOnly.Success"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var saveButton = new Button
        {
            Content = LocalizationService.Tr("MySql.Password.Save"),
            IsEnabled = running
        };
        saveButton.Click += async (_, _) =>
        {
            if (string.IsNullOrEmpty(newBox.Text))
            {
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Password.Required"), false);
                return;
            }
            if (newBox.Text != confirmBox.Text)
            {
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Password.Mismatch"), false);
                return;
            }
            saveButton.IsEnabled = false;
            try
            {
                // 先在 UI 线程取出输入框内容，避免后台线程访问 UI 控件
                var oldPassword = currentBox.Text;
                var newPassword = newBox.Text;
                await Task.Run(() => service.ChangePasswordAsync(
                    installed.InstallPath, oldPassword, newPassword));
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Db.Password.Success"), true);
                currentBox.Text = newPassword;
                installed.Password = newPassword;
                newBox.Text = "";
                confirmBox.Text = "";
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("MySql.Password.Failed"), ex.Message), false);
            }
            finally
            {
                saveButton.IsEnabled = running;
            }
        };

        var panel = new StackPanel { Spacing = 10 };
        if (!running)
        {
            var warn = MySqlWindowHelpers.Hint(LocalizationService.Tr("PostgreSql.Password.NotRunning"));
            warn.Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
            panel.Children.Add(warn);
        }
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.Current")));
        panel.Children.Add(currentBox);
        panel.Children.Add(saveOnlyButton);
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.New")));
        panel.Children.Add(newBox);
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.Confirm")));
        panel.Children.Add(confirmBox);
        panel.Children.Add(saveButton);
        panel.Children.Add(status);
        BodyRoot.Children.Add(panel);
    }
}
