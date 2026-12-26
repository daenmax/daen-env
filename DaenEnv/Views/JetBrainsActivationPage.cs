using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DaenEnv.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace DaenEnv.Views;

/// <summary>
/// 常用功能 - JetBrains 软件激活页面：
/// - 在后台（无窗口）运行 Windows PowerShell 执行激活脚本 irm ckey.run | iex；
/// - 自动回车应答脚本中的交互提示（采用脚本默认选项）；
/// - 移除脚本执行完成后自动打开 https://ckey.run 网页的行为；
/// - 将脚本运行日志实时显示在页面中。
/// </summary>
public sealed class JetBrainsActivationPage : UserControl
{
    /// <summary>提权后自动开始激活的待办操作标识（与 App.xaml.cs 约定一致）</summary>
    public const string PendingActionTag = "jetbrains-activate";

    /// <summary>Windows PowerShell 可执行文件名（使用系统 PATH 中的 powershell.exe）</summary>
    private const string PowerShellFileName = "powershell.exe";

    /// <summary>展示给用户的激活命令</summary>
    private const string ActivationCommand = "irm ckey.run | iex";

    /// <summary>激活脚本地址（与 irm ckey.run 等价）</summary>
    private const string ActivationUrl = "https://ckey.run";

    /// <summary>临时包装脚本文件名（保存在数据目录 temp 下）</summary>
    private const string WrapperScriptFileName = "jetbrains_activate.ps1";

    /// <summary>自动回车的数量（用于应答脚本中的 Read-Host 提示）</summary>
    private const int AutoEnterCount = 16;

    /// <summary>
    /// 包装脚本：拉取远程激活脚本 → 去掉自动打开网页的语句 → 在当前进程内执行。
    /// 说明：不设置全局 ErrorActionPreference，避免改变原脚本的错误处理行为。
    /// </summary>
    private const string WrapperScript = """
$ErrorActionPreference = 'Continue'
try {
    $src = (Invoke-WebRequest -UseBasicParsing -Uri 'https://ckey.run' -ErrorAction Stop).Content
    $pattern = '(?m)^\s*Start-Process\s+["'']https?://[^"'']*["'']'
    $src = [regex]::Replace($src, $pattern, '# [DaenEnv] browser launch removed')
    Invoke-Expression $src
} catch {
    Write-Host ("[DaenEnv] " + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
""";

    private readonly StringBuilder _log = new();

    private TextBlock _statusText = null!;
    private Button _activateButton = null!;
    private Button _stopButton = null!;
    private Button _copyLogButton = null!;
    private TextBlock _logText = null!;
    private TextBlock _logEmptyText = null!;
    private ScrollViewer _logScroller = null!;

    private Process? _process;
    private bool _busy;
    private bool _stoppedByUser;
    private string _statusValue = "";
    private bool? _statusSuccess;

    public JetBrainsActivationPage()
    {
        BuildUi();
    }

    public void RefreshNow()
    {
    }

    public void RefreshLocalization()
    {
        BuildUi();
        RefreshLogView();
        ApplyStatus();
        UpdateButtonStates();
    }

    /// <summary>页面显示后由提权恢复流程调用：自动开始激活（仅管理员可用）</summary>
    public void StartActivation()
    {
        if (_busy) return;
        if (!AdminService.IsAdmin())
        {
            SetStatus(LocalizationService.Tr("JetBrains.NeedAdmin"), false);
            return;
        }
        _ = RunActivationAsync();
    }

    /// <summary>点击“开始激活”：需要时先提权（重启软件），管理员直接确认后开始</summary>
    private async Task RequestActivationAsync()
    {
        if (_busy) return;

        if (!AdminService.IsAdmin())
        {
            // 非管理员：走软件统一提权流程，重启为管理员后由待办操作自动开始激活
            var elevated = await AdminService.RequireAdminAsync(XamlRoot, PendingActionTag);
            _ = elevated;
            return;
        }

        var confirmed = await AdminService.ConfirmAsync(
            XamlRoot,
            LocalizationService.Tr("JetBrains.Confirm.Title"),
            LocalizationService.Tr("JetBrains.Confirm.Message"),
            LocalizationService.Tr("JetBrains.Action.Activate"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;

        StartActivation();
    }

    /// <summary>在后台启动 PowerShell 执行激活脚本，并实时读取日志</summary>
    private async Task RunActivationAsync()
    {
        _busy = true;
        _stoppedByUser = false;
        _log.Clear();
        RefreshLogView();
        SetStatus(LocalizationService.Tr("JetBrains.Running"), null);
        UpdateButtonStates();

        Process? process = null;
        try
        {
            Directory.CreateDirectory(DataPathService.TempDir);
            var scriptPath = Path.Combine(DataPathService.TempDir, WrapperScriptFileName);
            await File.WriteAllTextAsync(scriptPath, WrapperScript, new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = PowerShellFileName,
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = DataPathService.TempDir
            };

            process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) AppendLog(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) AppendLog(e.Data);
            };

            process.Start();
            _process = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // 自动按回车应答脚本中的 Read-Host（全部采用默认选项）
            await process.StandardInput.WriteAsync(new string('\n', AutoEnterCount));
            process.StandardInput.Close();

            // 等待进程退出，并确保异步输出流读取完毕
            var exitCode = await Task.Run(() =>
            {
                process.WaitForExit();
                return process.ExitCode;
            });

            if (_stoppedByUser)
                SetStatus(LocalizationService.Tr("JetBrains.Stopped"), false);
            else if (exitCode == 0)
                SetStatus(LocalizationService.Tr("JetBrains.Completed"), true);
            else
                SetStatus(string.Format(LocalizationService.Tr("JetBrains.FailedWithCode"), exitCode), false);
        }
        catch (Win32Exception ex)
        {
            AppendLog(ex.Message);
            SetStatus(string.Format(LocalizationService.Tr("JetBrains.StartFailedDetail"), ex.Message), false);
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
            SetStatus(string.Format(LocalizationService.Tr("JetBrains.StartFailedDetail"), ex.Message), false);
        }
        finally
        {
            _busy = false;
            _process = null;
            process?.Dispose();
            UpdateButtonStates();
        }
    }

