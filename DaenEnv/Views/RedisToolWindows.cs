using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>Redis 常用配置子窗口（下拉选择 + 数据目录/快照名 + 监听地址与 IPv6）</summary>
public sealed class RedisCommonConfigWindow : ToolWindowBase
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

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = list };
        combo.SelectedItem = list.FirstOrDefault(x => x.Equals(current, StringComparison.OrdinalIgnoreCase))
                             ?? list.FirstOrDefault();
        return combo;
    }

    public RedisCommonConfigWindow(InstalledRedis installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("Redis.CommonConfig.Title"), installed.Version),
            IconHelper.IconRedisResource, 640, 760)
    {
        var service = RedisService.Instance;
        var form = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0) };
        var valueGetters = new Dictionary<string, Func<string>>();

        void AddControl(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            form.Children.Add(stack);
        }

        void AddComboField(string key, string labelKey, string defaultValue, params string[] options)
        {
            var current = service.GetConfigValue(installed.InstallPath, key, defaultValue);
            var combo = CreateFixedCombo(current, options);
            valueGetters[key] = () => combo.SelectedItem as string ?? "";
            AddControl(labelKey, combo);
        }

        // 监听地址 + IPv6
        var bindEditor = BindEditor.Create(service.GetConfigValue(installed.InstallPath, "bind", RedisDefaults.DefaultBind));
        AddControl("Db.Bind.Address", bindEditor.Combo);
        form.Children.Add(bindEditor.Ipv6Check);

        AddComboField("maxmemory", "Redis.Config.MaxMemory", "0", "0", "64mb", "128mb", "256mb", "512mb", "1gb", "2gb", "4gb");
        AddComboField("maxmemory-policy", "Redis.Config.MaxMemoryPolicy", "noeviction",
            "noeviction", "allkeys-lru", "volatile-lru", "allkeys-random", "volatile-random", "volatile-ttl", "allkeys-lfu", "volatile-lfu");
        AddComboField("appendonly", "Redis.Config.AppendOnly", "no", "no", "yes");
        AddComboField("appendfsync", "Redis.Config.ApplyFsync", "everysec", "everysec", "always", "no");
        AddComboField("databases", "Redis.Config.Databases", "16", "8", "16", "32", "64");
        AddComboField("timeout", "Redis.Config.Timeout", "0", "0", "300", "600", "1800", "3600");
        AddComboField("maxclients", "Redis.Config.MaxClients", "10000", "100", "500", "1000", "5000", "10000", "20000");
        AddComboField("tcp-keepalive", "Redis.Config.TcpKeepAlive", "300", "0", "60", "300", "600");
        AddComboField("loglevel", "Redis.Config.LogLevel", "notice", "notice", "verbose", "debug", "warning");
        AddComboField("protected-mode", "Redis.Config.ProtectedMode", "yes", "yes", "no");

        // 数据保存目录
        var currentDir = service.GetConfigValue(installed.InstallPath, "dir", "");
        if (string.IsNullOrWhiteSpace(currentDir)) currentDir = service.GetDataDir(installed.InstallPath);
        var dirRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dirBox = new TextBox
        {
            Text = currentDir.Replace('/', '\\'),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var dirPick = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        dirPick.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(this, dirBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) dirBox.Text = picked;
        };
        dirRow.Children.Add(dirBox);
        dirRow.Children.Add(dirPick);
        AddControl("Redis.Config.DataDir", dirRow);

        // RDB 快照文件名
        var dbFileNameBox = new TextBox
        {
            Text = service.GetConfigValue(installed.InstallPath, "dbfilename", "dump.rdb"),
            PlaceholderText = "dump.rdb"
        };
        AddControl("Redis.Config.DbFileName", dbFileNameBox);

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
                var dataDir = dirBox.Text.Trim();
                if (dataDir.Length == 0)
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Redis.Config.DirRequired"), false);
                    return;
                }
                if (!InstallPathValidator.IsValid(dataDir, out var errorKey))
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr(errorKey), false);
                    return;
                }
                var dbFileName = dbFileNameBox.Text.Trim();
                if (dbFileName.Length == 0 ||
                    dbFileName.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0 ||
                    dbFileName is "." or "..")
                {
                    MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Redis.Config.DbFileNameInvalid"), false);
                    return;
                }

                var values = valueGetters.ToDictionary(kv => kv.Key, kv => kv.Value());
                values["bind"] = BindAddressHelper.Compose(
                    bindEditor.GetBase(), bindEditor.Ipv6Enabled, " ");
                values["dir"] = dataDir.Replace('\\', '/');
                values["dbfilename"] = dbFileName;

                service.UpdateCommonConfig(installed.InstallPath, values);
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Db.Config.Saved"), "Redis"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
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

