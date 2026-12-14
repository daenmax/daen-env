> 该文件是项目的"长期记忆"，每次完成一轮需求后都要更新。

# DaenEnv 项目记忆（JOB.md）

## 项目理解
- DaenEnv 是一个 Windows 桌面开发环境管理工具（WinUI 3）。
- 主要功能：下载/安装/管理开发环境（本次先做 Java：OpenJDK / Oracle JDK / Azul Zulu）、下载管理器、设置窗口、托盘。
- 后续规划菜单：Python、数据库（MySQL/PostgreSQL/Redis）、文件服务器（FTP/SFTP）、Nginx、常用功能（HOST、Git 身份、代理、端口转发/扫描/检测、node_modules 删除），当前为“开发中”占位页。
- 仓库地址：https://github.com/daenmax/daen-env

## 技术架构
- 目标框架：net10.0-windows10.0.22621.0，WinUI 3，Windows App SDK 2.5.1（SelfContained + 单文件发布）。
- 依赖：Microsoft.WindowsAppSDK 2.5.1、H.NotifyIcon.WinUI 2.5.0-beta.3、Microsoft.WindowsDesktop.App（System.Drawing 托盘图标）。
- 工程：`DaenEnv/DaenEnv.csproj`；根目录 `build.bat` / `clean.bat`；产物 `build/DaenEnv.exe`。
- 数据目录：默认 `exe同级\data`；自定义目录指针在 `%LocalAppData%\DaenEnv\datadir.txt`；目录结构 `config/settings.json`、`temp/`、`download/tasks.json`、`cache/java.json`、`language/`、`update/`、`logs`（预留）。
- 界面全部代码构建（仅 App.xaml 为 XAML）；中英双语资源内嵌于 `Languages/zh-CN.json`、`en-US.json`，切换即时刷新。
- `remote/java.json` 新增每条下载记录的 `"size"`（字节），全部 24 条已补充（需要 push 到 GitHub main 才会被线上版本读取；缺失时代码回退 HEAD 获取大小）。

## 核心模块
- `Services/DataPathService.cs`：数据目录解析、可写探测、回退 `%LocalAppData%\DaenEnv\data`、目录迁移（目标必须为空/不存在且不能嵌套）、写指针。
- `Services/SettingsService.cs` + `Models/AppSettings.cs`：设置读写与默认值（代理默认 `None`、GitHub 加速默认开、最大并发 3、主题/材质/自定义标题、JavaInstallDir、窗口尺寸）。
- `Services/LocalizationService.cs`：嵌入语言包加载、`Tr(key)`、`LanguageChanged` 事件。
- `Services/ProxyService.cs`：统一 `SocketsHttpHandler`（None/System/Http/Socks5 + NetworkCredential 认证），配置指纹变化自动换 handler；测试代理。
- `Services/UrlService.cs`：`ProxyMode==None && UseGitHubAccelerator` 时为 `github.com` / `raw.githubusercontent.com` 地址加 `https://gh-proxy.org/` 前缀。
- `Services/DownloadService.cs`：下载队列、最大并发、HTTP Range 断点续传、暂停/继续/全部、删除删 temp、temp 文件大小一致直接完成、tasks.json 持久化、完成回调（`Enqueue(... onCompleted)`）。
- `Services/JavaService.cs`：拉取 java.json（经代理/加速，失败回退缓存）、扫描安装目录匹配 java.json 版本（解压目录 + `bin\java.exe`）、复制 zip 到安装目录并安全解压（保留 zip，重装先删旧第一层目录）、删除、设默认调用 EnvService。
- `Services/EnvService.cs`：系统级注册表环境变量 `JAVA_HOME` / `Path`（保留 Path 的 REG_EXPAND_SZ，按需追加 `%JAVA_HOME%\bin`）并广播 `WM_SETTINGCHANGE`。
- `Services/AdminService.cs`：管理员检测、`RequireAdminAsync` 弹窗提权、目录可写探测、通用消息/确认对话框；提权前把状态写入 `restore.json`，runas 启动自身并退出。
- `Services/UpdateService.cs`：与 daen-launcher 一致的 GitHub Releases 检查/下载/批处理替换重启/托盘提示；无 Releases 或失败视为最新。
- `Services/TrayService.cs`：H.NotifyIcon 托盘（双击显示/隐藏；菜单：显示/隐藏软件、设置、关于我们、-、退出）。
- `Views/MainWindow.cs`：自定义标题栏（设置/下载/主题切换）、Expander 侧边菜单（可同时展开）、占位页、下载角标 + 图标呼吸动效、关闭询问（隐藏托盘/完全退出/有下载再次确认）。
- `Views/SettingsWindow.cs` + `Views/SettingsPages.cs`：常规（语言/代理+加速/更新/下载并发）、外观（主题/材质/标题）、数据（当前目录/修改迁移/重启）、关于（项目地址/更新卡片）。
- `Views/DownloadWindow.cs`：任务列表（大小/百分比/进度条/状态）、暂停全部/继续全部、右键 继续/暂停、删除、打开目录。
- `Views/JavaPage.cs`：安装目录输入+选择+安装按钮、已安装列表（默认高对比标识）、右键设为默认/打开目录/删除。
- `Views/JavaInstallDialog.cs`：版本列表、状态、进度、下载/重新下载按钮；下载完成后回调复制+解压，非管理员无写权限时提示提权并记录 pending 动作。
- `App.xaml.cs`：单实例、服务初始化、托盘、窗口管理、主题/标题统一应用、提权恢复（页面/设置窗/未完成敏感操作：set-default / install-java / delete-java / change-data-dir）。

