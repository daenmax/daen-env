using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>MySQL 子窗口通用小工具</summary>
internal static class MySqlWindowHelpers
{
    public static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.78
    };

    public static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.72,
        TextWrapping = TextWrapping.Wrap
    };

    public static void SetStatus(TextBlock status, string text, bool? success)
    {
        status.Text = text;
        status.Foreground = success == null
            ? new SolidColorBrush(Microsoft.UI.Colors.Gray)
            : new SolidColorBrush(success.Value ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        status.Visibility = Visibility.Visible;
    }
}

/// <summary>MySQL 常用配置子窗口：以中文说明 + 下拉选择为主，编辑 my.ini 中常用配置项</summary>
public sealed class MySqlCommonConfigWindow : ToolWindowBase
{
    private readonly InstalledMySql _installed;
    private readonly Action? _onChanged;
    private readonly TextBlock _status;

    /// <summary>创建固定选项下拉框（当前值不在列表时自动追加，避免丢失已有配置）</summary>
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
        var matched = list.FirstOrDefault(x => x.Equals(current, StringComparison.OrdinalIgnoreCase));
        combo.SelectedItem = matched ?? list.FirstOrDefault();
        return combo;
    }

    public MySqlCommonConfigWindow(InstalledMySql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("MySql.CommonConfig.Title"), installed.Version),
            IconHelper.IconMySqlResource, 620, 660)
    {
        _installed = installed;
        _onChanged = onChanged;

        var service = MySqlService.Instance;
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

        void AddTextField(string key, string labelKey, string defaultValue)
        {
            var current = service.GetConfigValue(installed.InstallPath, key, defaultValue);
            var box = new TextBox { Text = current, TextWrapping = TextWrapping.Wrap };
            valueGetters[key] = () => box.Text;

            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(box);
            form.Children.Add(stack);
        }

        // 监听地址 + IPv6（放在窗口最上方，支持 127.0.0.1 / localhost / 0.0.0.0 / 局域网 IP）
        var bindEditor = BindEditor.Create(service.GetConfigValue(installed.InstallPath, "bind-address", "*"));
        var bindStack = new StackPanel { Spacing = 4 };
        bindStack.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("Db.Bind.Address")));
        bindStack.Children.Add(bindEditor.Combo);
        bindStack.Children.Add(bindEditor.Ipv6Check);
        form.Children.Add(bindStack);

        AddComboField("character-set-server", "MySql.Config.CharacterSet",
            MySqlService.GetRecommendedCharset(installed.Version), "utf8mb4", "utf8mb3", "gbk", "latin1");
        AddComboField("collation-server", "MySql.Config.Collation",
            MySqlService.GetRecommendedCollation(installed.Version),
            MySqlService.GetCollationOptions(installed.Version));
        AddComboField("default-storage-engine", "MySql.Config.StorageEngine",
            MySqlDefaults.DefaultStorageEngine, "InnoDB", "MyISAM", "MEMORY", "ARCHIVE", "CSV", "BLACKHOLE");
        AddComboField("max_connections", "MySql.Config.MaxConnections",
            MySqlDefaults.DefaultMaxConnections, "100", "200", "500", "1000", "2000", "5000");
        AddComboField("innodb_buffer_pool_size", "MySql.Config.InnoDbBufferPool",
            MySqlDefaults.DefaultInnoDbBufferPoolSize, "64M", "128M", "256M", "512M", "1G", "2G", "4G", "8G");
        AddComboField("wait_timeout", "MySql.Config.WaitTimeout",
            MySqlDefaults.DefaultWaitTimeout, "60", "120", "300", "600", "1800", "3600");
        AddComboField("max_allowed_packet", "MySql.Config.MaxAllowedPacket",
            MySqlDefaults.DefaultMaxAllowedPacket, "4M", "16M", "32M", "64M", "128M", "256M", "512M", "1G");
        AddTextField("init_connect", "MySql.Config.InitConnect", MySqlDefaults.DefaultInitConnect);

        _status = new TextBlock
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
                var bindValue = BindAddressHelper.Compose(bindBase, bindEditor.Ipv6Enabled, ",");
                if (bindEditor.Ipv6Enabled && !MySqlService.SupportsMultipleBindAddresses(installed.Version))
                    bindValue = "::"; // MySQL 5.7 等旧版本仅支持单个 bind-address
                values["bind-address"] = bindValue;
                service.UpdateCommonConfig(_installed.InstallPath, values);
                MySqlWindowHelpers.SetStatus(_status, LocalizationService.Tr("MySql.Config.Saved"), true);
                _onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(_status, string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        bottom.Children.Add(saveButton);
        bottom.Children.Add(_status);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scroller = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        BodyRoot.Children.Add(scroller);
        Grid.SetRow(bottom, 1);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>MySQL 原始配置文件子窗口：直接编辑 my.ini 全文</summary>
public sealed class MySqlConfigFileWindow : ToolWindowBase
{
    public MySqlConfigFileWindow(InstalledMySql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("MySql.ConfigFile.Title"), installed.Version),
            IconHelper.IconMySqlResource, 760, 640)
    {
        var service = MySqlService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var editor = new TextBox
        {
            // 注意：必须先设置 AcceptsReturn/TextWrapping，再赋值多行 Text；
            // 否则 TextBox 处在单行模式时设置带换行的文本会导致内容显示异常（只看到第一行）。
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            IsSpellCheckEnabled = false,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // 固定编辑区域高度，确保能完整展示多行 my.ini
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
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.ConfigFile.Saved"), true);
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
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hint = MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Config.RestartHint"));
        hint.Margin = new Thickness(0, 0, 0, 8);
        BodyRoot.Children.Add(hint);

        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);

        Grid.SetRow(bottom, 2);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>MySQL 修改端口子窗口：验证端口，运行中则自动停止→改端口→启动</summary>
public sealed class MySqlPortWindow : ToolWindowBase
{
    private readonly InstalledMySql _installed;
    private readonly Action? _onChanged;

    public MySqlPortWindow(InstalledMySql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("MySql.Port.Title"), installed.Version),
            IconHelper.IconMySqlResource, 520, 300)
    {
        _installed = installed;
        _onChanged = onChanged;

        var service = MySqlService.Instance;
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
                port < MySqlDefaults.MinPort || port > MySqlDefaults.MaxPort)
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
                _onChanged?.Invoke();
            }
            catch (MySqlPortOccupiedException ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("MySql.PortOccupied"), ex.Port), false);
                _onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("MySql.Port.RestartFailed"), ex.Message), false);
                _onChanged?.Invoke();
            }
            finally
            {
                saveButton.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Port.Sub")));
        panel.Children.Add(MySqlWindowHelpers.Label(LocalizationService.Tr("MySql.Detail.Port")));
        panel.Children.Add(portBox);
        panel.Children.Add(saveButton);
        panel.Children.Add(status);

        BodyRoot.Children.Add(panel);
    }
}