/// <summary>Redis 原始配置文件子窗口（redis.conf）</summary>
public sealed class RedisConfigFileWindow : ToolWindowBase
{
    public RedisConfigFileWindow(InstalledRedis installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("Redis.ConfigFile.Title"), installed.Version),
            IconHelper.IconRedisResource, 780, 640)
    {
        var service = RedisService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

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
                    string.Format(LocalizationService.Tr("Db.ConfigFile.Saved"), "Redis"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status, string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var openDirButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openDirButton.Click += (_, _) => UiHelpers.OpenFolder(installed.InstallPath);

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
            string.Format(LocalizationService.Tr("Db.Config.RestartHint"), "Redis"));
        hint.Margin = new Thickness(0, 0, 0, 8);
        BodyRoot.Children.Add(hint);
        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);
        Grid.SetRow(bottom, 2);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>Redis 修改端口子窗口</summary>
public sealed class RedisPortWindow : ToolWindowBase
{
    public RedisPortWindow(InstalledRedis installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("Redis.Port.Title"), installed.Version),
            IconHelper.IconRedisResource, 520, 300)
    {
        var service = RedisService.Instance;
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
                port < RedisDefaults.MinPort || port > RedisDefaults.MaxPort)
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
            string.Format(LocalizationService.Tr("Db.Port.Sub"), "Redis")));
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Detail.Port")));
        panel.Children.Add(portBox);
        panel.Children.Add(saveButton);
        panel.Children.Add(status);
        BodyRoot.Children.Add(panel);
    }
}

/// <summary>Redis 日志子窗口</summary>
public sealed class RedisLogWindow : ToolWindowBase
{
    private readonly InstalledRedis _installed;
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;

    public RedisLogWindow(InstalledRedis installed)
        : base(string.Format(LocalizationService.Tr("Db.Log.Title"), "Redis", installed.Version),
            IconHelper.IconRedisResource, 780, 600)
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
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(RedisService.Instance.GetLogPath(_installed.InstallPath));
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
        var logPath = RedisService.Instance.GetLogPath(_installed.InstallPath);
        _pathText.Text = string.Format(LocalizationService.Tr("MySql.Log.Path"), logPath);
        var text = RedisService.ReadLogTail(_installed.InstallPath, 200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text) ? LocalizationService.Tr("MySql.Log.Empty") : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}

/// <summary>Redis 修改连接密码子窗口</summary>
public sealed class RedisPasswordWindow : ToolWindowBase
{
    public RedisPasswordWindow(InstalledRedis installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("Redis.Password.Title"), installed.Version),
            IconHelper.IconRedisResource, 540, 420)
    {
        var service = RedisService.Instance;
        var running = service.IsRunning(installed.InstallPath);

        var currentBox = new TextBox
        {
            Text = installed.Password,
            PlaceholderText = LocalizationService.Tr("Redis.NoPassword")
        };
        var newBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Password.New") };
        var confirmBox = new TextBox { PlaceholderText = LocalizationService.Tr("MySql.Password.Confirm") };
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        var saveButton = new Button
        {
            Content = LocalizationService.Tr("MySql.Password.Save"),
            IsEnabled = running
        };
        var clearButton = new Button
        {
            Content = LocalizationService.Tr("Redis.Password.Clear"),
            IsEnabled = running
        };
        clearButton.Click += async (_, _) =>
        {
            var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("Redis.Password.Clear.Title"),
                LocalizationService.Tr("Redis.Password.Clear.Confirm"),
                LocalizationService.Tr("Redis.Password.Clear"),
                LocalizationService.Tr("Common.Cancel"));
            if (!confirmed) return;
            clearButton.IsEnabled = false;
            saveButton.IsEnabled = false;
            try
            {
                var oldPassword = currentBox.Text;
                await Task.Run(() => service.ChangePasswordAsync(installed.InstallPath, oldPassword, ""));
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Redis.Password.Cleared"), true);
                currentBox.Text = "";
                installed.Password = "";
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
                clearButton.IsEnabled = running;
                saveButton.IsEnabled = running;
            }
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
            clearButton.IsEnabled = false;
            try
            {
                // 在 UI 线程先取出输入框内容，避免后台线程访问 UI 控件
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
                clearButton.IsEnabled = running;
            }
        };

        var panel = new StackPanel { Spacing = 10 };
        if (!running)
        {
            var warn = MySqlWindowHelpers.Hint(LocalizationService.Tr("Redis.Password.NotRunning"));
            warn.Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
            panel.Children.Add(warn);
        }
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.Current")));
        panel.Children.Add(currentBox);
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.New")));
        panel.Children.Add(newBox);
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Password.Confirm")));
        panel.Children.Add(confirmBox);
        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        buttonRow.Children.Add(saveButton);
        buttonRow.Children.Add(clearButton);
        panel.Children.Add(buttonRow);
        panel.Children.Add(status);
        BodyRoot.Children.Add(panel);
    }
}
