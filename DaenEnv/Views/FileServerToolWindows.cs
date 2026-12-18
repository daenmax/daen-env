using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>文件服务器子窗口通用小工具</summary>
internal static class FileServerWindowHelpers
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

    /// <summary>把服务层异常消息（可能为语言键）转换为本地化文本</summary>
    public static string MapError(Exception ex)
    {
        var message = ex.Message;
        if (message.StartsWith("FileServer.", StringComparison.Ordinal)) return LocalizationService.Tr(message);
        return message;
    }

    /// <summary>创建监听地址下拉框（127.0.0.1 / 可选 localhost / 0.0.0.0 / 局域网 IPv4）</summary>
    public static ComboBox CreateBindCombo(string? current, bool allowLocalhostName)
    {
        var options = new List<(string Value, string Label)>();
        void Add(string value, string label)
        {
            if (options.Any(o => o.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) return;
            options.Add((value, label));
        }

        Add(FileServerDefaults.BindLocalhostIpv4, LocalizationService.Tr("FileServer.Bind.Localhost"));
        if (allowLocalhostName)
            Add(FileServerDefaults.BindLocalhostName, LocalizationService.Tr("FileServer.Bind.LocalhostName"));
        Add(FileServerDefaults.BindAll, LocalizationService.Tr("FileServer.Bind.All"));

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ua.Address)) continue;
                    var ip = ua.Address.ToString();
                    Add(ip, string.Format(LocalizationService.Tr("Bind.Option.Lan"), ip));
                }
            }
        }
        catch
        {
            // 枚举网卡失败时只保留基础选项
        }

        var currentValue = current?.Trim() ?? "";
        if (currentValue.Length > 0 &&
            !options.Any(o => o.Value.Equals(currentValue, StringComparison.OrdinalIgnoreCase)))
        {
            Add(currentValue, string.Format(LocalizationService.Tr("Bind.Option.Current"), currentValue));
        }

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        ComboBoxItem? selected = null;
        foreach (var (value, label) in options)
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            combo.Items.Add(item);
            if (selected == null && value.Equals(currentValue, StringComparison.OrdinalIgnoreCase))
                selected = item;
        }
        combo.SelectedItem = selected ?? combo.Items.FirstOrDefault();
        return combo;
    }

    /// <summary>创建固定选项下拉框（当前值不在列表时自动追加，避免丢失已有配置）</summary>
    public static ComboBox CreateFixedCombo(string? current, params string[] options)
    {
        var list = new List<string>();
        foreach (var option in options)
        {
            if (string.IsNullOrWhiteSpace(option)) continue;
            if (!list.Any(x => x.Equals(option, StringComparison.OrdinalIgnoreCase)))
                list.Add(option);
        }
        var currentValue = current?.Trim() ?? "";
        if (currentValue.Length > 0 &&
            !list.Any(x => x.Equals(currentValue, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(currentValue);
        }

        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = list };
        combo.SelectedItem = list.FirstOrDefault(x => x.Equals(currentValue, StringComparison.OrdinalIgnoreCase))
                             ?? list.FirstOrDefault();
        return combo;
    }

    /// <summary>获取监听地址下拉框当前值</summary>
    public static string GetSelectedBind(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? FileServerDefaults.BindLocalhostIpv4;
}

/// <summary>文件服务器原始 JSON 配置文件子窗口（FTP / WebDAV 共用）</summary>
public sealed class FileServerRawConfigWindow : ToolWindowBase
{
    public FileServerRawConfigWindow(IFileServerService service, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("FileServer.ConfigFile.Title"), service.ProtocolName),
            service.IconResource, 820, 650)
    {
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
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.ConfigFile.Empty"), false);
                return;
            }

            var wasRunning = service.IsRunning;
            saveButton.IsEnabled = false;
            try
            {
                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Status.Stopping"), null);
                    await Task.Run(() => service.StopAsync());
                }

                try
                {
                    service.SaveRawConfigText(content);
                }
                catch (Exception ex)
                {
                    FileServerWindowHelpers.SetStatus(status,
                        string.Format(LocalizationService.Tr("FileServer.ConfigFile.Invalid"),
                            FileServerWindowHelpers.MapError(ex)), false);
                    // 配置未改动，恢复原先运行状态
                    if (wasRunning)
                    {
                        try { await Task.Run(() => service.StartAsync()); } catch { /* 忽略 */ }
                    }
                    return;
                }

                if (wasRunning)
                {
                    FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("MySql.Status.Starting"), null);
                    try
                    {
                        await Task.Run(() => service.StartAsync());
                    }
                    catch (Exception ex)
                    {
                        FileServerWindowHelpers.SetStatus(status,
                            string.Format(LocalizationService.Tr("FileServer.ConfigFile.RestartFailed"),
                                FileServerWindowHelpers.MapError(ex)), false);
                        onChanged?.Invoke();
                        return;
                    }
                }

                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.ConfigFile.Saved"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                FileServerWindowHelpers.SetStatus(status, FileServerWindowHelpers.MapError(ex), false);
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

