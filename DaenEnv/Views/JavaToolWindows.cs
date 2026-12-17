using System.Text;
using DaenEnv.Models;
using DaenEnv.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DaenEnv.Views;

/// <summary>Java 配置文件子窗口：编辑 JDK 的 net.properties（JDK 9+ conf\net.properties / JDK 8 jre\lib\net.properties）</summary>
public sealed class JavaConfigFileWindow : ToolWindowBase
{
    public JavaConfigFileWindow(InstalledJava installed, string vendorName, string? iconResource, Action? onChanged)
        : base(string.Format(LocalizationService.Tr("Java.ConfigFile.Title"), vendorName, installed.Version),
            iconResource ?? IconHelper.LogoPngResource, 780, 640)
    {
        var filePath = installed.NetPropertiesPath;
        var status = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };

        string configText = "";
        try { if (File.Exists(filePath)) configText = File.ReadAllText(filePath); }
        catch { /* 忽略 */ }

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
        editor.Text = configText;
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Disabled);

        var saveButton = new Button { Content = LocalizationService.Tr("Common.Save") };
        saveButton.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Java.ConfigFile.Missing"), false);
                return;
            }

            var content = editor.Text;
            var dir = Path.GetDirectoryName(filePath) ?? installed.InstallPath;
            if (!AdminService.IsAdmin() && !AdminService.IsDirectoryWritable(dir))
            {
                var root = BodyRoot.XamlRoot;
                await AdminService.RequireAdminAsync(root, "write-java-config",
                    filePath, Convert.ToBase64String(Encoding.UTF8.GetBytes(content)));
                return;
            }

            try
            {
                JavaService.SaveNetProperties(filePath, content);
                MySqlWindowHelpers.SetStatus(status, LocalizationService.Tr("Java.ConfigFile.Saved"), true);
                onChanged?.Invoke();
            }
            catch (Exception ex)
            {
                MySqlWindowHelpers.SetStatus(status,
                    string.Format(LocalizationService.Tr("Common.Error") + ": {0}", ex.Message), false);
            }
        };

        var openDirButton = new Button { Content = LocalizationService.Tr("MySql.ConfigFile.OpenDir") };
        openDirButton.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(filePath)) UiHelpers.OpenFolder(filePath);
            else UiHelpers.OpenFolder(installed.InstallPath);
        };

        var bottom = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Margin = new Thickness(0, 12, 0, 0)
        };
        bottom.Children.Add(saveButton);
        bottom.Children.Add(openDirButton);
        bottom.Children.Add(status);

        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        BodyRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pathHint = MySqlWindowHelpers.Hint(string.IsNullOrEmpty(filePath)
            ? LocalizationService.Tr("Java.ConfigFile.Missing")
            : filePath);
        pathHint.IsTextSelectionEnabled = true;
        pathHint.Margin = new Thickness(0, 0, 0, 8);
        BodyRoot.Children.Add(pathHint);
        Grid.SetRow(editor, 1);
        BodyRoot.Children.Add(editor);
        Grid.SetRow(bottom, 2);
        BodyRoot.Children.Add(bottom);
    }
}
