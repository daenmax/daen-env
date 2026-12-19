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
/// 常用功能 - Git 身份页面（基于文件的设计）：
/// - Git 身份列表：读取 ~/.ssh/config 的 Host 块 + 对应公钥末尾邮箱，显示默认身份；
///   右键 设为默认 / 修改 / 删除；新增时可选择创建新 SSH 密钥或关联已有密钥；
/// - SSH 公私钥列表：扫描 ~/.ssh，可创建（自定义文件名）、查看/复制公钥、删除；
/// - 项目身份：拖入项目文件夹，直接读取 .git\config 的 [user] 段，支持切换为私有身份或全局身份。
/// </summary>
public sealed class GitIdentityPage : UserControl
{
    private StackPanel _contentPanel = null!;
    private TextBlock _status = null!;

    private List<GitIdentityInfo> _identities = new();
    private List<SshKeyInfo> _sshKeys = new();
    private GitGlobalIdentity _global = new();
    private string _globalError = "";
    private string? _projectFolder;
    private GitProjectIdentityInfo? _projectInfo;
    private bool _busy;

    public GitIdentityPage()
    {
        BuildUi();
        RefreshAll();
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

        var headerGrid = new Grid
        {
            Margin = new Thickness(0, 0, 0, 12),
            ColumnSpacing = 12
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Page.GitIdentity"),
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Git.Subtitle"),
            FontSize = 12,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        });
        headerGrid.Children.Add(header);

        _status = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        Grid.SetColumn(_status, 1);
        headerGrid.Children.Add(_status);
        root.Children.Add(headerGrid);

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

    private void SetStatus(string text, bool success)
    {
        if (_status == null) return;
        _status.Text = text;
        _status.Foreground = new SolidColorBrush(success ? Microsoft.UI.Colors.Green : Microsoft.UI.Colors.OrangeRed);
        _status.Visibility = Visibility.Visible;
    }

    private void RefreshAll()
    {
        if (_contentPanel == null) return;
        var service = GitIdentityService.Instance;
        _globalError = "";
        try
        {
            _global = service.ReadGlobalIdentity();
            _identities = service.GetIdentities();
            _sshKeys = service.GetSshKeys();
        }
        catch (Exception ex)
        {
            _global = new GitGlobalIdentity();
            _identities = new List<GitIdentityInfo>();
            _sshKeys = new List<SshKeyInfo>();
            _globalError = NginxUiHelpers.DescribeError(ex);
        }

        _projectInfo = !string.IsNullOrWhiteSpace(_projectFolder)
            ? service.ReadProjectIdentity(_projectFolder!)
            : null;

        BuildContent();
    }

    private void BuildContent()
    {
        if (_contentPanel == null) return;
        _contentPanel.Children.Clear();
        _contentPanel.Children.Add(BuildIdentityCard());
        _contentPanel.Children.Add(BuildSshCard());
        _contentPanel.Children.Add(BuildProjectCard());
    }

    #region Git 身份卡片

    private UIElement BuildIdentityCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var panel = new StackPanel { Spacing = 8 };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel { Spacing = 3 };
        titleStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Git.Identity.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        var globalLine = string.IsNullOrEmpty(_global.Name) && string.IsNullOrEmpty(_global.Email)
            ? LocalizationService.Tr("Git.Global.NotSet")
            : string.Format(LocalizationService.Tr("Git.Global.CurrentWithHost"),
                _global.Name, _global.Email,
                _global.HasHostName ? _global.HostName : LocalizationService.Tr("Git.Global.NoHostName"));
        if (!string.IsNullOrEmpty(_globalError))
            globalLine = string.Format(LocalizationService.Tr("Git.Global.ReadError"), _globalError);
        titleStack.Children.Add(new TextBlock
        {
            Text = globalLine,
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(titleStack);

        var addButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiHelpers.Icon(UiHelpers.GlyphAdd, 14),
                    new TextBlock { Text = LocalizationService.Tr("Git.Identity.Add") }
                }
            },
            VerticalAlignment = VerticalAlignment.Center
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            addButton.Style = accent as Style;
        addButton.Click += async (_, _) => await ShowAddIdentityDialogAsync();
        Grid.SetColumn(addButton, 1);
        header.Children.Add(addButton);
        panel.Children.Add(header);

