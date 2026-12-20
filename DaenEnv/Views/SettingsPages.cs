using System.Diagnostics;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>设置窗口四个页面的构建逻辑（常规/外观/数据/关于）</summary>
internal static class SettingsPages
{
    // =====================================================================
    // 常规
    // =====================================================================
    public static void BuildGeneral(Window owner, StackPanel panel)
    {
        var settings = SettingsService.Instance.Settings;
        var loc = LocalizationService.Instance;

        // ---------- 语言 ----------
        var langCombo = new ComboBox
        {
            MinWidth = 180,
            ItemsSource = loc.GetAvailableLanguages(),
            SelectedItem = loc.CurrentLanguage
        };
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedItem is string language && language != LocalizationService.Instance.CurrentLanguage)
            {
                // 放到队列里执行，避免在 ComboBox 事件中重建当前页面
                App.UiDispatcherQueue?.TryEnqueue(() => LocalizationService.Instance.SetLanguage(language));
            }
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphGlobe,
            "Settings.Language", "Settings.Language.Sub", langCombo));

        // ---------- 代理 ----------
        var proxyPanel = new StackPanel { Spacing = 10 };

        var modeCombo = new ComboBox
        {
            MinWidth = 220,
            ItemsSource = new[]
            {
                LocalizationService.Tr("Settings.Proxy.ModeNone"),
                LocalizationService.Tr("Settings.Proxy.ModeSystem"),
                LocalizationService.Tr("Settings.Proxy.ModeHttp"),
                LocalizationService.Tr("Settings.Proxy.ModeSocks5")
            },
            SelectedIndex = Enum.IsDefined(typeof(ProxyMode), settings.ProxyMode)
                ? (int)settings.ProxyMode
                : (int)ProxyMode.System
        };

        var hostBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("Settings.Proxy.HostPlaceholder"),
            Text = settings.ProxyHost,
            MinWidth = 200
        };
        var portBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("Settings.Proxy.PortPlaceholder"),
            Text = settings.ProxyPort > 0 ? settings.ProxyPort.ToString() : "",
            MinWidth = 90
        };
        var userBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("Settings.Proxy.UsernamePlaceholder"),
            Text = settings.ProxyUsername,
            MinWidth = 160
        };
        var passBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("Settings.Proxy.PasswordPlaceholder"),
            Text = settings.ProxyPassword,
            MinWidth = 160
        };

        var resultText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var testButton = new Button { Content = LocalizationService.Tr("Settings.Proxy.Test") };
        var saveButton = new Button
        {
            Content = LocalizationService.Tr("Settings.Proxy.Save"),
            IsEnabled = false
        };

        StackPanel Field(string labelKey, FrameworkElement input)
        {
            var field = new StackPanel { Spacing = 4 };
            field.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr(labelKey),
                FontSize = 12,
                Opacity = 0.8
            });
            field.Children.Add(input);
            return field;
        }

        var detailPanel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        var row1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row1.Children.Add(Field("Settings.Proxy.Host", hostBox));
        row1.Children.Add(Field("Settings.Proxy.Port", portBox));
        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row2.Children.Add(Field("Settings.Proxy.Username", userBox));
        row2.Children.Add(Field("Settings.Proxy.Password", passBox));
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttonRow.Children.Add(testButton);
        buttonRow.Children.Add(saveButton);
        buttonRow.Children.Add(resultText);
        detailPanel.Children.Add(row1);
        detailPanel.Children.Add(row2);
        detailPanel.Children.Add(buttonRow);

        // GitHub 加速复选框：仅“不使用代理”时显示，默认勾选
        var acceleratorCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Settings.Proxy.UseGitHubAccelerator"),
            IsChecked = settings.UseGitHubAccelerator
        };
        acceleratorCheck.Checked += (_, _) =>
        {
            settings.UseGitHubAccelerator = true;
            SettingsService.Instance.Save();
        };
        acceleratorCheck.Unchecked += (_, _) =>
        {
            settings.UseGitHubAccelerator = false;
            SettingsService.Instance.Save();
        };

        void UpdateDetailVisibility()
        {
            detailPanel.Visibility = settings.ProxyMode is ProxyMode.Http or ProxyMode.Socks5
                ? Visibility.Visible
                : Visibility.Collapsed;
            acceleratorCheck.Visibility = settings.ProxyMode == ProxyMode.None
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        UpdateDetailVisibility();

        void ShowResult(string message, bool? ok)
        {
            resultText.Text = message;
            resultText.Foreground = ok == null
                ? new SolidColorBrush(Microsoft.UI.Colors.Gray)
                : new SolidColorBrush(ok.Value ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
            resultText.Visibility = Visibility.Visible;
        }

        void InvalidateTest()
        {
            saveButton.IsEnabled = false;
            resultText.Visibility = Visibility.Collapsed;
        }

        hostBox.TextChanged += (_, _) => InvalidateTest();
        portBox.TextChanged += (_, _) => InvalidateTest();
        userBox.TextChanged += (_, _) => InvalidateTest();
        passBox.TextChanged += (_, _) => InvalidateTest();

        modeCombo.SelectionChanged += (_, _) =>
        {
            settings.ProxyMode = (ProxyMode)Math.Clamp(modeCombo.SelectedIndex, 0, 3);
            SettingsService.Instance.Save();
            UpdateDetailVisibility();
            InvalidateTest();
        };

        testButton.Click += async (_, _) =>
        {
            var host = hostBox.Text.Trim();
            if (host.Length == 0 || !int.TryParse(portBox.Text.Trim(), out var port) || port < 1 || port > 65535)
            {
                ShowResult(LocalizationService.Tr("Settings.Proxy.HostInvalid"), false);
                saveButton.IsEnabled = false;
                return;
            }

            testButton.IsEnabled = false;
            ShowResult(LocalizationService.Tr("Settings.Proxy.Testing"), null);
            var (ok, message) = await ProxyService.TestProxyAsync(
                settings.ProxyMode, host, port, userBox.Text, passBox.Text);
            testButton.IsEnabled = true;

            if (ok)
            {
                ShowResult(LocalizationService.Tr("Settings.Proxy.TestOk"), true);
                saveButton.IsEnabled = true;
            }
            else
            {
                ShowResult(string.Format(LocalizationService.Tr("Settings.Proxy.TestFailed"), message), false);
                saveButton.IsEnabled = false;
            }
        };

        saveButton.Click += (_, _) =>
        {
            settings.ProxyHost = hostBox.Text.Trim();
            settings.ProxyPort = int.Parse(portBox.Text.Trim());
            settings.ProxyUsername = userBox.Text;
            settings.ProxyPassword = passBox.Text;
            SettingsService.Instance.Save();
            ShowResult(LocalizationService.Tr("Settings.Proxy.Saved"), true);
            saveButton.IsEnabled = false;
        };

        proxyPanel.Children.Add(modeCombo);
        proxyPanel.Children.Add(detailPanel);
        proxyPanel.Children.Add(acceleratorCheck);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphGlobe,
            "Settings.Proxy", "Settings.Proxy.Sub", proxyPanel));

        // ---------- 应用更新 ----------
        var updatePanel = new StackPanel { Spacing = 8 };
        var autoCheck = new CheckBox
        {
            Content = LocalizationService.Tr("Settings.Update.AutoCheck"),
            IsChecked = settings.AutoCheckUpdate
        };
        autoCheck.Checked += (_, _) => { settings.AutoCheckUpdate = true; SettingsService.Instance.Save(); };
        autoCheck.Unchecked += (_, _) => { settings.AutoCheckUpdate = false; SettingsService.Instance.Save(); };
        updatePanel.Children.Add(autoCheck);

        var autoDownload = new CheckBox
        {
            Content = LocalizationService.Tr("Settings.Update.AutoDownload"),
            IsChecked = settings.AutoDownloadUpdate
        };
        autoDownload.Checked += (_, _) => { settings.AutoDownloadUpdate = true; SettingsService.Instance.Save(); };
        autoDownload.Unchecked += (_, _) => { settings.AutoDownloadUpdate = false; SettingsService.Instance.Save(); };
        updatePanel.Children.Add(autoDownload);

        var channelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        channelRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Settings.Update.Channel"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var channelCombo = new ComboBox
        {
            MinWidth = 200,
            ItemsSource = new[]
            {
                LocalizationService.Tr("Settings.Update.Channel.Raw"),
                LocalizationService.Tr("Settings.Update.Channel.Proxy")
            },
            SelectedIndex = settings.UpdateChannel == UpdateChannel.GitHubRaw ? 0 : 1
        };
        channelCombo.SelectionChanged += (_, _) =>
        {
            settings.UpdateChannel = channelCombo.SelectedIndex == 0
                ? UpdateChannel.GitHubRaw
                : UpdateChannel.GitHubProxy;
            SettingsService.Instance.Save();
        };
        channelRow.Children.Add(channelCombo);
        updatePanel.Children.Add(channelRow);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphSync,
            "Settings.Update", "Settings.Update.Sub", updatePanel));

        // ---------- 下载 ----------
        var downloadRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        downloadRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Settings.Download.MaxConcurrent"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var concurrencyCombo = new ComboBox
        {
            MinWidth = 120,
            ItemsSource = Enumerable.Range(
                    AppSettings.MinConcurrentDownloads,
                    AppSettings.MaxConcurrentDownloadsLimit - AppSettings.MinConcurrentDownloads + 1)
                .Select(i => i.ToString())
                .ToList(),
            SelectedIndex = Math.Clamp(settings.MaxConcurrentDownloads,
                AppSettings.MinConcurrentDownloads, AppSettings.MaxConcurrentDownloadsLimit) - 1
        };
        concurrencyCombo.SelectionChanged += (_, _) =>
        {
            settings.MaxConcurrentDownloads = concurrencyCombo.SelectedIndex + 1;
            SettingsService.Instance.Save();
            DownloadService.Instance.RefreshConcurrency();
        };
        downloadRow.Children.Add(concurrencyCombo);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphDownload,
            "Settings.Download", "Settings.Download.Sub", downloadRow));

        // ---------- 自动安装 ----------
        var autoInstallPanel = new CheckBox
        {
            Content = LocalizationService.Tr("Settings.AutoInstall.Check"),
            IsChecked = settings.AutoInstallAfterDownload
        };
        autoInstallPanel.Checked += (_, _) =>
        {
            settings.AutoInstallAfterDownload = true;
            SettingsService.Instance.Save();
        };
        autoInstallPanel.Unchecked += (_, _) =>
        {
            settings.AutoInstallAfterDownload = false;
            SettingsService.Instance.Save();
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphDownload,
            "Settings.AutoInstall", "Settings.AutoInstall.Sub", autoInstallPanel));

        // ---------- 退出行为 ----------
        var exitPanel = new CheckBox
        {
            Content = LocalizationService.Tr("Settings.ExitBehavior.KeepServices"),
            IsChecked = settings.KeepServicesRunningOnExit
        };
        exitPanel.Checked += (_, _) =>
        {
            settings.KeepServicesRunningOnExit = true;
            SettingsService.Instance.Save();
        };
        exitPanel.Unchecked += (_, _) =>
        {
            settings.KeepServicesRunningOnExit = false;
            SettingsService.Instance.Save();
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphSync,
            "Settings.ExitBehavior", "Settings.ExitBehavior.Sub", exitPanel));
    }

    // =====================================================================
    // 外观
    // =====================================================================
    public static void BuildAppearance(Window owner, StackPanel panel)
    {
        var settings = SettingsService.Instance.Settings;

        // 主题
        var themeCombo = new ComboBox
        {
            MinWidth = 200,
            ItemsSource = new[]
            {
                LocalizationService.Tr("Settings.Theme.System"),
                LocalizationService.Tr("Settings.Theme.Light"),
                LocalizationService.Tr("Settings.Theme.Dark")
            },
            SelectedIndex = (int)settings.Theme
        };
        themeCombo.SelectionChanged += (_, _) =>
        {
            settings.Theme = (ThemeMode)Math.Clamp(themeCombo.SelectedIndex, 0, 2);
            SettingsService.Instance.Save();
            App.Instance.ApplyAppearance();
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphColor,
            "Settings.Theme", "Settings.Theme.Sub", themeCombo));

        // 窗口材质
        var backdropCombo = new ComboBox
        {
            MinWidth = 200,
            ItemsSource = new[]
            {
                LocalizationService.Tr("Settings.Backdrop.Acrylic"),
                LocalizationService.Tr("Settings.Backdrop.Mica")
            },
            SelectedIndex = settings.Backdrop == BackdropKind.Mica ? 1 : 0
        };
        backdropCombo.SelectionChanged += (_, _) =>
        {
            settings.Backdrop = backdropCombo.SelectedIndex == 1 ? BackdropKind.Mica : BackdropKind.Acrylic;
            SettingsService.Instance.Save();
            App.Instance.ApplyAppearance();
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphBackdrop,
            "Settings.Backdrop", "Settings.Backdrop.Sub", backdropCombo));

        // 软件标题
        var titleStack = new StackPanel { Spacing = 6 };
        var titleBox = new TextBox
        {
            PlaceholderText = AppInfoService.AppName,
            Text = settings.CustomTitle,
            Width = 200,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        titleBox.TextChanged += (_, _) =>
        {
            settings.CustomTitle = titleBox.Text;
            SettingsService.Instance.Save();
            App.Instance.ApplyAppearance();
        };
        titleStack.Children.Add(titleBox);
        titleStack.Children.Add(UiHelpers.Hint(LocalizationService.Tr("Settings.CustomTitle.Hint")));
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphEdit,
            "Settings.CustomTitle", "Settings.CustomTitle.Sub", titleStack));
    }

    // =====================================================================
    // 数据
    // =====================================================================
    public static void BuildData(Window owner, StackPanel panel)
    {
        var settings = SettingsService.Instance.Settings;

        // 当前数据目录
        var currentStack = new StackPanel { Spacing = 8 };
        var currentPath = new TextBlock
        {
            Text = DataPathService.DataRoot,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var openButton = new Button { Content = LocalizationService.Tr("Settings.Data.OpenFolder") };
        openButton.Click += (_, _) => UiHelpers.OpenFolder(DataPathService.DataRoot);
        currentStack.Children.Add(currentPath);
        currentStack.Children.Add(openButton);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphFolder,
            "Settings.Data.CurrentDir", "Settings.Data.CurrentDir.Sub", currentStack));

        // 修改数据目录
        var changeStack = new StackPanel { Spacing = 8 };
        var dirRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var dirBox = new TextBox
        {
            MinWidth = 360,
            PlaceholderText = LocalizationService.Tr("Settings.Data.NewDirPlaceholder"),
            Text = ""
        };
        var pickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        pickButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(owner, DataPathService.DataRoot);
            if (!string.IsNullOrWhiteSpace(picked)) dirBox.Text = picked;
        };
        dirRow.Children.Add(dirBox);
        dirRow.Children.Add(pickButton);
        changeStack.Children.Add(dirRow);
        changeStack.Children.Add(UiHelpers.Hint(LocalizationService.Tr("Settings.Data.ChangeHint")));

        var applyButton = new Button
        {
            Content = LocalizationService.Tr("Settings.Data.MigrateButton"),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        applyButton.Click += async (_, _) =>
        {
            var root = panel.XamlRoot;
            var target = dirBox.Text.Trim();
            if (target.Length == 0)
            {
                await AdminService.ShowMessageAsync(root,
                    LocalizationService.Tr("Common.Error"),
                    LocalizationService.Tr("Settings.Data.DirEmpty"));
                return;
            }

            // 权限检查：目标目录不可写且当前不是管理员时，提示提权
            if (!AdminService.IsDirectoryWritable(target) && !AdminService.IsAdmin())
            {
                await AdminService.RequireAdminAsync(root, "change-data-dir", target);
                return;
            }

            var confirmed = await AdminService.ConfirmAsync(root,
                LocalizationService.Tr("Settings.Data.MigrateTitle"),
                string.Format(LocalizationService.Tr("Settings.Data.MigrateConfirm"),
                    DataPathService.DataRoot, target),
                LocalizationService.Tr("Settings.Data.MigrateButton"),
                LocalizationService.Tr("Common.Cancel"));
            if (!confirmed) return;

            if (!DataPathService.TryChangeDataDirectory(target, out var error))
            {
                var message = error.StartsWith("Settings.", StringComparison.Ordinal)
                    ? LocalizationService.Tr(error)
                    : error;
                await AdminService.ShowMessageAsync(root, LocalizationService.Tr("Common.Error"), message);
                return;
            }

            var restart = await AdminService.ConfirmAsync(root,
                LocalizationService.Tr("Settings.Data.MigratedTitle"),
                LocalizationService.Tr("Settings.Data.MigratedMessage"),
                LocalizationService.Tr("Settings.Data.RestartNow"),
                LocalizationService.Tr("Common.Later"));
            if (restart) App.Instance.RestartApplication();
        };
        changeStack.Children.Add(applyButton);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphData,
            "Settings.Data.ChangeDir", "Settings.Data.ChangeDir.Sub", changeStack));

        // ---------- Java 安装目录 ----------
        var javaDir = string.IsNullOrWhiteSpace(settings.JavaInstallDir)
            ? JavaService.DefaultInstallDir
            : settings.JavaInstallDir.Trim();
        var javaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var javaBox = new TextBox { MinWidth = 380, Text = javaDir };
        var javaPickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        javaPickButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(owner, javaBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) javaBox.Text = picked;
        };
        javaBox.TextChanged += (_, _) =>
        {
            var value = javaBox.Text.Trim();
            if (settings.JavaInstallDir == value) return;
            settings.JavaInstallDir = value;
            SettingsService.Instance.Save();
        };
        javaBox.LostFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(javaBox.Text))
                javaBox.Text = JavaService.DefaultInstallDir;
        };
        javaRow.Children.Add(javaBox);
        javaRow.Children.Add(javaPickButton);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphFolder,
            "Settings.Data.JavaDir", "Settings.Data.JavaDir.Sub", javaRow));

        // ---------- MySQL 安装目录（带实时特殊字符校验） ----------
        var mySqlDefaultDir = MySqlService.DefaultInstallDir;
        var mySqlDefaultValid = InstallPathValidator.IsValid(mySqlDefaultDir, out _);
        var configuredMySqlDir = settings.MySqlInstallDir?.Trim() ?? "";
        var mySqlInitialText = configuredMySqlDir.Length > 0
            ? configuredMySqlDir
            : mySqlDefaultValid ? mySqlDefaultDir : "";

        var mySqlContainer = new StackPanel { Spacing = 6 };
        var mySqlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var mySqlBox = new TextBox
        {
            MinWidth = 380,
            Text = mySqlInitialText,
            PlaceholderText = LocalizationService.Tr("Settings.Data.MySqlDirPlaceholder")
        };
        var mySqlError = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
            Visibility = Visibility.Collapsed
        };

        void ValidateMySqlDir(bool save)
        {
            var value = mySqlBox.Text.Trim();
            if (value.Length == 0)
            {
                if (!mySqlDefaultValid)
                {
                    mySqlError.Text = LocalizationService.Tr("Settings.Data.MySqlDefaultInvalid");
                    mySqlError.Visibility = Visibility.Visible;
                }
                else
                {
                    mySqlError.Visibility = Visibility.Collapsed;
                }
                if (save && !string.IsNullOrEmpty(settings.MySqlInstallDir))
                {
                    settings.MySqlInstallDir = "";
                    SettingsService.Instance.Save();
                }
                return;
            }

            if (!InstallPathValidator.IsValid(value, out var errorKey))
            {
                mySqlError.Text = LocalizationService.Tr(errorKey);
                mySqlError.Visibility = Visibility.Visible;
                return; // 无效路径不保存
            }

            mySqlError.Visibility = Visibility.Collapsed;

            if (!save) return;
            // 和默认目录一致时保存为空串（默认目录有效时才动态跟随 exe）
            var stored = mySqlDefaultValid &&
                         value.Equals(mySqlDefaultDir, StringComparison.OrdinalIgnoreCase)
                ? ""
                : value;
            if (settings.MySqlInstallDir == stored) return;
            settings.MySqlInstallDir = stored;
            SettingsService.Instance.Save();
        }

        var mySqlPickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        mySqlPickButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(owner, mySqlBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) mySqlBox.Text = picked;
        };
        mySqlBox.TextChanged += (_, _) => ValidateMySqlDir(save: true);
        mySqlBox.LostFocus += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(mySqlBox.Text) && mySqlDefaultValid)
            {
                mySqlBox.Text = mySqlDefaultDir;
                return;
            }
            ValidateMySqlDir(save: false);
        };
        mySqlRow.Children.Add(mySqlBox);
        mySqlRow.Children.Add(mySqlPickButton);
        mySqlContainer.Children.Add(mySqlRow);
        mySqlContainer.Children.Add(mySqlError);
        ValidateMySqlDir(save: false);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphFolder,
            "Settings.Data.MySqlDir", "Settings.Data.MySqlDir.Sub", mySqlContainer));

        // ---------- PostgreSQL / Redis 安装目录 ----------
        AddDbInstallDirCard(
            "Settings.Data.PostgreSqlDir", "Settings.Data.PostgreSqlDir.Sub",
            "PostgreSQL",
            () => settings.PostgreSqlInstallDir,
            value => { settings.PostgreSqlInstallDir = value; SettingsService.Instance.Save(); },
            () => PostgreSqlService.DefaultInstallDir);

        AddDbInstallDirCard(
            "Settings.Data.RedisDir", "Settings.Data.RedisDir.Sub",
            "Redis",
            () => settings.RedisInstallDir,
            value => { settings.RedisInstallDir = value; SettingsService.Instance.Save(); },
            () => RedisService.DefaultInstallDir);

        AddDbInstallDirCard(
            "Settings.Data.NginxDir", "Settings.Data.NginxDir.Sub",
            "Nginx",
            () => settings.NginxInstallDir,
            value => { settings.NginxInstallDir = value; SettingsService.Instance.Save(); },
            () => NginxService.DefaultInstallDir);

        AddDbInstallDirCard(
            "Settings.Data.MinioDir", "Settings.Data.MinioDir.Sub",
            "MinIO",
            () => settings.MinioInstallDir,
            value => { settings.MinioInstallDir = value; SettingsService.Instance.Save(); },
            () => MinioService.DefaultInstallDir);

        void AddDbInstallDirCard(
            string titleKey, string subKey, string displayName,
            Func<string> getStored, Action<string> setStored, Func<string> getDefaultDir)
        {
            var defaultDir = getDefaultDir();
            var defaultValid = InstallPathValidator.IsValid(defaultDir, out _);
            var stored = getStored()?.Trim() ?? "";
            var initialText = stored.Length > 0 ? stored : defaultValid ? defaultDir : "";

            var container = new StackPanel { Spacing = 6 };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var box = new TextBox
            {
                MinWidth = 380,
                Text = initialText,
                PlaceholderText = string.Format(
                    LocalizationService.Tr("Settings.Data.DbDirPlaceholder"), displayName)
            };
            var error = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
                Visibility = Visibility.Collapsed
            };

            void Validate(bool save)
            {
                var value = box.Text.Trim();
                if (value.Length == 0)
                {
                    if (!defaultValid)
                    {
                        error.Text = string.Format(
                            LocalizationService.Tr("Settings.Data.DbDirDefaultInvalid"), displayName);
                        error.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        error.Visibility = Visibility.Collapsed;
                    }
                    if (save && !string.IsNullOrEmpty(getStored()))
                        setStored("");
                    return;
                }

                if (!InstallPathValidator.IsValid(value, out var errorKey))
                {
                    error.Text = LocalizationService.Tr(errorKey);
                    error.Visibility = Visibility.Visible;
                    return;
                }

                error.Visibility = Visibility.Collapsed;
                if (!save) return;
                var next = defaultValid &&
                           value.Equals(defaultDir, StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : value;
                if (getStored() != next) setStored(next);
            }

            var pickButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
            pickButton.Click += async (_, _) =>
            {
                var picked = await UiHelpers.PickFolderAsync(owner, box.Text.Trim());
                if (!string.IsNullOrWhiteSpace(picked)) box.Text = picked;
            };
            box.TextChanged += (_, _) => Validate(save: true);
            box.LostFocus += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(box.Text) && defaultValid)
                {
                    box.Text = defaultDir;
                    return;
                }
                Validate(save: false);
            };
            row.Children.Add(box);
            row.Children.Add(pickButton);
            container.Children.Add(row);
            container.Children.Add(error);
            Validate(save: false);
            panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphFolder, titleKey, subKey, container));
        }
    }

    // =====================================================================
    // 关于
    // =====================================================================
    public static void BuildAbout(Window owner, StackPanel panel)
    {
        // 顶部 Logo + 名称 + 版本
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Margin = new Thickness(0, 0, 0, 16)
        };
        var logo = new Image { Width = 48, Height = 48 };
        _ = LoadLogoAsync(logo);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = AppInfoService.AppName,
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        info.Children.Add(new TextBlock
        {
            Text = "v" + AppInfoService.Version,
            FontSize = 13,
            Opacity = 0.7
        });
        header.Children.Add(logo);
        header.Children.Add(info);
        panel.Children.Add(header);

        // 项目地址
        var websiteContent = new StackPanel { Spacing = 8 };
        websiteContent.Children.Add(new TextBlock
        {
            Text = AppInfoService.GitHubUrl,
            FontSize = 13,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap
        });
        var openButton = new Button { Content = LocalizationService.Tr("About.OpenWebsite") };
        openButton.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = AppInfoService.GitHubUrl,
                    UseShellExecute = true
                });
            }
            catch { /* 忽略 */ }
        };
        websiteContent.Children.Add(openButton);
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphGlobe,
            "About.Website", "About.Website.Sub", websiteContent));

        // 应用更新
        var updateContent = new StackPanel { Spacing = 8 };
        updateContent.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("About.Update.Current"), "v" + AppInfoService.Version),
            Opacity = 0.8
        });

        var progressText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        var progressPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        progressPanel.Children.Add(progressText);
        progressPanel.Children.Add(progressBar);

        var checkButton = new Button { Content = LocalizationService.Tr("About.Update.Check") };
        updateContent.Children.Add(checkButton);
        updateContent.Children.Add(progressPanel);

        string? downloadedPath = null;
        ReleaseInfo? latestRelease = null;

        checkButton.Click += async (_, _) =>
        {
            var root = panel.XamlRoot;

            // 已经下载完成：点击即重启应用更新
            if (!string.IsNullOrEmpty(downloadedPath))
            {
                try
                {
                    UpdateService.Instance.ApplyAndRestart(downloadedPath, UpdateApplyKind.Manual, latestRelease);
                }
                catch (Exception ex)
                {
                    await AdminService.ShowMessageAsync(root, LocalizationService.Tr("Common.Error"), ex.Message);
                }
                return;
            }

            checkButton.IsEnabled = false;
            checkButton.Content = LocalizationService.Tr("About.Update.Checking");
            try
            {
                var result = await UpdateService.Instance.CheckAsync();
                if (!result.Success || !result.HasUpdate || result.Latest == null)
                {
                    await AdminService.ShowMessageAsync(root,
                        LocalizationService.Tr("About.Update.LatestTitle"),
                        string.Format(LocalizationService.Tr("About.Update.LatestMessage"), "v" + AppInfoService.Version));
                    return;
                }

                latestRelease = result.Latest;
                var notes = UpdateService.BuildReleaseNotesText(result);

                var notesDialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = string.Format(LocalizationService.Tr("About.Update.FoundTitle"), latestRelease.Tag),
                    Content = new ScrollViewer
                    {
                        MaxHeight = 320,
                        Content = new TextBlock
                        {
                            Text = notes,
                            TextWrapping = TextWrapping.Wrap
                        }
                    },
                    PrimaryButtonText = LocalizationService.Tr("About.Update.UpdateNow"),
                    CloseButtonText = LocalizationService.Tr("About.Update.Later"),
                    DefaultButton = ContentDialogButton.Primary
                };

                if (await notesDialog.ShowAsync() != ContentDialogResult.Primary) return;

                progressPanel.Visibility = Visibility.Visible;
                progressBar.Value = 0;
                progressText.Text = "0%";
                var progress = new Progress<double>(value =>
                {
                    progressBar.Value = value * 100;
                    progressText.Text = $"{value * 100:0.0}%";
                });

                try
                {
                    var path = await UpdateService.Instance.DownloadAsync(
                        latestRelease.DownloadUrl, progress, CancellationToken.None, latestRelease.VersionText);
                    downloadedPath = path;
                    progressBar.Value = 100;
                    progressText.Text = LocalizationService.Tr("About.Update.DownloadComplete");
                    checkButton.Content = LocalizationService.Tr("About.Update.Restart");
                }
                catch (Exception ex)
                {
                    progressText.Text = string.Format(LocalizationService.Tr("About.Update.DownloadFailed"), ex.Message);
                }
            }
            finally
            {
                checkButton.IsEnabled = true;
                if (downloadedPath == null)
                    checkButton.Content = LocalizationService.Tr("About.Update.Check");
            }
        };
        panel.Children.Add(UiHelpers.MakeCard(UiHelpers.GlyphSync,
            "About.Update", "About.Update.Sub", updateContent));
    }

    private static async Task LoadLogoAsync(Image image)
    {
        var bitmap = await IconHelper.LoadEmbeddedBitmapAsync(IconHelper.LogoPngResource);
        if (bitmap != null) image.Source = bitmap;
    }
}
