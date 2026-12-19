using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 静态网站 Location 管理子窗口：
/// - 列表展示该站点所有 Location，支持添加 / 编辑 / 复制 / 上移 / 下移 / 删除 / 查看站点配置；
/// - 右上角（添加弹窗内）可切换“自定义 location”直接输入完整 location 配置；
/// - 所有操作前都会检查 Nginx 是否已启动；保存后自动 nginx -t 校验并重载，失败回滚。
/// </summary>
public sealed class SiteLocationWindow : ToolWindowBase
{
    private readonly string _installPath;
    private readonly string _siteId;
    private readonly Action? _onChanged;
    private readonly DispatcherQueueTimer _pollTimer;

    private readonly TextBlock _summaryText;
    private readonly TextBlock _runningHint;
    private readonly TextBlock _status;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _emptyText;
    private readonly Button _addButton;
    private readonly Button _editButton;
    private readonly Button _deleteButton;

    private NginxSite? _site;
    private string? _selectedLocationId;
    private bool _busy;

    public SiteLocationWindow(string installPath, string siteId, Action? onChanged)
        : base(BuildTitle(installPath, siteId), IconHelper.IconSiteResource, 940, 620)
    {
        _installPath = installPath;
        _siteId = siteId;
        _onChanged = onChanged;
        _site = NginxService.Instance.GetSite(installPath, siteId);

        _runningHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        _summaryText = new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.82
        };

        _status = NginxUiHelpers.Hint("");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(6, 0, 0, 0);
        _status.Visibility = Visibility.Collapsed;

        // ===== 顶部站点摘要 =====
        var headerCard = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush
                : null,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var headerStack = new StackPanel { Spacing = 4 };
        headerStack.Children.Add(_summaryText);
        headerStack.Children.Add(_runningHint);
        headerCard.Child = headerStack;