        if (_identities.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Git.Identity.Empty"),
                FontSize = 13,
                Opacity = 0.65,
                Margin = new Thickness(0, 12, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        else
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var identity in _identities)
                list.Children.Add(BuildIdentityRow(identity));
            panel.Children.Add(list);
        }

        card.Child = panel;
        return card;
    }

    private UIElement BuildIdentityRow(GitIdentityInfo identity)
    {
        var row = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 6, 7)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameRow.Children.Add(new TextBlock
        {
            Text = identity.UserName.Length > 0 ? identity.UserName : "-",
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (identity.IsDefault)
        {
            nameRow.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Git.Identity.DefaultBadge"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 124, 16)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        info.Children.Add(nameRow);
        info.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(identity.Email) ? "-" : identity.Email,
            FontSize = 12,
            Opacity = 0.78
        });
        info.Children.Add(new TextBlock
        {
            Text = string.Format(LocalizationService.Tr("Git.Identity.RowMeta"),
                identity.HostName, identity.HostAlias, identity.KeyName),
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap
        });
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var setDefaultButton = new Button
        {
            Content = LocalizationService.Tr(identity.IsDefault ? "Git.Identity.DefaultBadge" : "Git.Identity.SetDefault"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4),
            IsEnabled = !identity.IsDefault
        };
        setDefaultButton.Click += (_, _) => SetDefaultIdentity(identity);
        var editButton = new Button
        {
            Content = LocalizationService.Tr("Git.Identity.Menu.Edit"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        editButton.Click += async (_, _) => await ShowEditIdentityDialogAsync(identity);
        actions.Children.Add(setDefaultButton);
        actions.Children.Add(editButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;
        NginxUiHelpers.StyleListRow(row);

        var menu = new MenuFlyout();
        var setDefault = new MenuFlyoutItem
        {
            Text = LocalizationService.Tr("Git.Identity.Menu.SetDefault"),
            IsEnabled = !identity.IsDefault
        };
        setDefault.Click += (_, _) => SetDefaultIdentity(identity);
        var edit = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Identity.Menu.Edit") };
        edit.Click += async (_, _) => await ShowEditIdentityDialogAsync(identity);
        var copyIdentity = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Identity.Menu.CopyIdentity") };
        copyIdentity.Click += (_, _) => CopyText($"{identity.UserName} <{identity.Email}>");
        var copyEmail = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Identity.Menu.CopyEmail") };
        copyEmail.Click += (_, _) => CopyText(identity.Email);
        var copyHost = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Identity.Menu.CopyHost") };
        copyHost.Click += (_, _) => CopyText(identity.HostName);
        var delete = new MenuFlyoutItem { Text = LocalizationService.Tr("Site.Menu.Delete") };
        delete.Click += async (_, _) => await DeleteIdentityAsync(identity);
        menu.Items.Add(setDefault);
        menu.Items.Add(edit);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(copyIdentity);
        menu.Items.Add(copyEmail);
        menu.Items.Add(copyHost);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(delete);
        row.ContextFlyout = menu;
        row.DoubleTapped += async (_, _) => await ShowEditIdentityDialogAsync(identity);
        return row;
    }

    private void SetDefaultIdentity(GitIdentityInfo identity)
    {
        if (_busy) return;
        try
        {
            GitIdentityService.Instance.SetGlobalIdentity(identity);
            RefreshAll();
            SetStatus(string.Format(LocalizationService.Tr("Git.Global.Switched"),
                identity.UserName, identity.Email), true);
        }
        catch (Exception ex)
        {
            SetStatus(NginxUiHelpers.DescribeError(ex), false);
        }
    }

    private async Task DeleteIdentityAsync(GitIdentityInfo identity)
    {
        if (_busy) return;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Git.Identity.DeleteTitle"),
            string.Format(LocalizationService.Tr("Git.Identity.DeleteConfirm"),
                identity.UserName, identity.Email, identity.HostName),
            LocalizationService.Tr("Site.Menu.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;
        try
        {
            GitIdentityService.Instance.DeleteIdentity(identity);
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Identity.Deleted"), true);
        }
        catch (Exception ex)
        {
            SetStatus(NginxUiHelpers.DescribeError(ex), false);
        }
    }

    private async Task ShowAddIdentityDialogAsync()
    {
        if (_busy) return;
        var userNameBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Identity.Placeholder.UserName") };
        var emailBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Identity.EmailPlaceholder") };
        var hostNameBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Identity.Placeholder.HostName") };
        var hostAliasBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Identity.Placeholder.HostAlias") };

        var keyModeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        keyModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Git.Identity.KeyMode.Create"),
            Tag = true
        });
        keyModeCombo.Items.Add(new ComboBoxItem
        {
            Content = LocalizationService.Tr("Git.Identity.KeyMode.Link"),
            Tag = false
        });
        keyModeCombo.SelectedIndex = 1; // 默认：关联已有 SSH 公私钥

        var keyNameBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Identity.KeyNamePlaceholder") };
        var keyTypeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        keyTypeCombo.Items.Add(new ComboBoxItem { Content = "ed25519", Tag = GitIdentityService.DefaultKeyType });
        keyTypeCombo.Items.Add(new ComboBoxItem { Content = "rsa (4096)", Tag = GitIdentityService.RsaKeyType });
        keyTypeCombo.SelectedIndex = 0;
        var passphraseBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Ssh.PassphrasePlaceholder") };

        var createPanel = new StackPanel { Spacing = 8 };
        createPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Name"), keyNameBox));
        createPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Type"), keyTypeCombo));
        createPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Passphrase"), passphraseBox));

        var existingKeyCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var key in _sshKeys)
        {
            existingKeyCombo.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrWhiteSpace(key.Comment) ? key.Name : $"{key.Name}  ({key.Comment})",
                Tag = key.Name
            });
        }
        if (existingKeyCombo.Items.Count > 0) existingKeyCombo.SelectedIndex = 0;
        var linkPanel = new StackPanel { Spacing = 8 };
        linkPanel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Identity.Field.ExistingKey"), existingKeyCombo));
        linkPanel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Git.Identity.LinkKeyAutoEmail")));

        bool IsCreateMode()
        {
            var item = keyModeCombo.SelectedItem as ComboBoxItem;
            return item?.Tag is bool value && value;
        }

        bool FillEmailFromSelectedKey()
        {
            var keyName = (existingKeyCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            var key = _sshKeys.FirstOrDefault(k => k.Name.Equals(keyName, StringComparison.OrdinalIgnoreCase));
            if (key == null) return false;
            var pubEmail = GitIdentityService.ReadPublicKeyEmail(key.PrivateKeyPath);
            if (pubEmail.Length > 0)
            {
                emailBox.Text = pubEmail;
                return true;
            }
            return false;
        }

        void UpdateMode()
        {
            var create = IsCreateMode();
            createPanel.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            linkPanel.Visibility = create ? Visibility.Collapsed : Visibility.Visible;
            if (!create)
                emailBox.IsReadOnly = FillEmailFromSelectedKey();
            else
                emailBox.IsReadOnly = false;
        }

        keyModeCombo.SelectionChanged += (_, _) => UpdateMode();
        existingKeyCombo.SelectionChanged += (_, _) =>
        {
            if (!IsCreateMode()) FillEmailFromSelectedKey();
        };

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 450 };
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.Name"), userNameBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.Email"), emailBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.HostName"), hostNameBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.HostAlias"), hostAliasBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Identity.Field.KeyMode"), keyModeCombo));
        panel.Children.Add(createPanel);
        panel.Children.Add(linkPanel);
        panel.Children.Add(errorText);
        UpdateMode();

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr("Git.Identity.AddTitle"),
            Content = new ScrollViewer
            {
                Content = panel,
                MaxHeight = 600,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            },
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                var request = new GitIdentityCreateRequest
                {
                    UserName = userNameBox.Text,
                    Email = emailBox.Text,
                    HostName = hostNameBox.Text,
                    HostAlias = hostAliasBox.Text,
                    CreateNewKey = IsCreateMode(),
                    KeyName = keyNameBox.Text,
                    KeyType = (keyTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string
                             ?? GitIdentityService.DefaultKeyType,
                    Passphrase = passphraseBox.Text,
                    ExistingKeyName = (existingKeyCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? ""
                };
                await GitIdentityService.Instance.AddIdentityAsync(request);
                saved = true;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };
        try { await dialog.ShowAsync(); } catch { return; }
        if (saved)
        {
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Identity.Added"), true);
        }
    }

    private async Task ShowEditIdentityDialogAsync(GitIdentityInfo identity)
    {
        if (_busy) return;
        var userNameBox = new TextBox { Text = identity.UserName };
        var emailBox = new TextBox { Text = identity.Email };
        var hostNameBox = new TextBox { Text = identity.HostName };
        var hostAliasBox = new TextBox { Text = identity.HostAlias };
        var keyCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var key in _sshKeys)
        {
            keyCombo.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrWhiteSpace(key.Comment) ? key.Name : $"{key.Name}  ({key.Comment})",
                Tag = key.Name
            });
        }
        var selectedKeyItem = keyCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => (i.Tag as string ?? "").Equals(identity.KeyName, StringComparison.OrdinalIgnoreCase));
        if (selectedKeyItem == null && identity.KeyName.Length > 0)
        {
            selectedKeyItem = new ComboBoxItem { Content = identity.KeyName, Tag = identity.KeyName };
            keyCombo.Items.Add(selectedKeyItem);
        }
        keyCombo.SelectedItem = selectedKeyItem ?? keyCombo.Items.FirstOrDefault();
        keyCombo.SelectionChanged += (_, _) =>
        {
            var keyName = (keyCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
            var key = _sshKeys.FirstOrDefault(k => k.Name.Equals(keyName, StringComparison.OrdinalIgnoreCase));
            if (key == null) return;
            var pubEmail = GitIdentityService.ReadPublicKeyEmail(key.PrivateKeyPath);
            if (pubEmail.Length > 0) emailBox.Text = pubEmail;
        };

        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 440 };
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.Name"), userNameBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.Email"), emailBox));
        panel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Git.Identity.KeySharedEmailHint")));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.HostAlias"), hostAliasBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Field.HostName"), hostNameBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Identity.Field.ExistingKey"), keyCombo));
        panel.Children.Add(errorText);

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr("Git.Identity.EditTitle"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Common.Save"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                GitIdentityService.Instance.UpdateIdentity(identity, new GitIdentityEditRequest
                {
                    UserName = userNameBox.Text,
                    Email = emailBox.Text,
                    HostAlias = hostAliasBox.Text,
                    HostName = hostNameBox.Text,
                    KeyName = (keyCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? ""
                });
                saved = true;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
        };
        try { await dialog.ShowAsync(); } catch { return; }
        if (saved)
        {
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Identity.Edited"), true);
        }
    }

    #endregion

    #region SSH 公私钥卡片

    private UIElement BuildSshCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var panel = new StackPanel { Spacing = 8 };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Git.Ssh.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        var buttons = new StackPanel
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
                    new TextBlock { Text = LocalizationService.Tr("Git.Ssh.Create") }
                }
            }
        };
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
            createButton.Style = accent as Style;
        createButton.Click += async (_, _) => await ShowCreateKeyDialogAsync();
        var openSshDir = new Button { Content = LocalizationService.Tr("Git.Ssh.OpenDir") };
        openSshDir.Click += (_, _) => UiHelpers.OpenFolder(GitIdentityService.Instance.SshDir);
        buttons.Children.Add(createButton);
        buttons.Children.Add(openSshDir);
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        panel.Children.Add(header);
        panel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Git.Ssh.Hint")));

        if (_sshKeys.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Tr("Git.Ssh.Empty"),
                FontSize = 13,
                Opacity = 0.65,
                Margin = new Thickness(0, 12, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        else
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var key in _sshKeys)
                list.Children.Add(BuildSshRow(key));
            panel.Children.Add(list);
        }
        card.Child = panel;
        return card;
    }

    private UIElement BuildSshRow(SshKeyInfo key)
    {
        var row = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 6, 7)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameRow.Children.Add(new TextBlock
        {
            Text = key.Name,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        if (!string.IsNullOrWhiteSpace(key.KeyType))
        {
            nameRow.Children.Add(new TextBlock
            {
                Text = key.KeyType,
                FontSize = 12,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        if (!string.IsNullOrWhiteSpace(key.HostAlias))
        {
            nameRow.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Tr("Git.Ssh.HostBadge"), key.HostAlias),
                FontSize = 12,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212)),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        info.Children.Add(nameRow);
        if (!string.IsNullOrWhiteSpace(key.Comment))
        {
            info.Children.Add(new TextBlock
            {
                Text = key.Comment,
                FontSize = 12,
                Opacity = 0.72
            });
        }
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        var copyButton = new Button
        {
            Content = LocalizationService.Tr("Git.Ssh.CopyPublic"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        copyButton.Click += (_, _) => CopyText(key.PublicKey);
        var deleteButton = new Button
        {
            Content = LocalizationService.Tr("Git.Ssh.Delete"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4)
        };
        deleteButton.Click += async (_, _) => await DeleteSshKeyAsync(key);
        actions.Children.Add(copyButton);
        actions.Children.Add(deleteButton);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        row.Child = grid;
        NginxUiHelpers.StyleListRow(row);

        var menu = new MenuFlyout();
        var copyItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Ssh.Menu.CopyPublic") };
        copyItem.Click += (_, _) => CopyText(key.PublicKey);
        var viewItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Ssh.Menu.ViewPublic") };
        viewItem.Click += (_, _) => ViewPublicKey(key);
        var copyPrivatePath = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Ssh.Menu.CopyPrivatePath") };
        copyPrivatePath.Click += (_, _) => CopyText(key.PrivateKeyPath);
        var deleteItem = new MenuFlyoutItem { Text = LocalizationService.Tr("Git.Ssh.Menu.Delete") };
        deleteItem.Click += async (_, _) => await DeleteSshKeyAsync(key);
        menu.Items.Add(copyItem);
        menu.Items.Add(viewItem);
        menu.Items.Add(copyPrivatePath);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(deleteItem);
        row.ContextFlyout = menu;
        return row;
    }

    private async Task ShowCreateKeyDialogAsync()
    {
        if (_busy) return;
        var nameBox = new TextBox { PlaceholderText = "id_ed25519_daen" };
        var typeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        typeCombo.Items.Add(new ComboBoxItem { Content = "ed25519", Tag = GitIdentityService.DefaultKeyType });
        typeCombo.Items.Add(new ComboBoxItem { Content = "rsa (4096)", Tag = GitIdentityService.RsaKeyType });
        typeCombo.SelectedIndex = 0;
        var commentBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Ssh.CommentPlaceholder") };
        var passphraseBox = new TextBox { PlaceholderText = LocalizationService.Tr("Git.Ssh.PassphrasePlaceholder") };
        var errorText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Name"), nameBox));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Type"), typeCombo));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Comment"), commentBox));
        panel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Git.Ssh.EmailHint")));
        panel.Children.Add(NginxUiHelpers.Field(LocalizationService.Tr("Git.Ssh.Field.Passphrase"), passphraseBox));
        panel.Children.Add(errorText);

        var saved = false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = LocalizationService.Tr("Git.Ssh.CreateTitle"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Tr("Git.Ssh.Create"),
            CloseButtonText = LocalizationService.Tr("Common.Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                errorText.Visibility = Visibility.Collapsed;
                await GitIdentityService.Instance.CreateSshKeyAsync(new SshKeyCreateRequest
                {
                    Name = nameBox.Text,
                    KeyType = (typeCombo.SelectedItem as ComboBoxItem)?.Tag as string
                             ?? GitIdentityService.DefaultKeyType,
                    Comment = commentBox.Text,
                    Passphrase = passphraseBox.Text
                });
                saved = true;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                errorText.Text = NginxUiHelpers.DescribeError(ex);
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };
        try { await dialog.ShowAsync(); } catch { return; }
        if (saved)
        {
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Ssh.Created"), true);
        }
    }

    private void ViewPublicKey(SshKeyInfo key)
    {
        var window = new NginxConfigViewerWindow(
            string.Format(LocalizationService.Tr("Git.Ssh.PublicKeyTitle"), key.Name),
            IconHelper.IconUtilitiesResource, key.PublicKeyPath, key.PublicKey);
        window.ActivateAndBringToFront();
    }

    private async Task DeleteSshKeyAsync(SshKeyInfo key)
    {
        if (_busy) return;
        var confirmed = await AdminService.ConfirmAsync(XamlRoot,
            LocalizationService.Tr("Git.Ssh.DeleteTitle"),
            string.Format(LocalizationService.Tr("Git.Ssh.DeleteConfirm"), key.Name),
            LocalizationService.Tr("Git.Ssh.Delete"),
            LocalizationService.Tr("Common.Cancel"));
        if (!confirmed) return;
        try
        {
            GitIdentityService.Instance.DeleteSshKey(key.Name);
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Ssh.Deleted"), true);
        }
        catch (Exception ex)
        {
            SetStatus(NginxUiHelpers.DescribeError(ex), false);
        }
    }

    #endregion

    #region 项目身份卡片

    private UIElement BuildProjectCard()
    {
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["SettingsCardBorderStyle"],
            Margin = new Thickness(0)
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Git.Project.Title"),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        panel.Children.Add(NginxUiHelpers.Hint(LocalizationService.Tr("Git.Project.Hint")));

        // 拖放区域
        var dropZone = new Border
        {
            Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            MinHeight = 78
        };
        var dropStack = new StackPanel { Spacing = 6 };
        dropStack.Children.Add(new TextBlock
        {
            Text = LocalizationService.Tr("Git.Project.DropHint"),
            FontSize = 13,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(_projectFolder))
        {
            dropStack.Children.Add(new TextBlock
            {
                Text = _projectFolder,
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        var pickButton = new Button
        {
            Content = LocalizationService.Tr("Git.Project.ChooseFolder"),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        pickButton.Click += async (_, _) => await PickProjectFolderAsync();
        dropStack.Children.Add(pickButton);
        dropZone.Child = dropStack;
        // 管理员权限下 WinUI 的 OLE 拖放会被 UIPI 拦截，改用窗口级 WM_DROPFILES（WindowDropHelper）
        if (!AdminService.IsAdmin())
        {
            dropZone.AllowDrop = true;
            dropZone.DragOver += OnProjectDragOver;
            dropZone.Drop += OnProjectDrop;
        }
        panel.Children.Add(dropZone);

        if (!string.IsNullOrEmpty(_projectFolder) && _projectInfo != null)
        {
            var info = _projectInfo;
            if (!string.IsNullOrEmpty(info.Error))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = DescribeGitError(info.Error),
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                var infoCard = new Border
                {
                    Background = GetBrush("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Transparent),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8)
                };
                var infoStack = new StackPanel { Spacing = 4 };
                var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sourceRow.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Tr(info.UsesPrivateIdentity
                        ? "Git.Project.SourcePrivate"
                        : "Git.Project.SourceGlobal"),
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(info.UsesPrivateIdentity
                        ? Windows.UI.Color.FromArgb(255, 202, 120, 0)
                        : Windows.UI.Color.FromArgb(255, 16, 124, 16))
                });
                sourceRow.Children.Add(new TextBlock
                {
                    Text = $"{info.EffectiveName} <{info.EffectiveEmail}>",
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                });
                infoStack.Children.Add(sourceRow);
                infoStack.Children.Add(new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("Git.Project.LocalConfig"),
                        string.IsNullOrEmpty(info.LocalName) && string.IsNullOrEmpty(info.LocalEmail)
                            ? LocalizationService.Tr("Git.Project.LocalNotSet")
                            : $"{info.LocalName} <{info.LocalEmail}>"),
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
                infoStack.Children.Add(new TextBlock
                {
                    Text = string.Format(LocalizationService.Tr("Git.Project.GlobalConfig"),
                        string.IsNullOrEmpty(info.GlobalName) && string.IsNullOrEmpty(info.GlobalEmail)
                            ? LocalizationService.Tr("Git.Global.NotSet")
                            : $"{info.GlobalName} <{info.GlobalEmail}>" +
                              (string.IsNullOrEmpty(info.GlobalHostName) ? "" : $" [{info.GlobalHostName}]")),
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrEmpty(info.MatchedIdentityHost))
                {
                    infoStack.Children.Add(new TextBlock
                    {
                        Text = string.Format(LocalizationService.Tr("Git.Project.MatchedProfile"),
                            info.MatchedIdentityHost),
                        FontSize = 12,
                        Opacity = 0.7
                    });
                }
                infoCard.Child = infoStack;
                panel.Children.Add(infoCard);

                // 切换身份：下拉 + 保存
                var switchRow = new Grid { ColumnSpacing = 8 };
                switchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                switchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                string selectedTag;
                var matchedIndex = info.UsesPrivateIdentity
                    ? _identities.FindIndex(i =>
                        i.UserName.Equals(info.LocalName, StringComparison.OrdinalIgnoreCase) &&
                        i.Email.Equals(info.LocalEmail, StringComparison.OrdinalIgnoreCase))
                    : -1;
                if (info.UsesPrivateIdentity && matchedIndex < 0)
                {
                    selectedTag = "__keep__";
                    combo.Items.Add(new ComboBoxItem
                    {
                        Content = string.Format(LocalizationService.Tr("Git.Project.KeepLocalOption"),
                            info.LocalName, info.LocalEmail),
                        Tag = "__keep__"
                    });
                }
                else
                {
                    selectedTag = info.UsesPrivateIdentity ? $"idx:{matchedIndex}" : "__global__";
                }
                combo.Items.Add(new ComboBoxItem
                {
                    Content = string.Format(LocalizationService.Tr("Git.Project.UseGlobalOption"),
                        info.GlobalName, info.GlobalEmail),
                    Tag = "__global__"
                });
                for (var i = 0; i < _identities.Count; i++)
                {
                    var identity = _identities[i];
                    combo.Items.Add(new ComboBoxItem
                    {
                        Content = $"{identity.UserName} <{identity.Email}>  ·  {identity.HostName}",
                        Tag = $"idx:{i}"
                    });
                }
                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(i => (i.Tag as string ?? "") == selectedTag)
                    ?? combo.Items.FirstOrDefault();
                switchRow.Children.Add(combo);

                var saveButton = new Button
                {
                    Content = LocalizationService.Tr("Git.Project.Save"),
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 80
                };
                if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent))
                    saveButton.Style = accent as Style;
                saveButton.Click += async (_, _) => await ApplyProjectChoiceAsync(combo);
                Grid.SetColumn(saveButton, 1);
                switchRow.Children.Add(saveButton);
                panel.Children.Add(switchRow);
            }
        }

        card.Child = panel;
        return card;
    }

    private static string DescribeGitError(string error)
    {
        if (error.StartsWith("Git.", StringComparison.Ordinal)) return LocalizationService.Tr(error);
        return error;
    }

    private async Task ApplyProjectChoiceAsync(ComboBox combo)
    {
        if (_busy || string.IsNullOrEmpty(_projectFolder)) return;
        var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "__global__";
        if (tag == "__keep__") return;
        _busy = true;
        try
        {
            var service = GitIdentityService.Instance;
            if (tag == "__global__")
            {
                service.SetProjectIdentity(_projectFolder, null);
            }
            else if (tag.StartsWith("idx:", StringComparison.Ordinal) &&
                     int.TryParse(tag[4..], out var index) &&
                     index >= 0 && index < _identities.Count)
            {
                service.SetProjectIdentity(_projectFolder, _identities[index]);
            }
            RefreshAll();
            SetStatus(LocalizationService.Tr("Git.Project.Saved"), true);
        }
        catch (Exception ex)
        {
            SetStatus(NginxUiHelpers.DescribeError(ex), false);
        }
        finally
        {
            _busy = false;
        }
        await Task.CompletedTask;
    }

    private void OnProjectDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = LocalizationService.Tr("Git.Project.DropCaption");
            e.Handled = true;
        }
    }

    private async void OnProjectDrop(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var folder = items.OfType<StorageFolder>().FirstOrDefault();
            if (folder == null) return;
            _projectFolder = NormalizeProjectFolder(folder.Path);
            RefreshAll();
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, false);
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>支持拖入 .git 文件夹：自动转换为所在项目根目录</summary>
    private static string NormalizeProjectFolder(string path)
    {
        var full = Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.GetFileName(full).Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
        }
        return full;
    }

    /// <summary>处理窗口级 WM_DROPFILES 拖入的路径（管理员权限模式）</summary>
    public void HandleDroppedPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var path = paths[0];
        if (!Directory.Exists(path))
        {
            SetStatus(LocalizationService.Tr("Git.Project.FolderNotFound"), false);
            return;
        }
        _projectFolder = NormalizeProjectFolder(path);
        RefreshAll();
    }

    private async Task PickProjectFolderAsync()
    {
        try
        {
            var picked = await UiHelpers.PickFolderAsync(App.Instance.MainWindow, _projectFolder);
            if (string.IsNullOrWhiteSpace(picked)) return;
            _projectFolder = NormalizeProjectFolder(picked);
            RefreshAll();
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, false);
        }
    }

    #endregion

    private static Brush? GetBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static void CopyText(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text ?? "");
            Clipboard.SetContent(package);
        }
        catch { /* 忽略 */ }
    }
}