/// <summary>MySQL 日志子窗口：查看错误日志尾部内容</summary>
public sealed class MySqlLogWindow : ToolWindowBase
{
    private readonly InstalledMySql _installed;
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;

    public MySqlLogWindow(InstalledMySql installed)
        : base(string.Format(LocalizationService.Tr("MySql.Log.Title"), installed.Version),
            IconHelper.IconMySqlResource, 780, 600)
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
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(MySqlService.Instance.GetLogPath(_installed.InstallPath));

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
        var logPath = MySqlService.Instance.GetLogPath(_installed.InstallPath);
        _pathText.Text = string.Format(LocalizationService.Tr("MySql.Log.Path"), logPath);
        var text = MySqlService.ReadLogTail(_installed.InstallPath, 200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("MySql.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}

/// <summary>MySQL 修改 root 密码子窗口</summary>
public sealed class MySqlRootPasswordWindow : ToolWindowBase
{
    public MySqlRootPasswordWindow(InstalledMySql installed, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("MySql.Password.Title"), installed.Version),
            IconHelper.IconMySqlResource, 540, 420)
    {
        var service = MySqlService.Instance;
        var running = service.IsRunning(installed.InstallPath);

        var currentBox = new TextBox
        {
            Text = installed.RootPassword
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

        var saveOnlyButton = new Button
        {
            Content = LocalizationService.Tr("Db.Password.SaveOnly")
        };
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
                service.SaveRootPasswordWithoutChange(installed.InstallPath, password);
                installed.RootPassword = password;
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
                // 在 UI 线程先取出控件值，再交给后台线程，避免跨线程访问 UI 控件抛异常
                var oldPassword = currentBox.Text;
                var newPassword = newBox.Text;
                await Task.Run(() => service.ChangeRootPasswordAsync(
                    installed.InstallPath, oldPassword, newPassword));
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Password.Success"), true);
                currentBox.Text = newPassword;
                newBox.Text = "";
                confirmBox.Text = "";
                installed.RootPassword = newPassword;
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
            var warn = MySqlWindowHelpers.Hint(LocalizationService.Tr("MySql.Password.NotRunning"));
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
