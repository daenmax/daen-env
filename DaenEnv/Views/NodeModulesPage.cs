using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - node_modules 删除页面：
/// 支持拖入 node_modules 文件夹（或包含它的项目文件夹），使用内置 .NET 递归删除：
/// 不依赖 npm / rimraf，支持超长路径、只读文件，遇到目录联接/符号链接只删除链接本身。
/// </summary>
public sealed class NodeModulesPage : UserControl
{
    private StackPanel _contentPanel = null!;
    private TextBlock _dropPathText = null!;
    private TextBlock _statusText = null!;
    private ProgressBar _progressBar = null!;
    private Button _deleteButton = null!;
    private Button _cancelButton = null!;
    private Button _chooseButton = null!;

    private string? _targetPath;
    private string _errorText = "";
    private bool _busy;
    private CancellationTokenSource? _cts;

    public NodeModulesPage()
    {
        BuildUi();
    }

    public void RefreshNow()
    {
    }

    public void RefreshLocalization()
    {
        BuildUi();
        UpdateTargetUi();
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
            Text = LocalizationService.Tr("Page.NodeModules"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("NodeModules.Subtitle"),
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

        // ===== 拖放区域 =====
        var dropCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var dropStack = new StackPanel { Spacing = 10 };
        dropStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("NodeModules.DropTitle"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        var dropZone = new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            MinHeight = 120
        };
        var dropInner = new StackPanel
        {
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        dropInner.Children.Add(UiHelpers.Icon(UiHelpers.GlyphFolder, 30));
        dropInner.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("NodeModules.DropHint"),
            FontSize = 13,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        _dropPathText = new TextBlock
        {
            Text = LocalizationService.Tr("NodeModules.NoSelection"),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        dropInner.Children.Add(_dropPathText);
        _chooseButton = new Button
        {
            Content = LocalizationService.Tr("NodeModules.Action.Choose"),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _chooseButton.Click += async (_, _) => await ChooseFolderAsync();
        dropInner.Children.Add(_chooseButton);
        dropZone.Child = dropInner;
        // 管理员权限下 WinUI 的 OLE 拖放会被 UIPI 拦截，改用窗口级 WM_DROPFILES（WindowDropHelper）
        if (!AdminService.IsAdmin())
        {
            dropZone.AllowDrop = true;
            dropZone.DragOver += OnDragOver;
            dropZone.Drop += OnDrop;
        }
        dropStack.Children.Add(dropZone);

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _deleteButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphDelete, 14),
                    new TextBlock { Text = LocalizationService.Tr("NodeModules.Action.Delete") }
                }
            },
            Style = (Style)Application.Current.Resources["DangerActionButtonStyle"]
        };
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _cancelButton = new Button
        {
            Content = LocalizationService.Tr("Common.Cancel"),
            IsEnabled = false,
            Visibility = Visibility.Collapsed
        };
        _cancelButton.Click += (_, _) =>
        {
            try { _cts?.Cancel(); } catch { /* 忽略 */ }
        };
        actionRow.Children.Add(_deleteButton);
        actionRow.Children.Add(_cancelButton);
        dropStack.Children.Add(actionRow);

        _progressBar = new ProgressBar
        {
            IsIndeterminate = true,
            Height = 4,
            Visibility = Visibility.Collapsed
        };
        dropStack.Children.Add(_progressBar);
        _statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        dropStack.Children.Add(_statusText);
        dropCard.Child = dropStack;
        _contentPanel.Children.Add(dropCard);

        // ===== 方案说明 =====
        var infoCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var infoStack = new StackPanel { Spacing = 6 };
        infoStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("NodeModules.Info.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        infoStack.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("NodeModules.Info.Body")));
        infoCard.Child = infoStack;
        _contentPanel.Children.Add(infoCard);

        Content = root;
        UpdateTargetUi();
    }

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private void UpdateTargetUi()
    {
        if (_dropPathText == null) return;
        _dropPathText.Text = string.IsNullOrEmpty(_targetPath)
            ? LocalizationService.Tr("NodeModules.NoSelection")
            : _targetPath;
        _deleteButton.IsEnabled = !_busy && !string.IsNullOrEmpty(_targetPath);
        _chooseButton.IsEnabled = !_busy;
    }

    private void SetTarget(string? path)
    {
        _errorText = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            _targetPath = null;
            UpdateTargetUi();
            return;
        }
        try
        {
            _targetPath = NodeModulesService.ResolveTarget(path);
        }
        catch (Exception ex)
        {
            _targetPath = null;
            _errorText = NginxUiHelpers.DescribeError(ex is InvalidOperationException ? ex : new InvalidOperationException(ex.Message));
        }
        UpdateTargetUi();
        if (!string.IsNullOrEmpty(_errorText))
        {
            SetStatus(LocalizationService.Tr("NodeModules.InvalidTitle"), _errorText, false);
        }
        else if (!string.IsNullOrEmpty(_targetPath))
        {
            SetStatus(LocalizationService.Tr("NodeModules.Selected"), _targetPath, true);
        }
    }

