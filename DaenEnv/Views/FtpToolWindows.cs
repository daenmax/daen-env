using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Views;

/// <summary>FTP 常用配置子窗口：端口、监听地址、最大连接数、空闲超时、被动模式端口范围</summary>
public sealed class FtpCommonConfigWindow : ToolWindowBase
{
    public FtpCommonConfigWindow(Action? onChanged)
        : base(string.Format(LocalizationService.Tr("FileServer.CommonConfig.Title"), "FTP"),
            IconHelper.IconFtpResource, 640, 660)
    {
        var service = FtpService.Instance;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var portBox = new TextBox
        {
            Text = service.Port.ToString(),
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var bindCombo = FileServerWindowHelpers.CreateBindCombo(service.BindAddress, allowLocalhostName: false);
        var ipv6Check = new CheckBox
        {
            Content = LocalizationService.Tr("Bind.Ipv6"),
            IsChecked = service.BindIpv6
        };
        var maxConnectionsCombo = FileServerWindowHelpers.CreateFixedCombo(
            service.MaxConnections.ToString(), "10", "50", "100", "200", "500", "1000");
        var idleTimeoutCombo = FileServerWindowHelpers.CreateFixedCombo(
            service.IdleTimeoutSeconds.ToString(), "0", "60", "300", "600", "1800", "3600");
        var pasvMinBox = new TextBox
        {
            Text = service.PasvMinPort.ToString(),
            Width = 120,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var pasvMaxBox = new TextBox
        {
            Text = service.PasvMaxPort.ToString(),
            Width = 120,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        var form = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 12, 0) };
        void AddField(string labelKey, FrameworkElement control)
        {
            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(FileServerWindowHelpers.Label(LocalizationService.Tr(labelKey)));
            stack.Children.Add(control);
            form.Children.Add(stack);
        }

        AddField("FileServer.Config.Port", portBox);
        AddField("FileServer.Config.Bind", bindCombo);
        form.Children.Add(ipv6Check);
        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.Config.Ipv6Hint")));
        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.Config.BindHint")));
        AddField("FileServer.Config.MaxConnections", maxConnectionsCombo);
        AddField("FileServer.Config.IdleTimeout", idleTimeoutCombo);

        var pasvRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        pasvRow.Children.Add(pasvMinBox);
        pasvRow.Children.Add(new TextBlock
        {
            Text = "~",
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.7
        });
        pasvRow.Children.Add(pasvMaxBox);
        AddField("FileServer.Config.PasvRange", pasvRow);

        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.Config.Hint")));

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            if (!int.TryParse(portBox.Text.Trim(), out var port) || !FileServerUtils.IsValidPort(port))
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.Config.PortInvalid"), false);
                return;
            }
            if (!int.TryParse(maxConnectionsCombo.SelectedItem as string, out var maxConnections) ||
                maxConnections < FtpDefaults.MinMaxConnections || maxConnections > FtpDefaults.MaxMaxConnections)
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.Config.MaxConnectionsInvalid"), false);
                return;
            }
            if (!int.TryParse(idleTimeoutCombo.SelectedItem as string, out var idleTimeout) ||
                idleTimeout < FtpDefaults.MinIdleTimeoutSeconds || idleTimeout > FtpDefaults.MaxIdleTimeoutSeconds)
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.Config.TimeoutInvalid"), false);
                return;
            }
            if (!int.TryParse(pasvMinBox.Text.Trim(), out var pasvMin) ||
                !int.TryParse(pasvMaxBox.Text.Trim(), out var pasvMax) ||
                !FileServerUtils.IsValidPort(pasvMin) || !FileServerUtils.IsValidPort(pasvMax) ||
                pasvMin > pasvMax)
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.Config.PasvInvalid"), false);
                return;
            }

            var bind = FileServerWindowHelpers.GetSelectedBind(bindCombo);
            var bindIpv6 = ipv6Check.IsChecked == true;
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
                    service.UpdateCommonConfig(port, bind, bindIpv6, maxConnections, idleTimeout, pasvMin, pasvMax);
                }
                catch (Exception ex)
                {
                    FileServerWindowHelpers.SetStatus(status, FileServerWindowHelpers.MapError(ex), false);
                    if (wasRunning)
                    {
                        try { await Task.Run(() => service.StartAsync()); } catch { /* 忽略 */ }
                    }
                    onChanged?.Invoke();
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
                            string.Format(LocalizationService.Tr("FileServer.Config.RestartFailed"),
                                FileServerWindowHelpers.MapError(ex)), false);
                        onChanged?.Invoke();
                        return;
                    }
                }

                FileServerWindowHelpers.SetStatus(status,
                    LocalizationService.Tr(wasRunning ? "FileServer.Config.SavedApplied" : "FileServer.Config.Saved"), true);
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
