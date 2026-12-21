using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - URL Protocol 页面：
/// - 管理当前用户（HKCU\Software\Classes）下注册的自定义 URL 协议；
/// - 支持增（添加协议）/ 删（删除协议）/ 改（编辑协议名、目标程序、附加参数）/ 查（列出全部已注册协议）；
/// - 协议直接注册到目标程序：shell\open\command = "目标程序.exe" [附加参数] "%1"，
///   浏览器/系统打开 protocol:xxx 时会直接启动目标程序并传入完整 URL。
/// </summary>
public sealed class UrlProtocolPage : UserControl
{
    private StackPanel? _listPanel;
    private TextBlock? _emptyText;
    private TextBlock? _status;
    private TextBlock? _listTitle;
    private TextBox? _searchBox;
    private List<UrlProtocolEntry> _protocols = new();
    private string _filterText = "";
    private bool _busy;

    public UrlProtocolPage()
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
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 标题
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 说明
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 工具栏
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 列表

        // ===== 标题 =====
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.UrlProtocol"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("UrlProtocol.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // ===== 说明 =====
        var hint = NginxUiHelpers.Hint(LocalizationService.Tr("UrlProtocol.Hint"));
        hint.Margin = new Thickness(0, 0, 16, 10);
        Grid.SetRow(hint, 1);
        root.Children.Add(hint);