## 最新变更（本轮 1.0.0 初始开发）
- 从零搭建 DaenEnv 工程并实现主窗口壳、设置窗口、下载管理器、Java 模块、托盘、管理员提权与状态恢复、应用更新、双语文案。
- 补充 `remote/java.json` 全部 24 条 `size` 字段。
- 制作 `build.bat` / `clean.bat`，已实测单文件发布 `build/DaenEnv.exe` 可启动并成功拉取 java.json 缓存。

## 最新变更（第二轮：UI 与 Java 安装流程修正）
- 子窗口（设置窗口、下载管理器窗口）改为自定义标题栏（Logo + 标题 + 可拖拽，ExtendsContentIntoTitleBar + SetTitleBar，参考 daen-launcher），不再使用系统标题栏。
- 主窗口左侧边栏改为 NavigationView 分层菜单（参考 MyEnv 风格）：透明面板透出材质、分组可展开、**默认全部收缩**；支持多分组同时展开；选中项由 NavigationView 自带高亮。
- Java 安装流程重构为三态：**未安装 / 已下载 / 已安装**：
  - 未安装（temp 无完整 zip 且未解压）→ 按钮“下载”；
  - 已下载（temp 有完整 zip，未解压）→ 按钮“安装”；点击安装解压到安装目录，**zip 不复制到安装目录，保留在 temp**；
  - 已安装（解压目录存在）→ 按钮“重新下载”（先删除旧 temp zip/任务再重新下载）。
  - 下载完成后不再自动解压，避免下载弹窗未关闭时弹提权框被系统拒绝；只有点击“安装”时才做权限检查，非管理员且无写权限时先关闭安装弹窗再弹提权询问。
- 安装失败错误显示在版本行状态文字中（不再额外弹第二个 ContentDialog）。
- 设置-外观-软件标题输入框宽度调整为 200，与上方两个下拉框一致。
- 设置窗口左侧导航改为照搬 daen-launcher 设置窗口的 NavigationView 结构（左侧 Pane、OpenPaneLength=200、CompactPaneLength=48、带图标可折叠）；图标暂用字体图标（常规 E713 / 外观 E790 / 数据 E8B7 / 关于 E946），后续可统一替换。
- Java 安装弹窗按钮按状态区分颜色：下载=默认中性色、安装=绿色（InstallActionButtonStyle）、重新下载=蓝色（RedownloadActionButtonStyle），下载中/安装中为禁用默认色。
- `java.json` 的本地 `size` 字段尚未 push 时，已下载判定会回退使用下载任务记录的总大小。

## 当前进度
- 已完成：上述第一轮全部 Java 相关与公共壳功能；Debug 构建 0 警告 0 错误；Release 单文件发布冒烟启动通过。
- 进行中：无。
- 未开始：Python、数据库、文件服务器、Nginx、常用功能页面；尚未发布 Releases（更新检查按已是最新处理）。

