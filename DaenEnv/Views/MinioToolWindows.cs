using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>
/// MinIO 常用配置子窗口：
/// 监听地址、API 端口、控制台端口、数据目录、访问账号/密钥；
/// 保存时校验，如服务正在运行会自动停止 → 保存 → 重启。
/// </summary>
public sealed class MinioCommonConfigWindow : ToolWindowBase
{
    public MinioCommonConfigWindow(Action? onChanged)
        : base(LocalizationService.Tr("Minio.Config.Title"), IconHelper.IconMinioResource, 680, 780)
    {
        var service = MinioService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        // ===== 表单控件 =====
        var bindCombo = FileServerWindowHelpers.CreateBindCombo(service.BindAddress, allowLocalhostName: true);
        var apiPortBox = new TextBox
        {
            Text = service.ApiPort.ToString(),
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var consolePortBox = new TextBox
        {
            Text = service.ConsolePort.ToString(),
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var dataDirBox = new TextBox
        {
            Text = service.DataDirectory,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var chooseButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        chooseButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(this, dataDirBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) dataDirBox.Text = picked;
        };
        var defaultButton = new Button { Content = LocalizationService.Tr("FileServer.RootDir.UseDefault") };
        defaultButton.Click += (_, _) => dataDirBox.Text = service.DefaultDataDirectory;

        var dataDirRow = new Grid();
        dataDirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dataDirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dataDirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dataDirRow.Children.Add(dataDirBox);
        Grid.SetColumn(chooseButton, 1);
        chooseButton.Margin = new Thickness(8, 0, 0, 0);
        dataDirRow.Children.Add(chooseButton);
        Grid.SetColumn(defaultButton, 2);
        defaultButton.Margin = new Thickness(8, 0, 0, 0);
        dataDirRow.Children.Add(defaultButton);

        var accessKeyBox = new TextBox
        {
            Text = service.AccessKey,
            Width = 240,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var secretKeyBox = new TextBox
        {
            Text = service.SecretKey,
            Width = 240,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        // ===== 表单布局（右侧留出滚动条空间） =====
        var form = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0) };
        void AddField(string labelKey, FrameworkElement control, string? hint = null)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            if (!string.IsNullOrEmpty(hint))
                stack.Children.Add(FileServerWindowHelpers.Hint(hint));
            form.Children.Add(stack);
        }

        AddField("FileServer.Config.Bind", bindCombo,
            LocalizationService.Tr("Minio.Config.BindHint"));
        AddField("Minio.Config.ApiPort", apiPortBox);
        AddField("Minio.Config.ConsolePort", consolePortBox,
            LocalizationService.Tr("Minio.Config.PortsHint"));
        AddField("Minio.Config.DataDir", dataDirRow,
            string.Format(LocalizationService.Tr("Minio.Config.DataDirHint"), service.DefaultDataDirectory));
        AddField("Minio.Config.AccessKey", accessKeyBox,
            LocalizationService.Tr("Minio.Config.CredentialsHint"));
        AddField("Minio.Config.SecretKey", secretKeyBox);
        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("Minio.Config.Hint")));