        // ===== 工具栏 =====
        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        _searchBox = new TextBox
        {
            Width = 240,
            Text = _filterText,
            PlaceholderText = LocalizationService.Tr("UrlProtocol.Search.Placeholder")
        };
        _searchBox.TextChanged += (_, _) =>
        {
            _filterText = _searchBox?.Text ?? "";
            ApplyFilter();
        };
        leftTools.Children.Add(_searchBox);
        _status = NginxUiHelpers.Hint("");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Visibility = Visibility.Collapsed;
        leftTools.Children.Add(_status);
        toolbar.Children.Add(leftTools);

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("UrlProtocol.Action.Add") }
                }
            }
        };
        AutomationProperties.SetName(addButton, LocalizationService.Tr("UrlProtocol.Action.Add"));
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            addButton.Style = accent as Style;
        addButton.Click += async (_, _) => await ShowEditDialogAsync(null);
        var refreshButton = new Button { Content = LocalizationService.Tr("Common.Refresh") };
        refreshButton.Click += (_, _) => RefreshAll();
        actionRow.Children.Add(addButton);
        actionRow.Children.Add(refreshButton);
        Grid.SetColumn(actionRow, 1);
        toolbar.Children.Add(actionRow);
        Grid.SetRow(toolbar, 2);
        root.Children.Add(toolbar);

        // ===== 列表卡片 =====
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _listTitle = new TextBlock
        {
            Text = LocalizationService.Tr("UrlProtocol.List.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };
        cardGrid.Children.Add(_listTitle);

        _emptyText = new TextBlock
        {
            Text = LocalizationService.Tr("UrlProtocol.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 36),
            Visibility = Visibility.Collapsed
        };
        _listPanel = new StackPanel { Spacing = 6 };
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
        cardGrid.Children.Add(scroller);
        card.Child = cardGrid;
        Grid.SetRow(card, 3);
        root.Children.Add(card);

        Content = root;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _protocols = UrlProtocolService.ListProtocols();
        ApplyFilter();
    }

    /// <summary>按输入关键词筛选协议列表（匹配协议名、目标程序、附加参数与完整命令）</summary>
    private void ApplyFilter()
    {
        if (_listPanel == null || _emptyText == null || _listTitle == null) return;

        _listPanel.Children.Clear();
        var keyword = _filterText.Trim();
        var filtered = keyword.Length == 0
            ? _protocols
            : _protocols.Where(entry =>
                entry.ProtocolName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                entry.Program.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                entry.ExtraArguments.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                entry.HandlerCommand.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();

        _listTitle.Text = keyword.Length == 0
            ? string.Format(LocalizationService.Tr("UrlProtocol.List.TitleCount"), _protocols.Count)
            : string.Format(LocalizationService.Tr("UrlProtocol.List.TitleFiltered"), filtered.Count, _protocols.Count);

        if (filtered.Count == 0)
        {
            _emptyText.Text = keyword.Length == 0
                ? LocalizationService.Tr("UrlProtocol.Empty")
                : LocalizationService.Tr("UrlProtocol.EmptyFiltered");
            _emptyText.Visibility = Visibility.Visible;
            return;
        }

        _emptyText.Visibility = Visibility.Collapsed;
        foreach (var entry in filtered)
            _listPanel.Children.Add(BuildRow(entry));
    }

    private UIElement BuildRow(UrlProtocolEntry entry)
    {
        var row = new Border { Padding = new Thickness(10, 8, 8, 8) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = entry.ProtocolName,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = UrlProtocolService.BuildExampleUrl(entry.ProtocolName),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
            IsTextSelectionEnabled = true
        });
        info.Children.Add(titleRow);

        info.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("UrlProtocol.Row.Target"),
                string.IsNullOrWhiteSpace(entry.Program)
                    ? LocalizationService.Tr("UrlProtocol.Row.NoProgram")
                    : entry.Program),
            FontSize = 12,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });

        if (!string.IsNullOrWhiteSpace(entry.ExtraArguments))
        {
            info.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("UrlProtocol.Row.Args"), entry.ExtraArguments),
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }

        info.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("UrlProtocol.Row.Command"), entry.HandlerCommand),
            FontSize = 11,
            Opacity = 0.6,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var editButton = new Button
        {
            Content = LocalizationService.Tr("Site.Menu.Edit"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        editButton.Click += async (_, _) => await ShowEditDialogAsync(entry);
        var deleteButton = new Button
        {
            Content = LocalizationService.Tr("Site.Menu.Delete"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        deleteButton.Click += async (_, _) => await DeleteAsync(entry);
        actions.Children.Add(editButton);
        actions.Children.Add(deleteButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        row.Child = grid;
        NginxUiHelpers.StyleListRow(row);
        row.ContextFlyout = BuildMenu(entry);
        row.DoubleTapped += async (_, _) => await ShowEditDialogAsync(entry);
        return row;
    }

    private MenuFlyout BuildMenu(UrlProtocolEntry entry)
    {
        var menu = new MenuFlyout();

        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Edit") };
        edit.Click += async (_, _) => await ShowEditDialogAsync(entry);
        menu.Items.Add(edit);

        var test = new MenuFlyoutItem { Text = LocalizationService.Tr("UrlProtocol.Menu.Test") };
        test.Click += (_, _) => TestProtocol(entry);
        menu.Items.Add(test);

        menu.Items.Add(new MenuFlyoutSeparator());

        var copyName = new MenuFlyoutItem { Text = LocalizationService.Tr("UrlProtocol.Menu.CopyName") };
        copyName.Click += (_, _) => CopyText(entry.ProtocolName);
        menu.Items.Add(copyName);

        var example = UrlProtocolService.BuildExampleUrl(entry.ProtocolName);
        var copyExample = new MenuFlyoutItem { Text = LocalizationService.Tr("UrlProtocol.Menu.CopyExample") };
        copyExample.Click += (_, _) => CopyText(example);
        menu.Items.Add(copyExample);

        if (!string.IsNullOrWhiteSpace(entry.Program))
        {
            var copyProgram = new MenuFlyoutItem { Text = LocalizationService.Tr("UrlProtocol.Menu.CopyProgram") };
            copyProgram.Click += (_, _) => CopyText(entry.Program);
            menu.Items.Add(copyProgram);
        }

        var copyCommand = new MenuFlyoutItem { Text = LocalizationService.Tr("UrlProtocol.Menu.CopyCommand") };
        copyCommand.Click += (_, _) => CopyText(entry.HandlerCommand);
        menu.Items.Add(copyCommand);

        menu.Items.Add(new MenuFlyoutSeparator());

        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteAsync(entry);
        menu.Items.Add(delete);
        return menu;
    }

    private void TestProtocol(UrlProtocolEntry entry)
    {
        var url = UrlProtocolService.BuildExampleUrl(entry.ProtocolName);
        try
        {
            UrlProtocolService.OpenUrl(url);
            SetStatus(string.Format(LocalizationService.Tr("UrlProtocol.TestStarted"), url), true);
        }
        catch (Exception ex)
        {
            SetStatus(string.Format(LocalizationService.Tr("UrlProtocol.TestFailed"),
                NginxUiHelpers.DescribeMessage(ex.Message)), false);
        }
    }

    private async Task DeleteAsync(UrlProtocolEntry entry)
    {
        if (_busy) return;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("UrlProtocol.Delete.Title"),
            string.Format(LocalizationService.Tr("UrlProtocol.Delete.Confirm"), entry.ProtocolName),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        _busy = true;
        try
        {
            UrlProtocolService.DeleteProtocol(entry.ProtocolName);
            RefreshAll();
            SetStatus(string.Format(LocalizationService.Tr("UrlProtocol.Deleted"), entry.ProtocolName), true);
        }
        catch (Exception ex)
        {
            await ErrorDialogHelper.ShowCopyableAsync(XamlRoot,
                LocalizationService.Tr("UrlProtocol.Error.Title"),
                NginxUiHelpers.DescribeMessage(ex.Message));
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ShowEditDialogAsync(UrlProtocolEntry? existing)
    {
        if (_busy) return;

        var nameBox = new TextBox
        {
            Text = existing?.ProtocolName ?? "",
            PlaceholderText = LocalizationService.Tr("UrlProtocol.Placeholder.Name")
        };
        var programBox = new TextBox
        {
            Text = existing?.Program ?? "",
            PlaceholderText = LocalizationService.Tr("UrlProtocol.Placeholder.Program")
        };
        var browseButton = new Button { Content = LocalizationService.Tr("UrlProtocol.Browse") };
        browseButton.Click += async (_, _) =>
        {
            var picked = await UiHelpers.PickFileAsync(
                App.Instance.MainWindow,
                string.IsNullOrWhiteSpace(programBox.Text) ? null : programBox.Text,
                LocalizationService.Tr("UrlProtocol.BrowseDialog.Title"));
            if (!string.IsNullOrWhiteSpace(picked))
            {
                // 赋值后会触发 programBox.TextChanged，自动刷新预览
                programBox.Text = picked;
            }
        };
        var programRow = new Grid();
        programRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        programRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        programRow.Children.Add(programBox);
        Grid.SetColumn(browseButton, 1);
        browseButton.Margin = new Thickness(6, 0, 0, 0);
        programRow.Children.Add(browseButton);

        var argsBox = new TextBox
        {
            Text = existing?.ExtraArguments ?? "",
            PlaceholderText = LocalizationService.Tr("UrlProtocol.Placeholder.ExtraArgs")
        };

        var previewText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        void UpdatePreview()
        {
            var name = UrlProtocolService.NormalizeProtocolName(nameBox.Text);
            if (name.Length == 0) name = "protocol";
            var program = UrlProtocolService.CleanProgramPath(programBox.Text);
            if (program.Length == 0) program = LocalizationService.Tr("UrlProtocol.Preview.NoProgram");
            var args = argsBox.Text?.Trim() ?? "";
            var command = UrlProtocolService.CleanProgramPath(programBox.Text).Length == 0
                ? "—"
                : UrlProtocolService.BuildHandlerCommand(programBox.Text, args);
            previewText.Text =
                string.Format(LocalizationService.Tr("UrlProtocol.Preview.Example"),
                    UrlProtocolService.BuildExampleUrl(name)) + "\n" +
                string.Format(LocalizationService.Tr("UrlProtocol.Preview.Target"), program) + "\n" +
                string.Format(LocalizationService.Tr("UrlProtocol.Preview.Command"), command);
        }

        nameBox.TextChanged += (_, _) => UpdatePreview();
        programBox.TextChanged += (_, _) => UpdatePreview();
        argsBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var previewBorder = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush
                : null,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = previewText
        };

        var form = new StackPanel { Spacing = 10, MinWidth = 480 };
        form.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("UrlProtocol.Field.Name"), nameBox));
        form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("UrlProtocol.Hint.Name")));
        form.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("UrlProtocol.Field.Program"), programRow));
        form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("UrlProtocol.Hint.Program")));
        form.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("UrlProtocol.Field.ExtraArgs"), argsBox));
        form.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("UrlProtocol.Hint.Args")));
        form.Children.Add(previewBorder);
        form.Children.Add(errorText);

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr(existing == null
                ? "UrlProtocol.Dialog.AddTitle"
                : "UrlProtocol.Dialog.EditTitle"),
            Content = new ScrollViewer
            {
                Content = form,
                MaxHeight = 560,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                UrlProtocolService.SaveProtocol(nameBox.Text, programBox.Text, argsBox.Text,
                    existing?.ProtocolName);
                saved = true;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeMessage(ex.Message);
                errorText.Visibility = Visibility.Visible;
            }
        };

        try { await dialog.ShowAsync(); } catch { return; }
        if (saved)
        {
            RefreshAll();
            var savedName = UrlProtocolService.NormalizeProtocolName(nameBox.Text);
            SetStatus(string.Format(LocalizationService.Tr("UrlProtocol.Saved"), savedName), true);
        }
    }

    private void SetStatus(string text, bool success)
    {
        if (_status == null) return;
        _status.Text = text;
        _status.Foreground = new SolidColorBrush(success ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        _status.Visibility = Visibility.Visible;
    }

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text ?? "");
            Clipboard.SetContent(package);
        }
        catch
        {
            // 复制失败忽略
        }
    }
}