    private void SetStatus(string title, string message, bool success)
    {
        if (_statusText == null) return;
        _statusText.Text = string.IsNullOrEmpty(message) ? title : $"{title}\n{message}";
        _statusText.Foreground = new SolidColorBrush(success ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        _statusText.Visibility = Visibility.Visible;
    }

    /// <summary>处理窗口级 WM_DROPFILES 拖入的路径（管理员权限模式）</summary>
    public void HandleDroppedPaths(IReadOnlyList<string> paths)
    {
        if (_busy || paths.Count == 0) return;
        var path = paths[0];
        if (!Directory.Exists(path))
        {
            SetStatus(LocalizationService.Tr("NodeModules.InvalidTitle"),
                LocalizationService.Tr("NodeModules.DropFolderOnly"), false);
            return;
        }
        SetTarget(path);
    }

    private async Task ChooseFolderAsync()
    {
        if (_busy) return;
        try
        {
            var picked = await UiHelpers.PickFolderAsync(App.Instance.MainWindow, _targetPath);
            if (!string.IsNullOrWhiteSpace(picked)) SetTarget(picked);
        }
        catch (Exception ex)
        {
            SetStatus(LocalizationService.Tr("Common.Error"), ex.Message, false);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = LocalizationService.Tr("NodeModules.DropCaption");
            e.Handled = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var folder = items.OfType<StorageFolder>().FirstOrDefault();
            if (folder == null)
            {
                SetStatus(LocalizationService.Tr("NodeModules.InvalidTitle"),
                    LocalizationService.Tr("NodeModules.DropFolderOnly"), false);
                return;
            }
            SetTarget(folder.Path);
        }
        catch (Exception ex)
        {
            SetStatus(LocalizationService.Tr("Common.Error"), ex.Message, false);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task DeleteAsync()
    {
        if (_busy || string.IsNullOrEmpty(_targetPath)) return;
        var path = _targetPath;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("NodeModules.DeleteTitle"),
            string.Format(LocalizationService.Tr("NodeModules.DeleteConfirm"), path),
            LocalizationService.Tr("NodeModules.Action.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        _busy = true;
        _cts = new CancellationTokenSource();
        _dropPathText.Text = path;
        _deleteButton.IsEnabled = false;
        _chooseButton.IsEnabled = false;
        _cancelButton.IsEnabled = true;
        _cancelButton.Visibility = Visibility.Visible;
        _progressBar.Visibility = Visibility.Visible;
        _statusText.Visibility = Visibility.Collapsed;

        var progress = new Progress<NodeModulesDeleteProgress>(p =>
        {
            if (_statusText == null || !_busy) return;
            _statusText.Text = string.Format(LocalizationService.Tr("NodeModules.Deleting"),
                ShortenPath(p.CurrentPath));
            _statusText.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Gray);
            _statusText.Visibility = Visibility.Visible;
        });

        try
        {
            var result = await NodeModulesService.DeleteAsync(path, progress, _cts.Token);
            _busy = false;
            _progressBar.Visibility = Visibility.Collapsed;
            _cancelButton.Visibility = Visibility.Collapsed;
            _cancelButton.IsEnabled = false;
            if (result.Success)
            {
                _targetPath = null;
                _dropPathText.Text = LocalizationService.Tr("NodeModules.NoSelection");
                SetStatus(LocalizationService.Tr("NodeModules.SuccessTitle"),
                    string.Format(LocalizationService.Tr("NodeModules.SuccessMessage"),
                        result.DeletedFiles, result.DeletedDirectories, result.Elapsed.TotalSeconds.ToString("0.00")),
                    true);
            }
            else
            {
                var detail = string.Join("\n", result.Errors.Take(8));
                if (result.Errors.Count > 8)
                    detail += "\n" + string.Format(LocalizationService.Tr("NodeModules.MoreErrors"),
                        result.Errors.Count - 8);
                SetStatus(LocalizationService.Tr("NodeModules.FailedTitle"), detail, false);
                await ErrorDialogHelper.ShowCopyableAsync(XamlRoot,
                    LocalizationService.Tr("NodeModules.FailedTitle"), detail);
            }
        }
        catch (Exception ex)
        {
            _busy = false;
            _progressBar.Visibility = Visibility.Collapsed;
            _cancelButton.Visibility = Visibility.Collapsed;
            _cancelButton.IsEnabled = false;
            SetStatus(LocalizationService.Tr("NodeModules.FailedTitle"), ex.Message, false);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _busy = false;
            UpdateTargetUi();
        }
    }

    private static string ShortenPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        const int max = 90;
        return path.Length <= max ? path : "…" + path[^max..];
    }
}