    /// <summary>停止正在执行的激活脚本</summary>
    private void StopActivation()
    {
        var process = _process;
        if (process == null) return;
        _stoppedByUser = true;
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 进程可能已退出，忽略
        }
    }

    private void BuildUi()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ===== 标题 =====
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.JetBrains"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("JetBrains.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(header);

        // ===== 操作卡片 =====
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 16, 12)
        };
        var content = new StackPanel { Spacing = 10 };

        content.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("JetBrains.Section.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        content.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("JetBrains.Hint")));

        // 命令展示框
        var commandText = new TextBlock
        {
            Text = ActivationCommand,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var commandBorder = new Border
        {
            Background = Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg)
                ? bg as Brush
                : null,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = commandText
        };
        content.Children.Add(NginxUiHelpers.Field(
            LocalizationService.Tr("JetBrains.Field.Command"), commandBorder));

        // 操作按钮
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };
        _activateButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphPlay, 14),
                    new TextBlock { Text = LocalizationService.Tr("JetBrains.Action.Activate") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            _activateButton.Style = accent as Style;
        AutomationProperties.SetName(_activateButton, LocalizationService.Tr("JetBrains.Action.Activate"));
        _activateButton.Click += async (_, _) => await RequestActivationAsync();

        _stopButton = new Button
        {
            Content = LocalizationService.Tr("JetBrains.Action.Stop")
        };
        _stopButton.Click += (_, _) => StopActivation();

        var copyCommandButton = new Button
        {
            Content = LocalizationService.Tr("JetBrains.Action.CopyCommand")
        };
        copyCommandButton.Click += (_, _) =>
        {
            CopyText(ActivationCommand);
            SetStatus(LocalizationService.Tr("JetBrains.Copied"), true);
        };

        _copyLogButton = new Button
        {
            Content = LocalizationService.Tr("JetBrains.Action.CopyLog")
        };
        _copyLogButton.Click += (_, _) =>
        {
            CopyText(_log.ToString());
            SetStatus(LocalizationService.Tr("JetBrains.Log.Copied"), true);
        };

        actions.Children.Add(_activateButton);
        actions.Children.Add(_stopButton);
        actions.Children.Add(copyCommandButton);
        actions.Children.Add(_copyLogButton);
        content.Children.Add(actions);

        _statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        content.Children.Add(_statusText);

        content.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("JetBrains.Note")));

        card.Child = content;
        Grid.SetRow(card, 1);
        root.Children.Add(card);

        // ===== 日志卡片 =====
        var logCard = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0, 0, 16, 0)
        };
        var logGrid = new Grid();
        logGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        logGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        logGrid.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("JetBrains.Log.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });

        _logEmptyText = new TextBlock
        {
            Text = LocalizationService.Tr("JetBrains.Log.Empty"),
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 28, 0, 28)
        };
        _logText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var logContent = new StackPanel { Margin = new Thickness(0, 8, 12, 0) };
        logContent.Children.Add(_logEmptyText);
        logContent.Children.Add(_logText);
        _logScroller = new ScrollViewer
        {
            Content = logContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(_logScroller, 1);
        logGrid.Children.Add(_logScroller);
        logCard.Child = logGrid;
        Grid.SetRow(logCard, 2);
        root.Children.Add(logCard);

        Content = root;
        RefreshLogView();
        ApplyStatus();
        UpdateButtonStates();
    }

    /// <summary>追加一行日志（可跨线程调用）</summary>
    private void AppendLog(string line)
    {
        App.RunOnUi(() =>
        {
            _log.AppendLine(line.TrimEnd());
            RefreshLogView();
            ScrollLogToEnd();
        });
    }

    private void RefreshLogView()
    {
        if (_logText == null || _logEmptyText == null) return;
        var text = _log.ToString().TrimEnd();
        _logText.Text = text;
        _logEmptyText.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollLogToEnd()
    {
        if (_logScroller == null) return;
        _logScroller.UpdateLayout();
        _logScroller.ChangeView(null, _logScroller.ScrollableHeight, null, true);
    }

    private void SetStatus(string text, bool? success)
    {
        _statusValue = text;
        _statusSuccess = success;
        App.RunOnUi(ApplyStatus);
    }

    private void ApplyStatus()
    {
        if (_statusText == null) return;
        _statusText.Text = _statusValue;
        _statusText.Visibility = string.IsNullOrEmpty(_statusValue) ? Visibility.Collapsed : Visibility.Visible;
        if (string.IsNullOrEmpty(_statusValue)) return;

        if (_statusSuccess is bool ok)
            _statusText.Foreground = new SolidColorBrush(ok ? Colors.Green : Colors.OrangeRed);
        else if (Application.Current.Resources.TryGetValue("TextFillColorSecondaryBrush", out var brush) &&
                 brush is Brush resourceBrush)
            _statusText.Foreground = resourceBrush;
        else
            _statusText.ClearValue(TextBlock.ForegroundProperty);
    }

    private void UpdateButtonStates()
    {
        if (_activateButton == null) return;
        _activateButton.IsEnabled = !_busy;
        _stopButton.IsEnabled = _busy && _process != null;
        _copyLogButton.IsEnabled = _log.Length > 0;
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
