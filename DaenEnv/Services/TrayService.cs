using System.Drawing;
using System.Reflection;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Services;

/// <summary>
/// 托盘服务（H.NotifyIcon.WinUI）：
/// - 双击托盘图标：显示/隐藏主窗口；
/// - 右键菜单：显示/隐藏软件、设置、关于我们、分隔线、退出。
/// </summary>
public sealed class TrayService : IDisposable
{
    private const int TrayMenuItemWidth = 170;
    private const int MaxIconCreateAttempts = 10;

    private Window? _hostWindow;
    private TaskbarIcon? _trayIcon;
    private MenuFlyout? _menuFlyout;

    public void Initialize()
    {
        // 替换 Windows 旧版通知图标缓存（升级后避免通知里显示旧 Logo）
        IconHelper.RefreshNotificationIconCache();

        // 1x1 隐藏窗口作为 TaskbarIcon 的 XAML 宿主
        _hostWindow = new Window();
        _hostWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(1, 1));
        _hostWindow.AppWindow.IsShownInSwitchers = false;

        var grid = new Grid();
        _hostWindow.Content = grid;

        _menuFlyout = BuildMenu();
        _menuFlyout.ShouldConstrainToRootBounds = false;

        _trayIcon = new TaskbarIcon
        {
            ToolTipText = AppInfoService.GetDisplayTitle(),
            ContextMenuMode = ContextMenuMode.SecondWindow,
            MenuActivation = PopupActivationMode.None,
            NoLeftClickDelay = true,
            ContextFlyout = _menuFlyout
        };

        _trayIcon.DoubleClickCommand = new RelayCommand(App.Instance.ToggleMainWindow);
        _trayIcon.RightClickCommand = new RelayCommand(ShowMenuAtCursor);

        grid.Children.Add(_trayIcon);
        _hostWindow.Activate();
        _hostWindow.AppWindow.Hide();

        _ = CreateIconWithRetryAsync();
    }

    private async Task CreateIconWithRetryAsync()
    {
        var icon = IconHelper.LoadEmbeddedIcon(IconHelper.LogoIcoResource);
        for (var attempt = 1; attempt <= MaxIconCreateAttempts; attempt++)
        {
            try
            {
                if (_trayIcon == null) return;
                if (icon != null) _trayIcon.Icon = icon;
                _trayIcon.ForceCreate();
                return;
            }
            catch
            {
                if (attempt == MaxIconCreateAttempts) return;
                await Task.Delay(2000);
            }
        }
    }

    private MenuFlyout BuildMenu()
    {
        var flyout = new MenuFlyout();

        var showHideItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Tray.ShowHide"),
            Width = TrayMenuItemWidth,
            Icon = new FontIcon { Glyph = "\uE890", FontSize = 16 }
        };
        showHideItem.Click += (_, _) =>
        {
            _menuFlyout?.Hide();
            App.Instance.ToggleMainWindow();
        };
        flyout.Items.Add(showHideItem);

        var settingsItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Tray.Settings"),
            Width = TrayMenuItemWidth,
            Icon = new FontIcon { Glyph = "\uE713", FontSize = 16 }
        };
        settingsItem.Click += (_, _) =>
        {
            _menuFlyout?.Hide();
            App.Instance.ShowSettingsWindow();
        };
        flyout.Items.Add(settingsItem);

        var aboutItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Tray.About"),
            Width = TrayMenuItemWidth,
            Icon = new FontIcon { Glyph = "\uE946", FontSize = 16 }
        };
        aboutItem.Click += (_, _) =>
        {
            _menuFlyout?.Hide();
            App.Instance.ShowAboutPage();
        };
        flyout.Items.Add(aboutItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var exitItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Tray.Exit"),
            Width = TrayMenuItemWidth,
            Icon = new FontIcon { Glyph = "\uE7E8", FontSize = 16 }
        };
        exitItem.Click += (_, _) =>
        {
            _menuFlyout?.Hide();
            App.Instance.ExitApplication();
        };
        flyout.Items.Add(exitItem);

        return flyout;
    }

    private void ShowMenuAtCursor()
    {
        if (_trayIcon == null) return;
        if (GetCursorPos(out var cursor))
        {
            _trayIcon.ShowContextMenu(new System.Drawing.Point(cursor.X, cursor.Y));
        }
    }

    public void RefreshLocalization()
    {
        if (_menuFlyout == null) return;
        var items = _menuFlyout.Items.OfType<MenuFlyoutItem>().ToList();
        if (items.Count >= 4)
        {
            items[0].Text = LocalizationService.Tr("Tray.ShowHide");
            items[1].Text = LocalizationService.Tr("Tray.Settings");
            items[2].Text = LocalizationService.Tr("Tray.About");
            items[3].Text = LocalizationService.Tr("Tray.Exit");
        }
        if (_trayIcon != null) _trayIcon.ToolTipText = AppInfoService.GetDisplayTitle();
    }

    public void RefreshTooltip()
    {
        if (_trayIcon != null) _trayIcon.ToolTipText = AppInfoService.GetDisplayTitle();
    }

    public void ShowNotification(string title, string message)
    {
        try
        {
            _trayIcon?.ShowNotification(title, message, NotificationIcon.Info);
        }
        catch
        {
            // 通知失败不阻塞
        }
    }

    public void Dispose()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
        try { _hostWindow?.Close(); } catch { /* 忽略 */ }
        _hostWindow = null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private struct POINT
    {
        public int X;
        public int Y;
    }
}