        // ===== 工具栏 =====
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 10)
        };
        _addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("Location.Action.Add") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _addButton.Style = accent as Style;
        _addButton.Click += async (_, _) => await AddLocationAsync();

        _editButton = new Button { Content = LocalizationService.Tr("Site.Menu.Edit") };
        _editButton.Click += async (_, _) =>
        {
            var loc = FindSelected();
            if (loc != null) await EditLocationAsync(loc);
        };

        _deleteButton = new Button { Content = LocalizationService.Tr("Site.Menu.Delete") };
        _deleteButton.Click += async (_, _) =>
        {
            var loc = FindSelected();
            if (loc != null) await DeleteLocationAsync(loc);
        };

        var viewSiteButton = new Button { Content = LocalizationService.Tr("Location.Action.ViewSiteConfig") };
        viewSiteButton.Click += async (_, _) => await ViewSiteConfigAsync();

        toolbar.Children.Add(_addButton);
        toolbar.Children.Add(_editButton);
        toolbar.Children.Add(_deleteButton);
        toolbar.Children.Add(viewSiteButton);
        toolbar.Children.Add(_status);

        // ===== Location 列表 =====
        var listCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var listGrid = new Grid();
        listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listGrid.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Location.List.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("Location.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 32, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _listPanel = new StackPanel { Spacing = 4 };
        var listContent = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        listContent.Children.Add(_emptyText);
        listContent.Children.Add(_listPanel);
        var scroller = new ScrollViewer
        {
            Content = listContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Grid.SetRow(scroller, 1);
        listGrid.Children.Add(scroller);
        listCard.Child = listGrid;

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.Children.Add(headerCard);
        Grid.SetRow(toolbar, 1);
        BodyRoot.Children.Add(toolbar);
        Grid.SetRow(listCard, 2);
        BodyRoot.Children.Add(listCard);

        _pollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _pollTimer.Interval = TimeSpan.FromSeconds(2);
        _pollTimer.Tick += (_, _) => UpdateRunningHint();
        _pollTimer.Start();
        Closed += (_, _) => _pollTimer.Stop();

        RefreshAll();
    }

    private static string BuildTitle(string installPath, string siteId)
    {
        var site = NginxService.Instance.GetSite(installPath, siteId);
        var name = site?.DisplayHost ?? siteId;
        return string.Format(LocalizationService.Tr("Location.Window.Title"), name);
    }

    private void UpdateRunningHint()
    {
        var running = NginxService.Instance.IsRunning(_installPath);
        _runningHint.Text = LocalizationService.Tr(running
            ? "Location.Running.Ok"
            : "Location.Running.Stopped");
        _runningHint.Foreground = new SolidColorBrush(running
            ? ColorRunning
            : ColorWarning);
    }

    private void RefreshAll()
    {
        var running = NginxService.Instance.IsRunning(_installPath);
        _runningHint.Text = LocalizationService.Tr(running
            ? "Location.Running.Ok"
            : "Location.Running.Stopped");
        _runningHint.Foreground = new SolidColorBrush(running ? ColorRunning : ColorWarning);

        _site = NginxService.Instance.GetSite(_installPath, _siteId);
        if (_site != null)
        {
            _summaryText.Text = string.Format(LocalizationService.Tr("Location.Summary"),
                _site.DisplayHost, _site.Port, _site.MatchPath,
                _site.RootDirectory, _site.IndexFiles);
        }
        else
        {
            _summaryText.Text = LocalizationService.Tr("Nginx.Site.NotFound");
        }

        RefreshList();
    }

    private void RefreshList()
    {
        var locations = _site?.Locations ?? new List<NginxLocation>();
        if (_selectedLocationId != null &&
            !locations.Any(l => l.Id.Equals(_selectedLocationId, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedLocationId = null;
        }

        _listPanel.Children.Clear();
        _emptyText.Visibility = locations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var loc in locations)
            _listPanel.Children.Add(BuildRow(loc));
        UpdateToolbarState();
    }

    private void UpdateToolbarState()
    {
        var hasSelection = FindSelected() != null;
        _editButton.IsEnabled = hasSelection;
        _deleteButton.IsEnabled = hasSelection;
    }

    private NginxLocation? FindSelected()
    {
        if (_selectedLocationId == null || _site == null) return null;
        return _site.Locations.FirstOrDefault(l =>
            l.Id.Equals(_selectedLocationId, StringComparison.OrdinalIgnoreCase));
    }

    private UIElement BuildRow(NginxLocation loc)
    {
        var selected = _selectedLocationId != null &&
                       loc.Id.Equals(_selectedLocationId, StringComparison.OrdinalIgnoreCase);
        var transparent = new SolidColorBrush(Colors.Transparent);
        var row = new Border
        {
            Background = selected
                ? GetBrush("SubtleFillColorSecondaryBrush") ?? transparent
                : transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8)
        };

        var stack = new StackPanel { Spacing = 4 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr(GetTypeKey(loc)),
            FontSize = 12,
            Foreground = new SolidColorBrush(GetTypeColor(loc)),
            VerticalAlignment = VerticalAlignment.Center
        });
        top.Children.Add(new TextBlock
        {
            Text = loc.IsCustom ? LocalizationService.Tr("Location.CustomBadge") : loc.MatchPath,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(loc.Remarks))
        {
            top.Children.Add(new TextBlock
            {
                Text = loc.Remarks,
                FontSize = 12,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        stack.Children.Add(top);
        stack.Children.Add(new TextBlock
        {
            Text = BuildSummary(loc),
            FontSize = 12,
            Opacity = 0.78,
            TextWrapping = TextWrapping.Wrap
        });
        row.Child = stack;

        row.Tapped += (_, _) =>
        {
            _selectedLocationId = loc.Id;
            RefreshList();
        };
        row.DoubleTapped += async (_, _) => await EditLocationAsync(loc);

        var menu = BuildRowMenu(loc);
        menu.Opening += (_, _) =>
        {
            _selectedLocationId = loc.Id;
            RefreshList();
        };
        row.ContextFlyout = menu;
        return row;
    }

    private MenuFlyout BuildRowMenu(NginxLocation loc)
    {
        var menu = new MenuFlyout();
        var locations = _site?.Locations ?? new List<NginxLocation>();
        var index = locations.FindIndex(l => l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase));

        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Edit") };
        edit.Click += async (_, _) => await EditLocationAsync(loc);
        menu.Items.Add(edit);

        var duplicate = new MenuFlyoutItem { Text = LocalizationService.Tr("Location.Menu.Duplicate") };
        duplicate.Click += async (_, _) => await DuplicateLocationAsync(loc);
        menu.Items.Add(duplicate);

        var copySnippet = new MenuFlyoutItem { Text = LocalizationService.Tr("Location.Menu.CopyPath") };
        copySnippet.Click += (_, _) => CopyText(loc.IsCustom ? loc.CustomConfig : loc.MatchPath);
        menu.Items.Add(copySnippet);

        menu.Items.Add(new MenuFlyoutSeparator());

        var moveUp = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Location.Menu.MoveUp"),
            IsEnabled = index > 0
        };
        moveUp.Click += async (_, _) => await MoveLocationAsync(loc, -1);
        menu.Items.Add(moveUp);

        var moveDown = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Location.Menu.MoveDown"),
            IsEnabled = index >= 0 && index < locations.Count - 1
        };
        moveDown.Click += async (_, _) => await MoveLocationAsync(loc, 1);
        menu.Items.Add(moveDown);

        menu.Items.Add(new MenuFlyoutSeparator());

        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteLocationAsync(loc);
        menu.Items.Add(delete);
        return menu;
    }

    private static string GetTypeKey(NginxLocation loc) =>
        loc.IsCustom
            ? "Location.Type.Custom"
            : loc.Type switch
            {
                NginxLocationType.StaticFiles => "Location.Type.StaticFiles",
                NginxLocationType.ReverseProxy => "Location.Type.ReverseProxy",
                NginxLocationType.Redirect => "Location.Type.Redirect",
                _ => "Location.Type.StaticFiles"
            };

    private static Windows.UI.Color GetTypeColor(NginxLocation loc)
    {
        if (loc.IsCustom) return Windows.UI.Color.FromArgb(255, 136, 90, 180);
        return loc.Type switch
        {
            NginxLocationType.ReverseProxy => Windows.UI.Color.FromArgb(255, 0, 120, 212),
            NginxLocationType.Redirect => Windows.UI.Color.FromArgb(255, 202, 120, 0),
            _ => Windows.UI.Color.FromArgb(255, 16, 124, 16)
        };
    }

    private static string BuildSummary(NginxLocation loc)
    {
        if (loc.IsCustom)
        {
            var firstLine = loc.CustomConfig
                .Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0) ?? "";
            return string.Format(LocalizationService.Tr("Location.Summary.Custom"), firstLine);
        }

        switch (loc.Type)
        {
            case NginxLocationType.StaticFiles:
            {
                var modeText = loc.RootMode switch
                {
                    NginxRootMode.Root => "root",
                    NginxRootMode.Alias => "alias",
                    _ => LocalizationService.Tr("Location.RootMode.None")
                };
                var rootText = loc.RootMode == NginxRootMode.None ? "" : $" {loc.RootPath}";
                var tryFiles = string.IsNullOrWhiteSpace(loc.TryFiles) ? "-" : loc.TryFiles;
                return string.Format(LocalizationService.Tr("Location.Summary.Static"),
                    modeText, rootText, tryFiles);
            }
            case NginxLocationType.ReverseProxy:
                return string.Format(LocalizationService.Tr("Location.Summary.Proxy"), loc.ForwardUrl);
            case NginxLocationType.Redirect:
                return string.Format(LocalizationService.Tr("Location.Summary.Redirect"),
                    loc.RedirectCode, loc.RedirectUrl);
            default:
                return "";
        }
    }

    private async Task<bool> EnsureRunningAsync()
    {
        if (NginxService.Instance.IsRunning(_installPath)) return true;

        var dialog = new ContentDialog
        {
            XamlRoot = BodyRoot.XamlRoot,
            Title = LocalizationService.Tr("Nginx.NotRunning.Title"),
            Content = new TextBlock
            {
                Text = LocalizationService.Tr("Site.NginxNotRunning.Tip"),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = LocalizationService.Tr("Site.StartNginx"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return false;

        try
        {
            _busy = true;
            await Task.Run(() => NginxService.Instance.StartAsync(_installPath));
            return NginxService.Instance.IsRunning(_installPath);
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("FileServer.StartFailedTitle"), NginxUiHelpers.DescribeError(ex));
            return false;
        }
        finally
        {
            _busy = false;
            RefreshAll();
        }
    }

    private async Task AddLocationAsync()
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;

        var dialog = new LocationEditDialog(this, BodyRoot.XamlRoot, null);
        await dialog.ShowAsync();
        if (dialog.Result == null) return;

        var next = (_site?.Locations ?? new List<NginxLocation>())
            .Select(l => l.Clone()).ToList();
        next.Add(dialog.Result);
        await SaveLocationsAsync(next, "Location.Saved");
    }

    private async Task EditLocationAsync(NginxLocation loc)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;

        var fresh = _site?.Locations.FirstOrDefault(l =>
            l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase)) ?? loc;
        var dialog = new LocationEditDialog(this, BodyRoot.XamlRoot, fresh);
        await dialog.ShowAsync();
        if (dialog.Result == null) return;

        var next = (_site?.Locations ?? new List<NginxLocation>())
            .Select(l => l.Clone()).ToList();
        var index = next.FindIndex(l => l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        next[index] = dialog.Result;
        await SaveLocationsAsync(next, "Location.Saved");
    }

    private async Task DuplicateLocationAsync(NginxLocation loc)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;

        var next = (_site?.Locations ?? new List<NginxLocation>())
            .Select(l => l.Clone()).ToList();
        var index = next.FindIndex(l => l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        var copy = next[index].Clone();
        copy.Id = "";
        next.Insert(index + 1, copy);
        await SaveLocationsAsync(next, "Location.Saved");
    }

    private async Task DeleteLocationAsync(NginxLocation loc)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;

        var name = loc.IsCustom
            ? LocalizationService.Tr("Location.Type.Custom")
            : loc.MatchPath;
        var confirmed = await AdminService.ConfirmAsync(BodyRoot.XamlRoot,
            LocalizationService.Tr("Location.Delete.Title"),
            string.Format(LocalizationService.Tr("Location.Delete.Confirm"), name),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        var next = (_site?.Locations ?? new List<NginxLocation>())
            .Where(l => !l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Clone()).ToList();
        await SaveLocationsAsync(next, "Location.Saved");
    }

    private async Task MoveLocationAsync(NginxLocation loc, int offset)
    {
        if (_busy) return;
        if (!await EnsureRunningAsync()) return;

        var next = (_site?.Locations ?? new List<NginxLocation>())
            .Select(l => l.Clone()).ToList();
        var index = next.FindIndex(l => l.Id.Equals(loc.Id, StringComparison.OrdinalIgnoreCase));
        var target = index + offset;
        if (index < 0 || target < 0 || target >= next.Count) return;
        (next[index], next[target]) = (next[target], next[index]);
        await SaveLocationsAsync(next, "Location.Saved");
    }

    private async Task SaveLocationsAsync(List<NginxLocation> next, string successKey)
    {
        try
        {
            _busy = true;
            var warning = await NginxService.Instance.SaveSiteLocationsAsync(_installPath, _siteId, next);
            _site = NginxService.Instance.GetSite(_installPath, _siteId) ?? _site;
            RefreshList();
            UpdateRunningHint();
            _onChanged?.Invoke();
            NginxUiHelpers.SetStatus(_status, LocalizationService.Tr(successKey), true);
            if (!string.IsNullOrWhiteSpace(warning))
            {
                await AdminService.ShowMessageAsync(BodyRoot.XamlRoot,
                    LocalizationService.Tr("Nginx.Hosts.WarningTitle"),
                    string.Format(LocalizationService.Tr("Nginx.Hosts.WarningMessage"), warning));
            }
        }
        catch (Exception ex)
        {
            _site = NginxService.Instance.GetSite(_installPath, _siteId) ?? _site;
            RefreshList();
            await NginxUiHelpers.ShowErrorAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ViewSiteConfigAsync()
    {
        if (!await EnsureRunningAsync()) return;
        try
        {
            var text = NginxService.Instance.GetSiteConfigText(_installPath, _siteId);
            var path = NginxService.Instance.GetSiteConfigPath(_installPath, _siteId);
            var title = string.Format(LocalizationService.Tr("Site.ConfigView.Title"),
                _site?.DisplayHost ?? _siteId);
            var window = new NginxConfigViewerWindow(title, IconHelper.IconSiteResource, path, text);
            window.ActivateAndBringToFront();
        }
        catch (Exception ex)
        {
            await NginxUiHelpers.ShowErrorAsync(BodyRoot.XamlRoot,
                LocalizationService.Tr("Common.Error"), NginxUiHelpers.DescribeError(ex));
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

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static readonly Windows.UI.Color ColorRunning = Windows.UI.Color.FromArgb(255, 16, 124, 16);
    private static readonly Windows.UI.Color ColorWarning = Windows.UI.Color.FromArgb(255, 180, 95, 0);
}
