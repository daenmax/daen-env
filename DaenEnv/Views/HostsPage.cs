using System.Text;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - HOST 页面：
/// - 展示系统 hosts 文件路径与内容；
/// - 备份管理：新建备份（必须输入备份名，文件名为 hosts_备份名）、恢复备份、查看、删除。
/// </summary>
public sealed class HostsPage : UserControl
{
    private StackPanel _contentPanel = null!;
    private TextBlock _status = null!;
    private TextBox? _hostsBox;
    private bool _busy;

    public HostsPage()
    {
        BuildUi();
    }

    public void RefreshNow()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            App.RunOnUi(RefreshNow);
            return;
        }
        RefreshAll();
    }

    public void RefreshLocalization()
    {
        BuildUi();
        RefreshAll();
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.Hosts"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Hosts.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        _contentPanel = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 16, 0) };
        scroller.Content = _contentPanel;
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);
        Content = root;
    }

    private void RefreshAll()
    {
        if (_contentPanel == null) return;
        _contentPanel.Children.Clear();
        var service = HostsService.Instance;

        _status = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        // ===== 当前 hosts 文件 =====
        var infoCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var infoStack = new StackPanel { Spacing = 8 };
        infoStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Hosts.CurrentFile"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = service.HostsPath,
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });

        var infoButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var saveButton = new Button { Content = LocalizationService.Tr("Hosts.Save") };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            saveButton.Style = accent as Style;
        saveButton.Click += async (_, _) => await SaveHostsAsync();
        var refreshButton = new Button { Content = LocalizationService.Tr("Common.Refresh") };
        refreshButton.Click += (_, _) => RefreshAll();
        var openFolderButton = new Button { Content = LocalizationService.Tr("Hosts.Action.OpenFolder") };
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(service.HostsPath);
        var copyPathButton = new Button { Content = LocalizationService.Tr("Hosts.Action.CopyPath") };
        copyPathButton.Click += (_, _) => CopyText(service.HostsPath);
        infoButtons.Children.Add(saveButton);
        infoButtons.Children.Add(refreshButton);
        infoButtons.Children.Add(openFolderButton);
        infoButtons.Children.Add(copyPathButton);
        infoButtons.Children.Add(_status);
        infoStack.Children.Add(infoButtons);
        infoStack.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Hosts.EditHint")));

        string hostsText;
        try { hostsText = service.ReadHostsText(); }
        catch (Exception ex)
        {
            hostsText = NginxUiHelpers.DescribeError(ex);
        }
        var hostBox = new TextBox
        {
            IsReadOnly = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Height = 260,
            PlaceholderText = LocalizationService.Tr("Hosts.Empty"),
            Text = hostsText
        };
        _hostsBox = hostBox;
        ScrollViewer.SetVerticalScrollBarVisibility(hostBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(hostBox, ScrollBarVisibility.Auto);
        infoStack.Children.Add(hostBox);
        infoCard.Child = infoStack;
        _contentPanel.Children.Add(infoCard);

        // ===== 备份管理 =====
        var backupCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var backupStack = new StackPanel { Spacing = 8 };
        var backupHeader = new Grid();
        backupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        backupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        backupHeader.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Hosts.Backup.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var backupButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var createButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("Hosts.Backup.Create") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accentBackup))
            createButton.Style = accentBackup as Style;
        createButton.Click += async (_, _) => await CreateBackupAsync();
        var openBackupDir = new Button { Content = LocalizationService.Tr("Hosts.Backup.OpenDir") };
        openBackupDir.Click += (_, _) => UiHelpers.OpenFolder(service.BackupsDir);
        backupButtons.Children.Add(createButton);
        backupButtons.Children.Add(openBackupDir);
        Grid.SetColumn(backupButtons, 1);
        backupHeader.Children.Add(backupButtons);
        backupStack.Children.Add(backupHeader);
        backupStack.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Hosts.Backup.Hint")));

        List<HostsBackupInfo> backups;
        try { backups = service.ListBackups(); }
        catch (Exception ex)
        {
            backups = new List<HostsBackupInfo>();
            backupStack.Children.Add(new TextBlock
            {
                Text = NginxUiHelpers.DescribeError(ex),
                FontSize = 12,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (backups.Count == 0)
        {
            backupStack.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Hosts.Backup.Empty"),
                FontSize = 13,
                Opacity = 0.65,
                Margin = new Thickness(0, 16, 0, 16),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        else
        {
            var listPanel = new StackPanel { Spacing = 4 };
            foreach (var backup in backups)
                listPanel.Children.Add(BuildBackupRow(backup));
            backupStack.Children.Add(listPanel);
        }

        backupCard.Child = backupStack;
        _contentPanel.Children.Add(backupCard);
    }

    private UIElement BuildBackupRow(HostsBackupInfo backup)
    {
        var transparent = new SolidColorBrush(Colors.Transparent);
        var row = new Border
        {
            Background = transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameRow.Children.Add(new TextBlock
        {
            Text = backup.Name,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        nameRow.Children.Add(new TextBlock
        {
            Text = backup.FileName,
            FontSize = 12,
            Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center
        });
        info.Children.Add(nameRow);
        info.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("Hosts.Backup.RowMeta"),
                backup.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss"), FormatSize(backup.Size)),
            FontSize = 12,
            Opacity = 0.7
        });
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var restoreButton = new Button
        {
            Content = LocalizationService.Tr("Hosts.Backup.Restore"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        restoreButton.Click += async (_, _) => await RestoreBackupAsync(backup);
        var deleteButton = new Button
        {
            Content = LocalizationService.Tr("Hosts.Backup.Delete"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        deleteButton.Click += async (_, _) => await DeleteBackupAsync(backup);
        actions.Children.Add(restoreButton);
        actions.Children.Add(deleteButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;
        NginxUiHelpers.StyleListRow(row);

        var menu = new MenuFlyout();
        var restoreItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Hosts.Backup.Menu.Restore") };
        restoreItem.Click += async (_, _) => await RestoreBackupAsync(backup);
        var viewItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Hosts.Backup.Menu.View") };
        viewItem.Click += (_, _) => ViewBackup(backup);
        var copyNameItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Hosts.Backup.Menu.CopyName") };
        copyNameItem.Click += (_, _) => CopyText(backup.FileName);
        var copyPathItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Hosts.Backup.Menu.CopyPath") };
        copyPathItem.Click += (_, _) => CopyText(backup.FilePath);
        var deleteItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Hosts.Backup.Menu.Delete") };
        deleteItem.Click += async (_, _) => await DeleteBackupAsync(backup);
        menu.Items.Add(restoreItem);
        menu.Items.Add(viewItem);
        menu.Items.Add(copyNameItem);
        menu.Items.Add(copyPathItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(deleteItem);
        row.ContextFlyout = menu;
        return row;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    private async Task SaveHostsAsync()
    {
        if (_busy || _hostsBox == null) return;
        var content = _hostsBox.Text;
        var service = HostsService.Instance;
        _busy = true;
        try
        {
            if (!AdminService.IsAdmin() && !service.CanWriteHosts())
            {
                _busy = false;
                await AdminService.RequireAdminAsync(XamlRoot, "save-hosts",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));
                return;
            }

            try
            {
                await Task.Run(() => service.WriteHostsText(content));
            }
            catch (UnauthorizedAccessException)
            {
                _busy = false;
                await AdminService.RequireAdminAsync(XamlRoot, "save-hosts",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));
                return;
            }

            RefreshAll();
            NginxUiHelpers.SetStatus(_status, LocalizationService.Tr("Hosts.Saved"), true);
        }
        catch (Exception ex)
        {
            NginxUiHelpers.SetStatus(_status, NginxUiHelpers.DescribeError(ex), false);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task CreateBackupAsync()
    {
        if (_busy) return;
        var nameBox = new TextBox
        {
            PlaceholderText = LocalizationService.Tr("Hosts.Backup.NamePlaceholder")
        };
        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Hosts.Backup.NameLabel"),
            FontSize = 12,
            Opacity = 0.8
        });
        panel.Children.Add(nameBox);
        panel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Hosts.Backup.NameHint")));
        panel.Children.Add(errorText);

        HostsBackupInfo? created = null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr("Hosts.Backup.CreateTitle"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Hosts.Backup.Create"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            var service = HostsService.Instance;
            if (!service.TryNormalizeBackupName(nameBox.Text, out var normalizedName, out var errorKey))
            {
                args.Cancel = true;
                errorText.Text = LocalizationService.Tr(errorKey);
                errorText.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                created = service.CreateBackup(normalizedName, overwrite: false);
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
        };
        try { await dialog.ShowAsync(); } catch { return; }
        if (created == null) return;

        RefreshAll();
        NginxUiHelpers.SetStatus(_status,
            string.Format(LocalizationService.Tr("Hosts.Backup.Created"), created.FileName), true);
    }

    private async Task RestoreBackupAsync(HostsBackupInfo backup)
    {
        if (_busy) return;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Hosts.Backup.RestoreTitle"),
            string.Format(LocalizationService.Tr("Hosts.Backup.RestoreConfirm"), backup.FileName),
            LocalizationService.Tr("Hosts.Backup.Restore"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        var service = HostsService.Instance;
        if (!AdminService.IsAdmin() && !service.CanWriteHosts())
        {
            // 无权限写入系统 hosts：走提权重启恢复流程
            await AdminService.RequireAdminAsync(XamlRoot, "restore-hosts", backup.FilePath);
            return;
        }

        _busy = true;
        try
        {
            await Task.Run(() => service.RestoreBackupToHosts(backup.FilePath));
            RefreshAll();
            NginxUiHelpers.SetStatus(_status,
                string.Format(LocalizationService.Tr("Hosts.Backup.Restored"), backup.FileName), true);
        }
        catch (UnauthorizedAccessException ex)
        {
            if (AdminService.IsAdmin())
                NginxUiHelpers.SetStatus(_status, NginxUiHelpers.DescribeError(ex), false);
            else
                await AdminService.RequireAdminAsync(XamlRoot, "restore-hosts", backup.FilePath);
        }
        catch (Exception ex)
        {
            NginxUiHelpers.SetStatus(_status, NginxUiHelpers.DescribeError(ex), false);
        }
        finally
        {
            _busy = false;
        }
    }

    private void ViewBackup(HostsBackupInfo backup)
    {
        try
        {
            var text = HostsService.Instance.ReadBackupText(backup.FilePath);
            var title = string.Format(LocalizationService.Tr("Hosts.Backup.ViewTitle"), backup.Name);
            var window = new NginxConfigViewerWindow(title, IconHelper.IconUtilitiesResource,
                backup.FilePath, text);
            window.ActivateAndBringToFront();
        }
        catch (Exception ex)
        {
            _ = NginxUiHelpers.ShowErrorAsync(XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
    }

    private async Task DeleteBackupAsync(HostsBackupInfo backup)
    {
        if (_busy) return;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Hosts.Backup.DeleteTitle"),
            string.Format(LocalizationService.Tr("Hosts.Backup.DeleteConfirm"), backup.FileName),
            LocalizationService.Tr("Hosts.Backup.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;
        try
        {
            HostsService.Instance.DeleteBackup(backup.FilePath);
            RefreshAll();
            NginxUiHelpers.SetStatus(_status,
                string.Format(LocalizationService.Tr("Hosts.Backup.Deleted"), backup.FileName), true);
        }
        catch (Exception ex)
        {
            NginxUiHelpers.SetStatus(_status, NginxUiHelpers.DescribeError(ex), false);
        }
    }

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch { /* 忽略 */ }
    }
}
