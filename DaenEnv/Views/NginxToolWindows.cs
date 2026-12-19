using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DaenEnv.Views;

/// <summary>Nginx 主配置（conf\nginx.conf）编辑窗口：保存自动校验，运行中自动重载，失败回滚</summary>
public sealed class NginxMainConfigWindow : ToolWindowBase
{
    private readonly string _installPath;
    private readonly TextBox _editor;

    public NginxMainConfigWindow(string installPath, Action? onChanged)
        : base(LocalizationService.Tr("Nginx.MainConfig.Title"), IconHelper.IconNginxSubResource, 860, 640)
    {
        _installPath = installPath;
        var service = NginxService.Instance;

        var pathText = new TextBlock
        {
            Text = service.GetConfigPath(installPath),
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var hint = NginxUiHelpers.Hint(LocalizationService.Tr("Nginx.MainConfig.Hint"));
        hint.Margin = new Thickness(0, 0, 0, 8);

        _editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 13,
            IsSpellCheckEnabled = false,
            Text = service.GetMainConfigText(installPath)
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_editor, ScrollBarVisibility.Auto);

        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            saveButton.IsEnabled = false;
            NginxUiHelpers.SetStatus(status, LocalizationService.Tr("Nginx.MainConfig.Validating"), null);
            try
            {
                await service.SaveMainConfigTextAsync(installPath, _editor.Text);
                _editor.Text = service.GetMainConfigText(installPath);
                var message = service.IsRunning(installPath)
                    ? LocalizationService.Tr("Nginx.MainConfig.SavedAndReloaded")
                    : LocalizationService.Tr("Nginx.MainConfig.Saved");
                NginxUiHelpers.SetStatus(status, message, true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                NginxUiHelpers.SetStatus(status, NginxUiHelpers.DescribeError(ex), false);
            }
            finally
            {
                saveButton.IsEnabled = true;
            }
        };

        var reloadButton = new Button { Content = LocalizationService.Tr("Nginx.Action.Reload") };
        reloadButton.Click += async (_, _) =>
        {
            reloadButton.IsEnabled = false;
            try
            {
                await service.ReloadAsync(installPath);
                NginxUiHelpers.SetStatus(status, LocalizationService.Tr("Nginx.Reload.Success"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                NginxUiHelpers.SetStatus(status, NginxUiHelpers.DescribeError(ex), false);
            }
            finally
            {
                reloadButton.IsEnabled = true;
            }
        };

        var openDirButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openDirButton.Click += (_, _) => UiHelpers.OpenFolder(service.GetConfigPath(installPath));

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttonRow.Children.Add(saveButton);
        buttonRow.Children.Add(reloadButton);
        buttonRow.Children.Add(openDirButton);
        buttonRow.Children.Add(status);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.Children.Add(pathText);
        Grid.SetRow(hint, 1);
        BodyRoot.Children.Add(hint);
        Grid.SetRow(_editor, 2);
        BodyRoot.Children.Add(_editor);
        Grid.SetRow(buttonRow, 3);
        BodyRoot.Children.Add(buttonRow);
    }
}

/// <summary>Nginx 错误日志窗口</summary>
public sealed class NginxLogWindow : ToolWindowBase
{
    private readonly string _installPath;
    private readonly TextBox _logBox;
    private readonly TextBlock _pathText;

    public NginxLogWindow(string installPath)
        : base(LocalizationService.Tr("Nginx.Log.Title"), IconHelper.IconNginxSubResource, 820, 600)
    {
        _installPath = installPath;
        var service = NginxService.Instance;

        _pathText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
            FontSize = 12
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(_logBox, ScrollBarVisibility.Auto);

        var refreshButton = new Button { Content = LocalizationService.Tr("MySql.Log.Refresh") };
        refreshButton.Click += (_, _) => LoadLog();
        var openFolderButton = new Button { Content = LocalizationService.Tr("MySql.Log.OpenFolder") };
        openFolderButton.Click += (_, _) => UiHelpers.OpenFolder(service.GetLogPath(installPath));

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttonRow.Children.Add(refreshButton);
        buttonRow.Children.Add(openFolderButton);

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
        _pathText.Text = string.Format(
            LocalizationService.Tr("MySql.Log.Path"), NginxService.Instance.GetLogPath(_installPath));
        var text = NginxService.Instance.ReadLogTail(_installPath, 200000);
        _logBox.Text = string.IsNullOrWhiteSpace(text)
            ? LocalizationService.Tr("MySql.Log.Empty")
            : text;
        _logBox.SelectionStart = _logBox.Text.Length;
    }
}