/// <summary>文件服务器根目录管理子窗口（FTP / WebDAV 共用）</summary>
public sealed class FileServerRootDirWindow : ToolWindowBase
{
    public FileServerRootDirWindow(IFileServerService service, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("FileServer.RootDir.Title"), service.ProtocolName),
            service.IconResource, 680, 380)
    {
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var pathBox = new TextBox
        {
            Text = service.RootDirectory,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var chooseButton = new Button { Content = LocalizationService.Tr("Common.ChooseFolder") };
        chooseButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFolderAsync(this, pathBox.Text.Trim());
            if (!string.IsNullOrWhiteSpace(picked)) pathBox.Text = picked;
        };
        var defaultButton = new Button { Content = LocalizationService.Tr("FileServer.RootDir.UseDefault") };
        defaultButton.Click += (_, _) => pathBox.Text = service.DefaultRootDirectory;

        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(pathBox);
        Grid.SetColumn(chooseButton, 1);
        chooseButton.Margin = new Thickness(8, 0, 0, 0);
        pathRow.Children.Add(chooseButton);
        Grid.SetColumn(defaultButton, 2);
        defaultButton.Margin = new Thickness(8, 0, 0, 0);
        pathRow.Children.Add(defaultButton);

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += (_, _) =>
        {
            var input = pathBox.Text.Trim();
            if (input.Length == 0)
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.RootDir.Empty"), false);
                return;
            }
            try
            {
                service.SetRootDirectory(input);
                pathBox.Text = service.RootDirectory;
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.RootDir.Saved"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                FileServerWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("FileServer.RootDir.Invalid"),
                        FileServerWindowHelpers.MapError(ex)), false);
            }
        };

        var openButton = new Button { Content = LocalizationService.Tr("FileServer.Action.OpenRoot") };
        openButton.Click += (_, _) => UiHelpers.OpenFolder(service.RootDirectory);

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.RootDir.Hint")));
        panel.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr("FileServer.RootDir.Current")));
        panel.Children.Add(pathRow);
        panel.Children.Add(FileServerWindowHelpers.Hint(
            string.Format(LocalizationService.Tr("FileServer.RootDir.DefaultHint"), service.DefaultRootDirectory)));
        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttonRow.Children.Add(saveButton);
        buttonRow.Children.Add(openButton);
        panel.Children.Add(buttonRow);
        panel.Children.Add(status);
        BodyRoot.Children.Add(panel);
    }
}

/// <summary>文件服务器日志子窗口（FTP / WebDAV 共用）</summary>
public sealed class FileServerLogWindow : ToolWindowBase
{
    private readonly IFileServerService _service;
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;
    private readonly TextBlock _status;

    public FileServerLogWindow(IFileServerService service)
        : base(string.Format(LocalizationService.Tr("FileServer.Log.Title"), service.ProtocolName),
            service.IconResource, 800, 600)
    {
        _service = service;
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
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(_service.LogPath);
        var clearButton = new Button { Content = LocalizationService.Tr("FileServer.Log.Clear") };
        clearButton.Click += async (_, _) =>
        {
            var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("FileServer.Log.Clear.Title"),
                LocalizationService.Tr("FileServer.Log.Clear.Confirm"),
                LocalizationService.Tr("FileServer.Log.Clear"),
                LocalizationService.Tr("Common.Cancel"));
            if (!confirmed) return;
            _service.ClearLog();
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
        _pathText.Text = string.Format(LocalizationService.Tr("MySql.Log.Path"), _service.LogPath);
        var text = _service.ReadLogTail(200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("MySql.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}
