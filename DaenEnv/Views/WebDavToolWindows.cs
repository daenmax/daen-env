using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Views;

/// <summary>WebDAV 常用配置子窗口：端口、监听地址、IPv6、访问路径、允许匿名只读访问</summary>
public sealed class WebDavCommonConfigWindow : ToolWindowBase
{
    public WebDavCommonConfigWindow(Action? onChanged)
        : base(string.Format(LocalizationService.Tr("FileServer.CommonConfig.Title"), "WebDAV"),
            IconHelper.IconWebDavResource, 640, 600)
    {
        var service = WebDavService.Instance;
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
        var bindCombo = FileServerWindowHelpers.CreateBindCombo(service.BindAddress, allowLocalhostName: true);
        var ipv6Check = new CheckBox
        {
            Content = LocalizationService.Tr("Bind.Ipv6"),
            IsChecked = service.BindIpv6
        };
        var pathPrefixBox = new TextBox
        {
            Text = service.PathPrefix,
            PlaceholderText = LocalizationService.Tr("WebDav.Config.PathPrefixPlaceholder")
        };
        var anonymousCheck = new CheckBox
        {
            Content = LocalizationService.Tr("FileServer.Config.AnonymousReadOnly"),
            IsChecked = service.AllowAnonymousReadOnly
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
        AddField("WebDav.Config.PathPrefix", pathPrefixBox);
        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("WebDav.Config.PathPrefixHint")));
        form.Children.Add(anonymousCheck);
        form.Children.Add(FileServerWindowHelpers.Hint(LocalizationService.Tr("FileServer.Config.Hint")));

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            if (!int.TryParse(portBox.Text.Trim(), out var port) || !FileServerUtils.IsValidPort(port))
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("FileServer.Config.PortInvalid"), false);
                return;
            }

            var bind = FileServerWindowHelpers.GetSelectedBind(bindCombo);
            var pathPrefix = pathPrefixBox.Text.Trim();
            if (!WebDavService.TryNormalizePathPrefix(pathPrefix, out var normalizedPrefix))
            {
                FileServerWindowHelpers.SetStatus(status, LocalizationService.Tr("WebDav.Config.PathPrefixInvalid"), false);
                return;
            }
            var bindIpv6 = ipv6Check.IsChecked == true;
            var anonymous = anonymousCheck.IsChecked == true;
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
                    service.UpdateCommonConfig(port, bind, bindIpv6, anonymous, normalizedPrefix);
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