## 待办事项
- 提交/推送 `remote/java.json` 的 `size` 字段到 GitHub main。
- 后续按需开发其他菜单模块（复用 DownloadService / AdminService / 代理与加速配置）。
- 发布 Release 时资产文件名需为 `DaenEnv.exe`（UpdateService 常量 `UpdateAssetFileName`）。

## 关键决策
- **默认代理模式为 `None`**：因为“不使用代理 + 使用 GitHub 加速（默认勾选）”能让未配置系统代理的机器开箱即用拉取 GitHub 数据；需要系统代理时可手动切“跟随系统”。
- **Java 安装目录三厂商共用**（`AppSettings.JavaInstallDir`，默认 `C:\Program Files\Java`）。
- **已安装判定**：必须是安装目录一级子目录（含 `bin\java.exe`）且目录名包含该厂商 java.json 的版本号；仅 zip 不算已安装；列表默认通过注册表 `JAVA_HOME` 匹配。
- **下载器只管理 temp**：删除只删 temp 文件；不提供重新下载入口；Java 安装弹窗对已安装版本提供“重新下载”。
- **下载完成通知**：`DownloadService.Enqueue` 接收 `onCompleted` 回调（后台执行），由调用方负责复制/解压等后续处理；temp 缓存文件保留用于复用。
- **数据目录指针**放在 `%LocalAppData%\DaenEnv\datadir.txt`，避免设置随数据目录移动后找不到配置；切换目录是复制迁移且不删除旧目录。
- **提权重启**用 `ProcessStartInfo.Verb="runas"` + `--elevated` 参数；先释放单实例互斥体，恢复状态存 `restore.json`，新进程自动恢复页面并执行 pending 操作。
- **自包含单文件**必须用 `Environment.ProcessPath` 获取真实 exe 目录，不能用 `AppContext.BaseDirectory`。

## 踩过的坑
- **提权/重启与单实例互斥体冲突**：新进程会被旧进程的互斥体挡掉并直接退出。解决：启动新进程前先 `ReleaseMutex`/Dispose 并注销激活监听；失败则重新获取；重启（非提权）同样先释放互斥体。
- **WinUI 窗口根元素背景盖住材质**：应用 Acrylic/Mica 后需把根 Grid 的 Background 置空；材质不支持时回退纯色背景。
- **C# 模式匹配 `is > 0 len` 非法**：应先取局部变量再判断。
- **`DownloadTask` 跨线程通知**：界面不直接绑定后台属性变化，统一通过 `DownloadService.Changed` + `App.RunOnUi` 刷新控件。
- **zip 首层目录**：不同发行版 zip 文件名与解压目录名不同，必须从 zip 条目推导第一层目录，不能从 zip 文件名猜。
- **环境变量 Path 类型**：直接 `Environment.SetEnvironmentVariable` 可能把 REG_EXPAND_SZ 变成 REG_SZ，改用注册表 API 保留原值类型。
- **未配置系统代理时 raw.githubusercontent.com 不通**：默认代理选 None 并默认开启 GitHub 加速（gh-proxy.org）解决首次加载问题。
- **WinUI 同一时间只能开一个 ContentDialog**：安装弹窗打开时若后台直接弹提权 ContentDialog 会静默失败（这就是第一版普通权限安装无提示、进度走完又变回下载按钮的原因）。解决：下载完成不自动解压；点击“安装”需要提权时先 `Hide()` 安装弹窗并等待约 250ms 再弹提权框；安装错误直接显示在弹窗行内。
- **zip 不再复制到 JDK 安装目录**：安装直接读取 temp 中的 zip 解压，zip 由下载管理器统一管理；旧版本安装在安装目录遗留的 zip 会在删除已安装项时顺手清理。
- **子窗口自定义标题栏**：需要 `ExtendsContentIntoTitleBar = true` + `SetTitleBar(标题栏Grid)`，标题栏内容设置 `IsHitTestVisible = false` 保证可拖拽，右侧留 140~152px 给系统窗口按钮，并调用 `ThemeService.ApplyCaptionButtonColors` 适配深浅色。