        // ===== 保存 =====
        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            if (!int.TryParse(apiPortBox.Text.Trim(), out var apiPort) ||
                !FileServerUtils.IsValidPort(apiPort))
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.PortInvalid"), false);
                return;
            }
            if (!int.TryParse(consolePortBox.Text.Trim(), out var consolePort) ||
                !FileServerUtils.IsValidPort(consolePort))
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.PortInvalid"), false);
                return;
            }
            if (apiPort == consolePort)
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.PortsSame"), false);
                return;
            }

            var accessKey = accessKeyBox.Text.Trim();
            if (accessKey.Length < MinioDefaults.MinAccessKeyLength)
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.AccessKeyTooShort"), false);
                return;
            }
            var secretKey = secretKeyBox.Text.Trim();
            if (secretKey.Length < MinioDefaults.MinSecretKeyLength)
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.SecretKeyTooShort"), false);
                return;
            }

            var dataDirInput = dataDirBox.Text.Trim();
            if (dataDirInput.Length > 0 && !MinioService.TryNormalizeDataDirectory(dataDirInput, out _))
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("Minio.Config.DataDirInvalid"), false);
                return;
            }

            var bind = FileServerWindowHelpers.GetSelectedBind(bindCombo);
            var wasRunning = service.IsRunning;
            saveButton.IsEnabled = false;
            try
            {
                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        LocalizationService.Tr("MySql.Status.Stopping"), null);
                    await Task.Run(service.StopAsync);
                }

                try
                {
                    service.UpdateCommonConfig(
                        bind, apiPort, consolePort, dataDirInput, accessKey, secretKey);
                }
                catch (Exception ex)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        NginxUiHelpers.DescribeError(ex), false);
                    if (wasRunning)
                    {
                        try { await Task.Run(service.StartAsync); } catch { /* 忽略 */ }
                    }
                    onChanged?.Invoke();
                    return;
                }

                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        LocalizationService.Tr("MySql.Status.Starting"), null);
                    try
                    {
                        await Task.Run(service.StartAsync);
                    }
                    catch (Exception ex)
                    {
                        FileServerWindowHelpers.SetStatus(status,
                            string.Format(LocalizationService.Tr("Minio.Config.RestartFailed"),
                                NginxUiHelpers.DescribeError(ex)), false);
                        onChanged?.Invoke();
                        return;
                    }
                }

                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr(wasRunning ? "Minio.Config.SavedApplied" : "Minio.Config.Saved"),
                    true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                FileServerWindowHelpers.SetStatus(status, NginxUiHelpers.DescribeError(ex), false);
                onChanged?.Invoke();
            }
            finally
            {
                saveButton.IsEnabled = true;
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

/// <summary>MinIO 原始 JSON 配置文件编辑窗口（保存时校验，运行中自动停止→保存→重启）</summary>
public sealed class MinioRawConfigWindow : ToolWindowBase
{
    public MinioRawConfigWindow(Action? onChanged)
        : base(LocalizationService.Tr("Minio.ConfigFile.Title"), IconHelper.IconMinioResource, 820, 650)
    {
        var service = MinioService.Instance;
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
        editor.Text = service.GetRawConfigText();
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Disabled);

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            var content = editor.Text;
            if (string.IsNullOrWhiteSpace(content))
            {
                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("FileServer.ConfigFile.Empty"), false);
                return;
            }

            var wasRunning = service.IsRunning;
            saveButton.IsEnabled = false;
            try
            {
                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        LocalizationService.Tr("MySql.Status.Stopping"), null);
                    await Task.Run(service.StopAsync);
                }

                try
                {
                    service.SaveRawConfigText(content);
                }
                catch (Exception ex)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        string.Format(LocalizationService.Tr("FileServer.ConfigFile.Invalid"),
                            NginxUiHelpers.DescribeError(ex)), false);
                    if (wasRunning)
                    {
                        try { await Task.Run(service.StartAsync); } catch { /* 忽略 */ }
                    }
                    onChanged?.Invoke();
                    return;
                }

                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        LocalizationService.Tr("MySql.Status.Starting"), null);
                    try
                    {
                        await Task.Run(service.StartAsync);
                    }
                    catch (Exception ex)
                    {
                        FileServerWindowHelpers.SetStatus(status,
                            string.Format(LocalizationService.Tr("FileServer.ConfigFile.RestartFailed"),
                                NginxUiHelpers.DescribeError(ex)), false);
                        onChanged?.Invoke();
                        return;
                    }
                }

                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr("FileServer.ConfigFile.Saved"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                FileServerWindowHelpers.SetStatus(status, NginxUiHelpers.DescribeError(ex), false);
                onChanged?.Invoke();
            }
            finally
            {
                saveButton.IsEnabled = true;
            }
        };

        var openDirButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openDirButton.Click += (_, _) => UiHelpers.OpenFolder(service.ConfigPath);

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        bottom.Children.Add(saveButton);
        bottom.Children.Add(openDirButton);
        bottom.Children.Add(status);

        var hint = FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.ConfigFile.Hint"));
        hint.Margin = new Thickness(0, 0, 0, 8);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(hint);
        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);
        Grid.SetRow(bottom, 2);
        BodyRoot.Children.Add(bottom);
    }
}

/// <summary>MinIO 日志窗口（读取 data\logs\minio.log，支持刷新/打开目录/清空）</summary>
public sealed class MinioLogWindow : ToolWindowBase
{
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;
    private readonly TextBlock _status;

    public MinioLogWindow()
        : base(LocalizationService.Tr("Minio.Log.Title"), IconHelper.IconMinioResource, 820, 600)
    {
        var service = MinioService.Instance;

        _pathText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _status = FileServerWindowHelpers.Hint("");
        _status.Margin = new Thickness(0, 8, 0, 0);
        _status.Visibility = Visibility.Collapsed;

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
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(service.LogPath);
        var clearButton = new Button { Content = LocalizationService.Tr("FileServer.Log.Clear") };
        clearButton.Click += async (_, _) =>
        {
            var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("FileServer.Log.Clear.Title"),
                LocalizationService.Tr("FileServer.Log.Clear.Confirm"),
                LocalizationService.Tr("FileServer.Log.Clear"),
                LocalizationService.Tr("Common.Cancel"));
            if (!confirmed) return;
            service.ClearLog();
            LoadLog();
            _status.Text = LocalizationService.Tr("FileServer.Log.Cleared");
            _status.Visibility = Visibility.Visible;
        };

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttonRow.Children.Add(refreshButton);
        buttonRow.Children.Add(openFolderButton);
        buttonRow.Children.Add(clearButton);
        buttonRow.Children.Add(_status);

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
        var service = MinioService.Instance;
        _pathText.Text = string.Format(
            LocalizationService.Tr("MySql.Log.Path"), service.LogPath);
        var text = service.ReadLogTail(200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("MySql.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}
