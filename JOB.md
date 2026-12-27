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

## 最新变更（第三轮：数据库 MySQL、设置数据页、菜单图标/Logo、移除 Python）
- **设置-数据**新增 Java / MySQL 安装目录设置卡片；主界面不再显示安装目录输入框。
  - Java 默认 `C:\Program Files\Java`（`AppSettings.JavaInstallDir`）。
  - MySQL 默认 `exe 同级\Extensions\MySQL`（`AppSettings.MySqlInstallDir` 为空时由 `MySqlService.DefaultInstallDir` 动态解析，设置页与默认一致时保存为空串）。
- **MySQL 页面**：`Views/MySqlPage.cs`（标签 `mysql`）：
  - 顶部：MySQL 图标/标题/官网链接 + “安装”按钮（打开 `MySqlInstallDialog`，三态流程与 Java 一致）；
  - 左侧 1/3：已安装版本列表 + 运行状态 + 端口，点击切换选中；
  - 右侧 2/3：版本、状态徽章、启动/停止按钮、详情卡片（运行状态/端口/来源/安装时间/字符集/root 密码/数据目录/配置文件/安装目录）、管理操作按钮组；
  - 操作：常用配置、修改配置文件、修改端口、查看日志、root 密码、打开安装目录、卸载（前 5 项为 `ToolWindowBase` 子窗口，见 `MySqlToolWindows.cs`）；
  - 2 秒轮询运行状态，带状态签名比较，未变化不重建界面避免打断点击。
- **MySQL 服务** `Services/MySqlService.cs` + `Models/DbModels.cs` + `Services/IniDocument.cs`：
  - 拉取 `https://raw.githubusercontent.com/daenmax/daen-env/main/remote/db.json`（经代理/加速规则，缓存 `data/cache/db.json`），解析 `{ "MySQL": { 版本: url } }`；
  - 安装：解压 zip 并去掉首层目录到 `<安装根目录>\<版本>` → 生成 my.ini（9.5.0+ 不写 `innodb_log_file_size`）→ `--initialize-insecure` 初始化 → 临时启动 → 设置 root 密码 `root` → 停止；
  - 启动/停止：优先 pid 文件/进程路径识别实例；端口占用抛 `MySqlPortOccupiedException`；`StartAsync` 发现未初始化数据目录会自动初始化；停止用 `mysqladmin shutdown` 失败回退强杀；
  - 修改端口（运行中自动停止→改 my.ini→启动）、修改常用配置/原始 my.ini、修改 root 密码（`ALTER USER` 重试 3 次）、读取日志尾部、卸载（停止后删目录）；
  - 元数据（root 密码/安装时间）保存在 `data/config/mysql.json`；错误日志在 `<datadir>\mysql_error.log`，my.ini 额外写入 `pid-file`。
- **提权恢复**：`App.xaml.cs` 新增 pending action `install-mysql`（版本 + 安装根目录），启动时加载 `db.json`。
- **菜单与资源**：移除 Python 一级分类及文案；一级/二级分类图标换为 `DaenEnv/Assets/icons/*.png`（嵌入资源，NavigationViewItem 用 `ImageIcon` 异步加载）；Logo 替换为 `素材/logo` 新图（`Assets/logo/logo_64.png`、`logo.ico`）。
- 子窗口外观切换统一由 `ToolWindowBase.OpenWindows` 在 `App.ApplyAppearance` 中刷新。

## 当前进度（截至第三轮）
- 已完成：Java 模块、MySQL 模块（安装/启动停止/配置/端口/日志/root 密码/卸载）、设置数据目录配置、新菜单图标与 Logo、移除 Python；`dotnet build -c Debug` 0 警告 0 错误，Debug 启动冒烟通过。
- 进行中：无。
- 未开始：PostgreSQL、Redis、文件服务器、Nginx、常用功能页面；Releases 发布。

## 关键决策（第三轮补充）
- MySQL 的 db.json 使用 raw.githubusercontent.com 原始地址，以便复用 Java 相同的代理/GitHub 加速逻辑（用户给出的 github.com/blob 页面等价于该 raw 地址）。
- MySQL 安装路径固定为 `<根目录>\<版本>`（扁平化解压首层目录），与多版本共存模型匹配；每版本独立 my.ini/data/日志/pid。
- MySQL 初始化严格参考 `素材/mysql相关文件` 的脚本参数，版本 >= 9.5.0 去掉 `innodb_log_file_size`；初始化后停止临时服务，由用户点击“启动”再运行。
- MySQL 工具子窗口统一继承 `ToolWindowBase`（自定义标题栏 + 主题材质应用），无需管理员权限；仅当安装根目录不可写且非管理员时走提权 pending action。

## 踩过的坑（第三轮补充）
- **MySqlPage 中同时 `using Microsoft.UI.Xaml.Shapes` 与 `System.IO`**：`Path` 会歧义，写 `System.IO.Path` 全名。
- **SettingsPages.BuildData 原先未声明 `settings` 变量**：新增安装目录卡片时需在方法开头取 `SettingsService.Instance.Settings`。
- **MySQL 页面轮询重建会吞按钮点击**：改为比较状态签名字符串，仅在状态变化时重建列表/详情。
- **列表行透明背景区域无法点击**：未选中时也设置 `Transparent` 画刷，整行可响应 Tapped。

## 最新变更（第四轮：MySQL 9.x 安装修复、错误弹窗复制日志、安装按钮位置、下载管理器分类）
- **MySQL 9.x 初始化失败修复**：`log-error` / `pid-file` 改写到 `<安装目录>\mysql_error.log`、`<安装目录>\mysqld.pid`，不再放在 `data\` 内。原因：MySQL 9.7 在 `--initialize-insecure` 时会先创建错误日志文件，若日志位于 data 目录会导致 “data directory has files in it”（MY-010457 / MY-013236）而中止。旧版本已生成的 my.ini 仍按其配置的日志路径读取，不受影响。
- **MySQL 安装失败弹窗**：`MySqlInstallDialog` 安装/端口占用失败时先关闭安装弹窗（WinUI 单 ContentDialog 限制），再弹出可滚动错误详情对话框，主按钮“复制日志”写入系统剪贴板，关闭按钮返回页面；页面行状态也会刷新。
- **MySQL 安装按钮位置**：从页面顶部右侧移到左侧“已安装版本”列表卡片最底部，`HorizontalAlignment=Stretch`，宽度与列表一致。
- **下载管理器**：
  - 任务按创建顺序倒序展示（最新下载的在最上）；
  - 新增“下载中 | 已完成”分类标签（自绘按钮 + 底部蓝色指示条，`DownloadWindow.DownloadTab`），“下载中”包含未完成任务（排队/下载/暂停/失败），“已完成”只含 Completed；
  - 分页按需重建行（使用顺序签名，防止进度刷新打断），下载中标签显示暂停全部/继续全部，已完成标签隐藏；空状态文案分页区分。
- 语言包新增 `Download.Tab.*`、`Download.EmptyActive/Completed`、`MySql.InstallFailed.Title/CopyLog`。Debug 编译 0 警告 0 错误。

## 最新变更（第五轮：路径 # 修复、安装目录校验、固定安装按钮、复制日志不关闭、下载管理器）
- **MySQL 路径含 `#` 导致配置截断修复**：实测 5.7/9.7 的 my.ini 中未加引号的 `basedir`/`datadir` 遇到 `#` 会被当注释截断（如 `D:/code/c#/...` 被解析成 `D:/code/c`），导致 5.7 启动失败、9.7 初始化失败。修复：
  - `BuildDefaultConfig` 为 `basedir`/`datadir` 加双引号；
  - `EnsureConfigFile` 对已有 my.ini 调用 `NormalizeConfigPaths`，自动给含 `# ;` 空格等特殊符号的路径键补引号。
- **数据库安装目录校验** `Services/InstallPathValidator.cs`：
  - 禁止特殊字符 `# ; % ' " < > | ? *`、控制字符、非盘符冒号、尾随空格/点、非绝对路径；
  - `MySqlService.ResolveInstallRoot()` 在自定义目录无效、或默认目录（exe 同级 Extensions\MySQL）含非法字符时返回空串；
  - 设置-数据 MySQL 安装目录：默认目录无效时输入框留空并显示红字提示；输入实时校验，无效路径不保存；占位提示“请设置有效的 MySQL 安装目录”；
  - MySQL 页点击“安装”时若目录为空/无效，弹窗提示“请先设置安装目录”，可点击“去设置”跳转设置-数据。
- **MySQL 安装按钮固定底部**：左侧卡片改为 Grid（标题 Auto / 列表 ScrollViewer Star / 安装按钮 Auto），按钮始终固定在列表容器最底部，宽度与列表一致。
- **可复制日志弹窗** `Views/ErrorDialogHelper.cs`：安装失败、启动/停止失败统一使用可滚动错误弹窗；主按钮“复制日志”复制到剪贴板后弹窗不关闭（`Cancel=true` 并把按钮改为“已复制”），点“关闭”才退出。
- 语言包新增 `Common.CopyLog/Copied`、`Settings.Data.DirInvalidChars/DirInvalidPath/MySqlDefaultInvalid/MySqlDirPlaceholder`、`MySql.StartFailedTitle/StopFailedTitle/InstallDirRequired.*`。Debug 编译 0 警告 0 错误。

## 最新变更（第六轮：停止按钮黄色、数据库管理、用户管理、root 连接权限）
- **停止按钮**：新增 `App.xaml` 的 `StopActionButtonStyle`（#FFFFB900 黄色警告背景 + 深色文字，含悬停/按下/禁用状态），MySQL 运行中按钮使用该样式。
- **MySQL 详情页**：资料卡新增“连接账号”（root@localhost）与“版本号”；管理操作新增“数据库管理”“用户管理”，按钮网格改为 3 行。
- **MySqlService 管理能力**：
  - 通用 SQL 执行 `ExecuteSqlAsync` / 查询 `QueryLinesAsync`（mysql 客户端 `--batch --skip-column-names --raw`）；
  - 数据库：`GetDatabasesAsync` / `CreateDatabaseAsync`（默认 utf8mb4 / utf8mb4_unicode_ci）/ `DropDatabaseAsync`（保护 mysql、information_schema、performance_schema、sys）；
  - 用户：`GetUsersAsync`（查 mysql.user）/ `CreateUserAsync` / `DropUserAsync` / `ChangeUserPasswordAsync`（修改 root@localhost 时同步本地连接密码与 root@% 密码）/ `GetUserGrantsAsync`（解析 SHOW GRANTS，注意 `GRANT USAGE ON *.*` 不算全局权限）/ `UpdateUserDatabaseAccessAsync`（按勾选 GRANT/REVOKE ALL PRIVILEGES ON db.*）/ `SetRootRemoteAccessAsync`（开启：创建/更新 root@% 并授予 ALL PRIVILEGES ON *.* WITH GRANT OPTION；关闭：DROP USER root@%）。
  - 新增模型 `MySqlUserInfo` / `MySqlUserGrants`，常量 `MySqlService.RootConnectionAccount = "root@localhost"`。
- **数据库管理窗口** `MySqlDatabasesWindow`（`Views/MySqlManagementWindows.cs`）：数据库列表 + 创建表单（名称/字符集/排序规则）+ 删除（系统库禁用且显示“系统”标记，删除二次确认）。
- **用户管理窗口** `MySqlUsersWindow`：
  - 左侧：root 远程连接开关（`%`）、创建用户（用户名/主机默认 %/密码）、用户列表（选中高亮，标识当前连接账号 root@localhost）；
  - 右侧：删除用户（root@localhost 不可删）、修改密码、数据库访问权限勾选列表 + 保存；
  - 用户拥有全局权限时显示说明并禁用按库授权编辑；未启动 MySQL 时窗口控件禁用并提示。
- 新增语言包键（数据库/用户管理、连接说明、错误提示等），中英文同步。Debug 编译 0 警告 0 错误。
- **回答连接权限**：软件连接固定使用 `root@localhost`；页面可在“用户管理”查看并开启/关闭 `root@%` 远程访问，创建用户时可自由填写主机（`%` 或 `localhost` 等），并可修改任意用户密码与按库授权。

## 最新变更（第七轮：数据库/用户管理列表化、隐藏系统项、中文下拉、配置窗口修复）
- **隐藏系统项**：
  - 数据库管理页面过滤 `mysql / information_schema / performance_schema / sys`，不展示；
  - 用户管理页面隐藏 `root` 与默认系统账号 `mysql.sys / mysql.session / mysql.infoschema`；
  - 用户授权与数据库分配界面的数据库列表同样过滤系统库（含 mysql），服务层回收权限时跳过系统库。
- **数据库管理重做**（`Views/MySqlDatabasesWindow.cs` 新文件，旧类已从 `MySqlManagementWindows.cs` 移除）：
  - 列表列：数据库名、字符集（Tooltip 显示排序规则）、已分配用户（多个用“、”隔开）；
  - 顶部“添加数据库”按钮打开弹窗（数据库名输入 + 字符集/排序规则下拉）；
  - 行右键菜单：分配用户、分隔线、删除数据库；分配用户弹窗列出可见用户复选框（全局权限用户标记并禁用）。
  - 新增服务 `GetDatabaseDetailsAsync`（查询 information_schema.SCHEMATA）与模型 `MySqlDatabaseInfo`。
- **用户管理重做**（`MySqlUsersWindow` 列表 + 右键菜单 + 弹窗）：
  - 列：用户名、密码、数据库权限（多个用“、”隔开）、连接权限、锁定状态；
  - 顶部按钮“添加用户”打开弹窗（用户名/密码/确认密码/中文连接权限下拉/数据库权限勾选）；
  - 行右键菜单：修改密码、修改数据库权限、修改连接权限、修改锁定状态、分隔线、删除；
  - 密码列：本软件创建/修改过的用户从 `mysql.json` 元数据读取显示，外部已有用户显示 `******`；
  - 连接权限使用中文下拉：`仅本机（localhost）` / `任意主机（%）`；修改连接权限用 `RENAME USER`；
  - 锁定状态读取 `mysql.user.account_locked`，通过 `ALTER USER ... ACCOUNT LOCK/UNLOCK` 修改；
  - 工具栏保留“允许 root 远程连接（%）”开关（root 不在列表中显示）。
- **元数据扩展**：`MySqlInstanceMeta.UserPasswords` 保存本软件管理的用户密码；`MySqlService` 新增 `ChangeUserHostAsync`、`SetUserLockedAsync`、`GetStoredUserPassword`、`IsHiddenDefaultUser`，`GetUsersAsync` 查询 `account_locked`（旧版本字段缺失时回退）。
- **修改配置文件窗口**：`MySqlConfigFileWindow` 编辑框显式设置 `MinHeight=380`、`VerticalAlignment/HorizontalAlignment=Stretch`，解决只显示一行 `[mysql]` 的问题。
- **常用配置窗口**：`character-set-server / collation-server / default-storage-engine / max_connections / innodb_buffer_pool_size / wait_timeout / max_allowed_packet` 改为固定选项下拉框（当前值不在选项内自动追加），仅 `init_connect` 保留文本输入。
- 语言包同步新增键，Debug 编译 0 警告 0 错误。

## 最新变更（第八轮：卸载按钮位置、排序规则推荐、复制菜单、动态锁定、退出保留服务、配置窗口根因）
- **卸载按钮**：从“管理操作”按钮组移到版本头部，紧跟“启动/停止”按钮左侧（红色文字按钮），管理操作恢复为 4×2 布局。
- **排序规则按版本推荐**：
  - `MySqlService.IsVersionAtLeast80 / GetRecommendedCollation / GetCollationOptions`；
  - MySQL 8.0+（8.4.13.1 / 9.7.4.1 / 26.10.0.1）推荐并默认选中 `utf8mb4_0900_ai_ci`（官方 8.0 默认排序规则）；
  - MySQL 5.7 推荐并默认选中 `utf8mb4_unicode_ci`（5.7 不支持 0900 系列）；
  - 新建数据库弹窗与常用配置的排序规则下拉按版本过滤/默认选择；`CreateDatabaseAsync` 未传排序规则时也按版本取推荐值。
- **用户右键菜单**：新增“复制用户名”“复制密码”（外部用户密码未知时复制密码禁用）；“修改锁定状态”改为动态菜单项：未锁定时显示“锁定”、已锁定时显示“解锁”，点击直接执行 `ACCOUNT LOCK/UNLOCK` 不再弹窗。
- **修改配置文件窗口真正根因修复**：`TextBox` 初始化时先设置了多行 `Text`，再设置 `AcceptsReturn=true`，导致文本按单行模式处理只显示首行 `[mysql]`。改为先设置 `AcceptsReturn=true`/`TextWrapping`，再赋值 `editor.Text`，并固定编辑区高度 420。
- **退出时保留服务设置**：`AppSettings.KeepServicesRunningOnExit`（默认 true）；设置-常规新增“退出行为”卡片，可选退出时是否保留正在运行的服务；`App.ExitApplication` 在关闭前若设置为不保留，则后台线程同步调用 `MySqlService.StopAllRunningServicesAsync()` 停止扫描到的运行中 MySQL 实例。
- 语言包新增对应键，Debug 编译 0 警告 0 错误。
- **root 连接权限说明**：软件自身固定以 `root@localhost` 连接；用户管理工具栏“允许 root 从任意主机连接（%）”勾选会创建/更新 `root@%` 并授予 ALL PRIVILEGES WITH GRANT OPTION（同时保留 root@localhost）；取消勾选只删除 `root@%`，root@localhost 不受影响。

## 最新变更（第九轮：数据库排序列、下载管理器清空）
- **数据库管理列表**新增“排序规则”列：列顺序为 数据库名 | 字符集 | 排序规则 | 已分配用户；列宽权重调整为 12/10/17/26。
- **下载管理器新增“清空”按钮**（工具栏暂停全部/继续全部右侧，无任务时禁用）：
  - 点击弹窗询问是否同步删除 temp 文件：主按钮“清空并删除文件”、次按钮“仅清空记录”、关闭“取消”；
  - `DownloadService.ClearAll(bool deleteTempFiles)`：取消并清空所有任务、清空持久化 tasks.json；删除文件时对快照中的 temp 文件后台重试删除（防止下载流占用），若用户立即重新下载同名文件则跳过删除避免误删。
- 语言包同步新增键，Debug 编译 0 警告 0 错误。

## 最新变更（第十轮：安装 MySQL 按版本推荐字符集/排序规则）
- `MySqlService.GetRecommendedCharset(version)`（统一 utf8mb4）与 `GetRecommendedCollation(version)`（8.0+ `utf8mb4_0900_ai_ci`，5.7 `utf8mb4_unicode_ci`）应用于：
  - 安装生成 `my.ini`：`character-set-server`、`collation-server`、`init_connect`、`[mysql]/[client] default-character-set` 均按版本生成；
  - `BuildInstalledInfo` 读取缺失字符集时的默认值、`CreateDatabaseAsync` 未传字符集/排序规则时的默认值；
  - 新建数据库弹窗与常用配置弹窗的字符集/排序规则默认项。
- Debug 编译 0 警告 0 错误。

## 最新变更（第十一轮：PostgreSQL / Redis 模块）
- **共享目录服务**：新增 `Services/DbCatalogService.cs` 统一加载/缓存 `remote/db.json`（MySQL/PostgreSQL/Redis 共用，一次请求）；`MySqlService` 目录加载改为转发到该服务。
- **PostgreSQL 模块**（`PostgreSqlService.cs`、`PostgreSqlPage.cs`、`PostgreSqlInstallDialog.cs`、`PostgreSqlToolWindows.cs`）：
  - 解压 EDB binaries zip（扁平化 `pgsql/` 首层目录）到 `<安装根目录>\<版本>`；
  - `initdb` 初始化 data 目录（UTF8、`--locale=C`、`-A scram-sha-256`、`--pwfile` 默认密码 postgres），写入 `postgresql.conf` 端口 5432 / listen_addresses='localhost' / password_encryption；
  - `pg_ctl` 启动/停止，状态识别 pid 文件 + postgres 进程路径；端口默认 5432；
  - 页面：左列表+底部安装、右侧详情/启动停止/卸载（启动左侧）/常用配置/配置文件/端口/日志/修改密码/打开目录；安装/启动失败使用可复制日志弹窗；
  - 注意：`pg_ctl start` 禁止重定向 stdout/stderr（postgres 子进程会继承管道导致 ReadToEndAsync 永久挂起），改用不捕获输出的 `RunProcessNoCaptureAsync`；
  - 默认安装根目录 `exe同级\Extensions\PostgreSQL`，设置-数据新增安装目录（特殊字符校验，默认目录非法时留空并提示设置）。
- **Redis 模块**（`RedisService.cs`、`RedisPage.cs`、`RedisInstallDialog.cs`、`RedisToolWindows.cs`）：
  - 解压 zip（兼容 redis-windows msys2 与旧版原生 Windows 构建）到 `<根目录>\<版本>`，校验 `redis-server.exe` / `redis-cli.exe`；
  - 生成 `redis.conf`（bind 127.0.0.1、port 6379、dir 数据目录、logfile、dbfilename、save、maxmemory、maxmemory-policy、appendonly、databases 等）；启动时以工作目录 + 相对配置名 `redis.conf` 运行（msys2 版本要求）；
  - 启动等待端口、停止优先 `redis-cli shutdown` 失败回退结束进程；状态识别 `redis-server` 进程路径；
  - 页面与管理操作：常用配置（maxmemory / policy / appendonly / databases 下拉）、配置文件、修改端口、查看日志、修改密码（`CONFIG SET requirepass` + 同步 redis.conf）、打开目录、卸载；
  - 默认安装根目录 `exe同级\Extensions\Redis`，设置-数据新增安装目录。
- **App / 设置**：菜单 PostgreSQL/Redis 页签接入；`AppSettings` 新增 `PostgreSqlInstallDir`/`RedisInstallDir`；提权恢复新增 `install-postgresql`/`install-redis`；退出不保留服务时依次停止 MySQL/PostgreSQL/Redis；语言包中英文同步新增约 100 个键。
- **实测（服务层临时控制台 harness）**：
  - Redis 8.12.2：安装 → 启动 → 修改密码 → 停（带密码）→ 再启动 → 停止全部通过；
  - PostgreSQL 19.0：解压 → initdb → 启动 → 修改 postgres 密码（psql 验证新密码可连接）→ 停止 → 再启动 → 停止全部通过。
- Debug 编译 0 警告 0 错误。

## 最新变更（第十二轮：PG 管理补全、Redis 配置扩展、绑定地址/IPv6、自动安装、文案与按钮修复）
- **PostgreSQL 数据库/用户管理**（`Views/PostgreSqlManagementWindows.cs` + `PostgreSqlService` psql 方法）：
  - 数据库管理：列表展示 数据库名/编码/所有者/已分配用户；添加数据库（UTF8/GBK/LATIN1）、删除（`DROP DATABASE ... WITH (FORCE)`）；右键分配用户/删除；创建时 `REVOKE ALL ON DATABASE ... FROM PUBLIC` 使分配控制生效；隐藏 postgres/template0/template1；
  - 用户管理：列表展示 用户名/密码/数据库权限/连接权限(LOGIN/NOLOGIN)/角色权限(普通/CREATEDB/SUPERUSER)；添加用户弹窗（密码、登录权限、角色权限、数据库勾选）、右键复制用户名/密码/改密码/改数据库权限/动态允许或禁止登录/修改角色权限/删除；删除用户前先在各数据库 `REASSIGN OWNED ... TO postgres` 避免对象依赖失败；
  - 密码元数据扩展 `PostgreSqlInstanceMeta.UserPasswords`；面板详情新增“默认数据库 postgres”；管理操作新增数据库管理/用户管理按钮。
- **修改密码提示“修改失败：”修复**：MySQL/PG/Redis 密码窗口原先在 `Task.Run` 后台线程访问 `TextBox/PasswordBox` 属性导致异常且消息为空；改为 UI 线程先取值再传后台。
- **提示语全面检查**：PG/Redis 不再复用 MySQL 专属文案，新增通用 `Db.Config.Saved/RestartHint/ConfigFile.Saved/Port.Sub/PortOccupied/Password.Success/Uninstall.Title/Log.Title/Detail.Bind` 等；移除常用配置窗口顶部常驻重启提示（改为保存成功后状态提示），修复 Redis 保存后提示“重启 MySQL”等问题；已确认 PG/Redis 卸载标题、日志标题、端口占用、配置保存等提示正确。
- **Redis 常用配置扩展**：新增数据保存目录（dir，可选文件夹）、RDB 快照名（dbfilename）、appendfsync、timeout、maxclients、tcp-keepalive、loglevel、protected-mode 下拉/输入；`UpdateCommonConfig` 对 dir 自动建目录并转正斜杠；生成默认配置包含这些选项。
- **监听地址 + IPv6（MySQL/PG/Redis）**：新增 `BindAddressHelper/BindEditor`，下拉可选 127.0.0.1 / localhost / 本机局域网 IPv4 / 当前自定义值，并支持“同时支持 IPv6”复选框（本机加 ::1，局域网加 ::）；MySQL 5.7 回退单 `::`，8.0.13+ 逗号列表；PG 写入 `listen_addresses='...'`；Redis `bind a b`；详情页新增监听地址展示；MySQL 默认配置新增 `bind-address=127.0.0.1`。
- **设置-常规**：新增“自动安装”卡片（`AutoInstallAfterDownload` 默认 true，“下载完成后自动安装”）；Java/MySQL/PostgreSQL/Redis 安装弹窗记录本会话新发起的下载，下载完成后自动触发安装流程（已下载的旧缓存不自动触发）。
- **卸载按钮样式**：新增 `DangerActionButtonStyle`（#FFC42B1C 红底白字，悬停/按下/禁用态），MySQL/PG/Redis 页面头部卸载按钮统一使用。
- **实测**：PG 19.0 数据库/用户创建、授权、psql 实际登录建表、改密、改角色、禁止登录、回收权限、删除用户（含对象转交）、删除数据库、停止通过；Redis 8.12.2 扩展配置（含 `bind 127.0.0.1 ::1`）保存、启动、停止通过。Debug 编译 0 警告 0 错误。

## 最新变更（第十三轮：卸载限制、隐藏安装来源、默认窗口尺寸、Java 双栏重构）
- **卸载按钮限制**：MySQL / PostgreSQL / Redis 详情页头部卸载按钮仅在服务停止且非操作中时可用（`IsEnabled = !busyForThis && !isRunning`），并设置悬停提示“请先停止服务再卸载”；运行中禁用。
- **隐藏安装来源**：MySQL / PostgreSQL / Redis 详情卡片移除“安装来源”字段并重排字段行（来源模型属性/语言键保留未使用）。
- **默认窗口尺寸**：`AppSettings.DefaultWindowWidth/Height` 改为 1060×720。
- **Java 三个厂商页面重构**（`JavaPage.cs`）：
  - 改为与数据库页面一致的双栏布局：左侧已安装版本列表 + 底部固定“安装新 Java”按钮；顶部厂商图标/名称/官网链接；右侧版本详情。
  - 详情字段：Java 版本、默认 JDK、发行商/厂商、架构平台、安装时间、net.properties 路径、java.exe 路径、安装目录（数据来自 JDK `release` 文件与目录创建时间）。
  - 头部操作：设为默认（主按钮，默认项禁用）、卸载（红色实心 Danger 样式，默认 JDK 禁止卸载并有提示）；管理操作：修改配置文件（net.properties）、打开安装目录。
  - 新增 `JavaConfigFileWindow`（`JavaToolWindows.cs`）编辑 `conf\net.properties`（JDK 8 回退 `jre\lib\net.properties`），多行 TextBox 先设属性后赋值、高度 420；保存时无写权限走提权 pending action `write-java-config`（base64 传内容），恢复后写文件并提示；`JavaService` 新增 `FindNetPropertiesPath` / `SaveNetProperties` / release 信息读取，`InstalledJava` 新增 JavaVersion / Implementor / Platform / InstalledAt / NetPropertiesPath。
- 两轮期间的修复一并保留：PG 数据库/用户管理、Redis 配置扩展（dir/dbfilename/timeout/maxclients 等）、绑定地址+IPv6、设置-常规自动安装、密码窗口跨线程修复、PG/Redis 提示语修正、通用危险按钮样式、PG 删除用户前 REASSIGN OWNED、Redis bind 多值不整体加引号等。
- Debug 编译 0 警告 0 错误；PG 19.0 管理与 Redis 8.12.2 扩展配置/绑定测试通过。

## 最新变更（第十四轮：修复不同厂商同版本 JDK 串页）
- **问题**：OpenJDK 与 Azul Zulu 均有 27.0.1.1，旧扫描逻辑对所有厂商都按“目录名包含版本号”匹配，导致安装任意一个后两个页面都显示同一目录。
- **修复**：
  - `JavaService.GetVendorDirectoryPrefix/GetInstallFolderName`：安装目录改为 `<厂商前缀><版本号>`，如 `OpenJDK27.0.1.1`、`OracleJDK27.0.1.0.3`、`AzulZulu27.0.1.1`；
  - `InstallFromZipAsync` 签名新增 vendorName/version，扁平化解压 zip 首层目录到上述目标目录；
  - `ScanInstalled` 优先匹配精确的厂商前缀目录；旧目录按名称/`release IMPLEMENTOR` 归属判断（zulu/azul -> Azul Zulu，openjdk -> OpenJDK，oracle -> Oracle JDK，旧版 `jdk-*` 仅归 OpenJDK/Oracle），不再跨厂商显示。
  - 已同步更新 JavaInstallDialog 与 App 提权重启恢复调用。
- Debug 编译 0 警告 0 错误。

## 最新变更（第十五轮：明文密码框、保存密码、Redis 配置密码同步、窗口任务栏图标）
- **密码输入明文显示**：MySQL/PG/Redis 密码窗口、MySQL/PG 用户管理的新增用户与修改密码弹窗、根密码弹窗全部将 `PasswordBox` 改为普通 `TextBox`，输入密码直接明文显示。
- **保存密码（仅同步软件记录）**：MySQL root 密码窗口与 PostgreSQL postgres 密码窗口新增“保存密码”按钮；调用 `MySqlService.SaveRootPasswordWithoutChange` / `PostgreSqlService.SavePasswordWithoutChange` 仅更新 `data/config/mysql.json` / `postgresql.json` 元数据，不执行任何数据库改密命令，适用于外部工具修改密码后告知软件最新密码；按钮不受服务运行状态限制。
- **Redis requirepass 同步**：新增 `RedisInstanceMeta` 与 `data/config/redis.json`；`RedisService` 新增元数据读写、`GetStoredPassword`、`SyncPasswordsFromConfig`；扫描/`BuildInstalledInfo`、`SaveConfigText`（修改配置文件保存）、`ChangePasswordAsync` 都会以配置文件 `requirepass` 为准同步元数据；`App` 启动时调用 `SyncPasswordsFromConfig()` 检查所有已安装 Redis 配置与保存密码一致性；卸载移除元数据。实测修改配置添加/移除 requirepass 后列表密码与元数据均正确更新。
- **窗口任务栏/预览图标**：`IconHelper.EnsureAppIconExtracted()` 将内嵌多尺寸 `logo.ico` 释放到 `data/cache/app.ico`（与内嵌资源字节比对，升级自动刷新）；新增 `Views/WindowIconHelper.cs`，参照 DaenLauncher 按 16x16 / 32x32 创建图标句柄并发送 `WM_SETICON`（ICON_SMALL/ICON_BIG）+ `SetClassLongPtr`（GCLP_HICON/SM），句柄由各窗口字段长期持有；已应用于 MainWindow、SettingsWindow、DownloadWindow、ToolWindowBase（所有子窗口）。
- Debug 编译 0 警告 0 错误。

## 最新变更（第十六轮：修复 Redis 换行导致 requirepass 无法读取）
- **根因**：WinUI `TextBox` 保存配置时返回的换行可能是单独的 `\r`；`RedisService.GetDirective` 只按 `\n` 拆分，导致整个 `redis.conf` 被当作一行（首字符 # 注释）从而读不到 `requirepass`，面板显示“未设置（无密码）”。实测用户机器上 `redis.conf` 确实为纯 `\r` 换行。
- **修复**：
  - `RedisService.GetDirective` 同时兼容 `\r\n` / `\n` / `\r`；
  - `RedisService.SaveConfigText` 写入前统一规范为 `\r\n`；`EnsureConfigFile` 对已有纯 `\r` 配置自动修复；
  - `PostgreSqlService.GetConfigText/SaveConfigText`、`MySqlService.SaveConfigText/NormalizeConfigPaths`、`JavaService.SaveNetProperties` 同样统一换行，避免 MySQL/PG/Java 配置文件被 TextBox 保存为纯 `\r`；
  - 保留启动时 `SyncPasswordsFromConfig()` 同步元数据。
- 验证：直接读取用户现有纯 `\r` 的 `D:\Program Files\db\Redis\8.12.2\redis.conf` 已能正确读出 `requirepass=123123a`。Debug 编译 0 警告 0 错误。

## 最新变更（第十七轮：Redis 支持清空连接密码）
- `RedisService.ChangePasswordAsync` 允许 newPassword 为空：通过 `CONFIG SET requirepass ""` 清除运行时密码，并用 `SetDirective` 移除 redis.conf 中的 requirepass 行，同时同步元数据为空。
- `RedisPasswordWindow` 新增“清空密码”按钮（带确认弹窗），运行中可用；点击后更新面板密码为空并显示“连接密码已清空（无密码）”；修改密码与清空操作期间互斥禁用。
- 语言包新增 `Redis.Password.Clear/Clear.Title/Clear.Confirm/Cleared`。
- 实测 Redis 8.12.2：设置密码 → 重启 → 清空密码 → 配置无 requirepass → 无密码重启启动/停止全部通过；Debug 编译 0 警告 0 错误。

## 最新变更（第十八轮：FTP 与 WebDAV 文件服务器模块，移除 SFTP）
- **菜单与图标**：移除 SFTP（`Page.SFTP` 语言键、`ic_sftp.png` 备份到 `.trash/DaenEnv/Assets/icons/ic_sftp.png` 后删除）；文件服务器二级菜单改为 FTP / WebDAV；一级分类图标换为 `素材/侧边栏/一级分类/文件服务器_64.png`，WebDAV 图标新增 `Assets/icons/ic_webdav.png`（来自 `素材/侧边栏/二级分类/WebDav_64.png`）；`IconHelper.IconSftpResource` 改为 `IconWebDavResource`。
- **依赖**：`DaenEnv.csproj` 新增 `FubarDev.FtpServer` 3.1.2、`FubarDev.FtpServer.FileSystem.DotNet` 3.1.2、`NWebDav.Server` 0.1.36、`NWebDav.Server.HttpListener` 0.1.36、`Microsoft.Extensions.DependencyInjection` / `Logging` 10.0.16，并显式引用 `Newtonsoft.Json` 13.0.4 覆盖 FubarDev 传递引入的 9.0.1（避免 NU1903 漏洞警告）。
- **模型与公共能力**：
  - `Models/FileServerModels.cs`：`FileServerUser`（用户名/密码/根目录 `/` 相对路径/可写/启用）、`FtpConfig`、`WebDavConfig`、默认值常量（FTP 默认 21、WebDAV 默认 8080、默认账号 admin/admin）。
  - `Services/IFileServerService.cs`：文件服务器公共接口（启停、配置/用户/根目录、原始配置、日志、连接地址）。
  - `Services/FileServerUtils.cs`：用户根目录规范化（禁止 `..`/非法字符、锁定在服务器根目录内）、端口检测、用户名校验。
  - `Services/FileServerLog.cs`：日志追加（5MB 滚动 `.old`）、末尾读取、清空；`FileServerLoggerProvider` 转发 FubarDev 日志。
  - `DataPathService` 新增 `LogsDir`（`data/logs`）并加入启动创建目录列表。
- **FTP 服务** `Services/FtpService.cs`（进程内 FubarDev.FtpServer，不下载安装）：
  - 配置 `data/config/ftp.json`；日志 `data/logs/ftp.log`；默认根目录 `data/ftp/root`；默认账号 admin/admin。
  - 成员认证用自定义 `IMembershipProvider`（返回带 `ClaimTypes.Name`、HomePath/UserId/GroupId 及自定义根目录/写权限 Claim 的 `ClaimsPrincipal`）；自定义 `IFileSystemClassFactory` 按用户根目录创建 `DotNetFileSystem`，只读用户套 `ReadOnlyUnixFileSystem` 包装器（写操作抛 `FileUnavailableException`，FTP 返回 550）；支持端口/监听地址/最大连接数/空闲超时/被动端口范围/PASV。
  - 连接日志：FubarDev 内置 ILogger 输出连接开始/关闭（日志中可见 Connected/Connection closed）以及自记录登录成功/失败、挂载目录。
- **WebDAV 服务** `Services/WebDavService.cs`（进程内 NWebDav.Server + HttpListener）：
  - 配置 `data/config/webdav.json`；日志 `data/logs/webdav.log`；默认根目录 `data/webdav/root`；默认账号 admin/admin。
  - 手动解析 `Authorization: Basic`（Base64 UTF-8）校验账号；匿名只读开关（无凭据且开启时允许读/列举，写方法 403）；只读用户拒绝 PUT/DELETE/MKCOL/MOVE/COPY/PROPPATCH/LOCK/UNLOCK/POST（403）；按用户根目录缓存 `DiskStore` + `WebDavDispatcher`，通过 `PrincipalHttpContext` 注入登录 Principal；逐请求记录 `方法 路径 user=.. -> 状态码`。
  - 监听地址：`127.0.0.1` / `localhost` 非管理员可用；`0.0.0.0` 映射为 `http://+:port/`，普通权限会拒绝访问并提示使用 127.0.0.1/localhost、以管理员运行或配置 URL ACL。
- **界面**（`Views/FileServerPage.cs` 为 FTP/WebDAV 共用页面）：
  - 顶部协议图标/名称/说明 + “连接信息已复制”提示；主体状态徽章 + 连接 URL + 启动/停止按钮（红色停止沿用 StopActionButtonStyle）；服务器信息卡片（状态/监听地址/端口/连接地址/用户数/当前连接或匿名只读/根目录/FTP 最大连接数、空闲超时、被动端口范围/配置文件/日志文件）；管理操作按钮组（常用配置、修改配置文件、用户管理、根目录管理、查看日志、复制连接信息、打开根目录）。
  - 子窗口：`FtpToolWindows.cs`（FTP 常用配置）、`WebDavToolWindows.cs`（WebDAV 常用配置）、`FileServerToolWindows.cs`（原始 JSON 配置编辑、根目录管理、日志查看/清空/打开目录）、`FileServerUsersWindow.cs`（用户列表 + 工具栏/右键菜单：添加/编辑/修改密码/删除，根目录与读写权限，至少保留一个启用用户）。
  - 常用配置/原始配置保存时若服务正在运行自动停止→保存→重启；根目录与用户修改即时生效（新会话/请求生效）；`MainWindow` 接入 ftp/webdav 页面并在切换语言时刷新缓存页面。
  - 语言包中英同步新增约 100 个 `FileServer.*` / `Ftp.Detail.*` 键，`Page.SFTP` 替换为 `Page.WebDav`。
- **实测**：服务层临时控制台 harness（FTP 管理员 CRUD/重命名/建目录、只读用户 550 拒绝与目录逃逸拒绝、错误密码 530；WebDAV Basic 认证/401 正确 realm/CRUD/MOVE/MKCOL、只读用户 403 与跨目录 404、匿名只读 GET 200 + PUT 403、API 原始配置校验、0.0.0.0 绑定提示）；Debug 界面冒烟：FTP/WebDAV 页面渲染、点击启动后分别用 ftplib/urllib 实际登录读写成功；单文件 Release 发布（`dotnet publish` 同 build.bat 参数）后 FTP/WebDAV 同样启动并连接成功。Debug 构建 0 警告 0 错误。

## 踩过的坑（第十八轮补充）
- **HttpListener 自带 Basic 模式会改写 401 头**：设置 `AuthenticationSchemes.Basic` 后 HTTP.sys 强制把 `WWW-Authenticate` 替换为 `Basic realm=""`；改为 `Anonymous` 并手动解析 `Authorization` 头 + 自定义 `PrincipalHttpContext` 注入 Principal，401 才能返回完整 `Basic realm="DaenEnv WebDAV"`。
- **FubarDev 用户身份**：使用 `MemberValidationResult(MemberValidationStatus.AuthenticatedUser, IFtpUser)` 与 `IAccountInformation.User` 已过时且身份名会变成 anonymous；必须返回 `ClaimsPrincipal`（Name/HomePath/UserId/GroupId + 自定义 claims），文件系统工厂从 `IAccountInformation.FtpUser` 读取 claims。
- **FTP 只读拒绝状态码**：只读包装器抛 `UnauthorizedAccessException` 会被 FtpServer 转成 501 Syntax error；应抛 `FubarDev.FtpServer.FileSystem.Error.FileUnavailableException`，客户端收到 550。
- **FubarDev 传递依赖旧版 Newtonsoft.Json 9.0.1**：会触发 NU1903 漏洞警告，需显式引用 13.0.4 覆盖。
- **WebDAV 监听 0.0.0.0**：`http://+:port/` 需要管理员权限或 `netsh http add urlacl`，普通权限下会 `HttpListenerException (5)`；127.0.0.1 与 localhost 无需管理员。
- **FTP 默认端口 21 在 Windows 非管理员可绑定**，与 Linux 不同；默认配置仍用 127.0.0.1 避免暴露局域网。

## 最新变更（第十九轮：FTP/WebDAV IPv6、WebDAV 访问路径、用户管理与复制示例）
- **同时支持 IPv6（FTP / WebDAV）**：
  - `FtpConfig` / `WebDavConfig` 新增 `BindIpv6`、`IFileServerService` 新增 `BindIpv6`；两个常用配置窗口监听地址下拉下新增“同时支持 IPv6”复选框与说明（复用 `Bind.Ipv6`）。
  - FTP：`FtpService.ResolveServerAddress` 把配置映射为 FubarDev 的 ServerAddress：127.0.0.1/localhost + IPv6 → `localhost`（解析为 127.0.0.1 与 ::1）；0.0.0.0 或局域网 IP + IPv6 → `*`（监听所有 IPv4 与 IPv6）。
  - WebDAV：`BuildListenerPrefixes` 按地址生成多个 HttpListener 前缀（127.0.0.1 + IPv6 追加 `http://[::1]:port<path>/`；局域网 IP 追加 `[::]`）；普通权限下 127.0.0.1 与 `[::1]` 均可监听。
  - 页面“监听地址”字段在开启 IPv6 时显示“地址（同时支持 IPv6）”。
- **WebDAV 自定义访问路径**：
  - `WebDavConfig.PathPrefix` 默认 `/webdav`；`WebDavService.TryNormalizePathPrefix`（允许空→默认 /webdav、允许 `/` 根路径、仅字母数字 `- _ . ~`、多级用 `/` 分隔、拒绝 `..`）。
  - 常用配置窗口新增“访问路径（URL 前缀）”；原始配置校验同步；连接 URL 变为 `http://host:port/webdav/`；页面详情新增“访问路径”字段。
  - 新增 `PrefixStore` 包装 `DiskStore`：请求 URL 保留 `/webdav` 前缀（PROPFIND href / Destination 正确），委托 DiskStore 前剥离前缀，文件仍位于存储根目录而非 `root/webdav`。
  - 实测默认 `/webdav`、自定义 `/files`、根路径 `/`、匿名只读、PROPFIND href 包含前缀、旧路径 404 均正确。
- **用户管理增强（FTP / WebDAV 共用）**：
  - 根目录统一以 Windows 风格显示（`\`、`\public`），服务层内部仍规范化为 `/public`；占位符与提示同步修改。
  - 添加用户时输入用户名会自动把根目录设为 `\用户名`（用户手动修改根目录后不再覆盖）；编辑时保留原根目录。
  - 根目录和用户名服务端仍做 `..`/非法字符/根目录逃逸校验。
  - 右键菜单参考数据库用户管理扩展：复制用户名、复制密码、分隔线、修改密码、修改根目录、修改权限、启用/禁用账号（动态文案）、编辑用户、分隔线、删除用户；工具栏删除按钮与右键删除对 admin 禁用。
  - `FileServerUtils.IsProtectedAdmin` 保护默认管理员 admin（用户名不区分大小写）禁止删除；`FtpService.RemoveUser` / `WebDavService.RemoveUser` 服务层同步拒绝并抛 `FileServer.Users.AdminProtected`；编辑 admin 时用户名输入框禁用（不可改名）。
- **复制连接信息新增示例字段**：
  - 复制文本新增 `示例：<带账号密码的地址>`（`FileServer.Copy.Example`）：WebDAV 为 `http://user:pass@host:port/webdav/6.gif`（按当前访问路径），FTP 为 `ftp://user:pass@host:port/`；账号取第一个启用用户，无启用用户时使用 `user:password` 占位；用户名密码做 URL 编码。
- **验证**：服务层 harness 覆盖 FTP IPv6（`localhost` 双栈连接 ::1 登录读写、`*` 双栈 127.0.0.1 与 ::1 均可连接）、WebDAV IPv6（非管理员 `[::1]` 前缀访问 200）、路径前缀默认/自定义/根路径/匿名只读/PROPFIND href、admin 删除保护、`\public` 根目录规范化、原始配置含新字段；Debug 构建 0 警告 0 错误；界面截图确认 WebDAV 页面显示 `/webdav` 访问路径与 URL。

## 踩过的坑（第十九轮补充）
- **FubarDev FTP 双栈绑定**：ServerAddress 只接受单个地址/主机名，没有多地址配置；利用 `localhost` 在本机解析为 127.0.0.1 + ::1 实现回环双栈，利用 `*` 实现所有 IPv4 + IPv6 双栈（FubarDev MultiBindingTcpListener 内置支持）；局域网 IP 叠加 IPv6 时也会使用 `*`。
- **WebDAV 路径前缀与 PROPFIND**：不能简单把请求 URL 剥离前缀再交给 NWebDav，否则 PROPFIND 返回的 href 会缺少 `/webdav/` 导致客户端挂载异常；用 `PrefixStore` 保留请求 URL、仅在调用 DiskStore 时剥离前缀。
- **HttpListener 多前缀**：`http://127.0.0.1:port/path/` 与 `http://[::1]:port/path/` 可同时添加，非管理员在回环地址上可正常监听；`+` / `[::]` / 局域网 IP 仍需要管理员或 URL ACL。
- **用户根目录显示风格**：界面显示用反斜杠 `\用户名`，服务层存储/校验保持正斜杠 `/用户名`，避免影响路径解析与已有配置。

## 第十九轮补充修复（根目录自动跟随与复制格式）
- **添加用户根目录自动跟随**：原实现用 `syncingRoot` 布尔值在 `rootBox.TextChanged` 中判断是否手动修改，WinUI 的 TextChanged 异步触发导致第一次自动赋值后就被误判为用户手动修改，只保留 `\1`。改为记录 `lastAutoRoot` 并与当前文本比对：程序赋值后文本等于 `lastAutoRoot` 不标记手动修改，用户真正输入不同内容才标记；已实测输入 `1234` 时根目录完整变为 `\1234`。
- **复制连接信息格式调整**：去掉根目录/账号/说明行，固定为：
  - `协议：...`、`地址：...`、`主机：...`、`端口：...`、`示例：<无账号地址>、<带账号密码地址>`
  - WebDAV 示例：`http://host:port<访问路径>/文件名` 与 `http://用户名:密码@host:port<访问路径>/文件名`（用户名密码取第一个启用用户，无启用用户显示 `user:password`）
  - FTP 示例：`ftp://host:port/` 与 `ftp://用户名:密码@host:port/`
  - 新增语言键 `FileServer.Copy.ExampleFileName`（文件名/filename），已实测剪贴板输出符合格式。
- **示例占位符修正**：复制连接信息的示例不再取真实账号密码，WebDAV/FTP 统一使用占位文案（`FileServer.Copy.ExampleAuth` = 用户名:密码，`FileServer.Copy.ExampleFileName` = 文件名）。
- **滚动条遮挡启动按钮修复**：`FileServerPage` 的详情 StackPanel 增加右侧 16px 边距，给纵向滚动条预留空间，避免内容过高出现滚动条时覆盖右上角“启动/停止”按钮。

## 最新变更（第二十轮：全页面滚动条避让、数据库监听 0.0.0.0 与配置项置顶）
- **全页面纵向滚动条避让**：给所有可能被纵向滚动条覆盖的内容容器增加右侧留白：
  - 主页面右侧详情区（Java / MySQL / PostgreSQL / Redis / FTP / WebDAV）右 margin 16；左侧版本列表内容右 margin 12；
  - Java / MySQL / PostgreSQL / Redis 安装弹窗版本列表右 margin 12；
  - MySQL / PostgreSQL / Redis / FTP / WebDAV 常用配置表单右 margin 12；
  - 文件服务器用户管理等列表内容右 margin 12；MySQL / PostgreSQL 数据库、用户管理列表内容右 margin 12。
  - 目的：滚动条出现时落在预留空隙，不遮挡右上角启动/停止按钮、安装按钮、下载按钮和输入框右边缘。
- **数据库绑定 0.0.0.0**：`BindAddressHelper.GetOptions` 新增 `0.0.0.0` 选项（语言键 `Bind.Option.All`），MySQL / PostgreSQL / Redis 三个常用配置窗口的监听地址下拉均支持所有网卡；勾选“同时支持 IPv6”时仍按既有规则组合（如 `0.0.0.0,::` / `0.0.0.0 ::`，MySQL 5.7 回退 `::`）。
- **监听地址置顶**：MySQL、PostgreSQL 常用配置窗口把监听地址 + IPv6 控件从表单底部移到最上方（Redis 原本就在最上方）。
- Debug 构建 0 警告 0 错误。


## 最新变更（第二十一轮：Web 服务器分类、Nginx 与建站模块）
- **侧边栏与图标**：一级分类“Nginx”改名“Web 服务器”（`Menu.WebServer`，英文 Web Server），图标换为新素材 `ic_webserver.png`；下挂两个二级项：`Nginx`（`ic_nginx_sub.png`，已同步为素材中的新版图标）与 `建站`（`ic_site.png`，来自 `素材/侧边栏/二级分类/建站_64.png`）。`MainWindow` 接入 `nginx` / `site` 两个页面及语言刷新、激活刷新。
- **web.json 目录**：新增 `Models/NginxModels.cs`、`Services/WebCatalogService.cs`（`remote/web.json` 拉取、代理/加速、按 `data/cache/web.json` 缓存）。
- **Nginx 服务** `Services/NginxService.cs` + `Services/NginxConfigBuilder.cs`：
  - 安装：解压 zip 到 `<安装根目录>\<版本>`，备份原 `conf/nginx.conf` 为 `nginx.conf.daenenv.bak`，写入托管主配置（`error_log logs/error.log info;`、`include daen-env/sites.inc;`），初始化 `conf/daen-env/sites.json`、`sites/`、`sites.inc`、`html/`；已有安装若缺少 include 会自动在 http 块末尾注入一次并备份。
  - 启动/停止：`nginx.exe -p <安装路径>/ -c conf/nginx.conf`，启动前自动 `nginx -t`；停止优先 `-s quit` → `-s stop` → 结束进程；**单实例约束**：启动某版本前自动停止其他已安装且正在运行的 Nginx 实例（`StopOtherInstancesCoreAsync`）。`ExitApplication` 在 `KeepServicesRunningOnExit=false` 时同步停止 Nginx。
  - 主配置编辑：`SaveMainConfigTextAsync` 写盘 → `nginx -t` → 运行中 `-s reload`，失败回滚。
  - 日志读取复用 `FileServerLog.ReadTail`；卸载前自动停止并清理该实例的 hosts 同步项。
  - 依赖设置新增 `AppSettings.NginxInstallDir`（默认 `Extensions\Nginx`），设置-数据页新增 Nginx 安装目录卡片。
  - 提权重启恢复新增 `install-nginx` 待办；启动时后台加载 web.json。
- **建站（站点）服务**：站点数据完全按 Nginx 安装实例隔离，存放在 `<安装路径>\conf\daen-env\sites.json`，每个站点一个独立 `<id>.conf`；`sites.inc` 只 include 启用中的站点。所有变更（增/改/删/启停/复制/Location 保存/主配置保存）都要求对应 Nginx 已启动（服务层抛 `Nginx.NotRunning`，UI 弹窗可直接启动 Nginx）；写入后统一 `nginx -t` + `-s reload`，失败自动回滚全部托管文件（含 `nginx.conf`、`sites.json`、`sites/*.conf`、`sites.inc`）与 hosts。
  - 模型 `NginxSite` / `NginxLocation`：支持入口 IP/域名（多域名）、同步 hosts、IPv6、端口、匹配/监听路径、转发地址、HTTP/WebSocket、超时、根目录/首页、状态、备注；类目 `NginxSiteKind`、`NginxProxyType`、`NginxLocationType`、`NginxRootMode` 等全部枚举/常量集中管理。
  - 反向代理自动生成 `proxy_http_version 1.1`、`proxy_set_header Host $http_host;`、`proxy_redirect off;`、`X-Real-IP`、`REMOTE-HOST`、`X-Forwarded-For`、`X-Forwarded-Proto`、`Connection ""`；WebSocket 额外生成 `Upgrade $http_upgrade` 与 `Connection "upgrade"`，并生成 connect/send/read 超时。
  - 静态网站 server 级 `root` + `index`；监听路径非 `/` 时生成 `alias` location；子 Location 支持静态文件（无/root/alias + try_files）、反向代理、重定向（301/302）、自定义完整 location 原文；JSON 中保存结构化字段，渲染时写入站点独立 conf。
  - hosts 同步：扫描所有已安装 Nginx 实例中“启用 + 域名模式 + 勾选同步 HOST”的站点，写入带 `# DaenEnv-Nginx:<安装路径>|<站点ID>` 标记的行；删除/停用/取消同步自动清理；无权限写入时返回提示但不影响配置保存。
- **界面**：
  - `Views/NginxPage.cs`：已安装列表（含站点数徽章、安装按钮）、版本详情（状态/站点数/端口/配置/日志/站点目录/来源）、启动/停止、卸载（运行中禁用）、编辑主配置、查看日志、重载配置、前往建站、打开目录。
  - `Views/NginxInstallDialog.cs`：下载/已下载/安装/重新下载 + 自动安装与提权安装。
  - `Views/NginxToolWindows.cs`：主配置编辑窗口、日志窗口；`Views/NginxUiHelpers.cs`：错误映射、IP 下拉（127.0.0.1 / 局域网 IP / 0.0.0.0，可编辑手输）、通用配置查看窗口。
  - `Views/SitePage.cs`：顶部 Nginx 实例选择（按实例隔离站点数据）、未安装/未运行提示与一键启动、横向 Tab（反向代理/静态网站）、站点列表、右键菜单（编辑、Location 管理、查看配置文件、启停、复制站点、复制访问地址、复制转发地址/根目录、打开配置目录、重载 Nginx、删除）。
  - `Views/SiteEditDialog.cs`：域名/IP 切换（IP 默认，下拉 127/LAN/0.0.0.0；域名多行输入 + 同步 HOST 复选框）、IPv6、端口、匹配/监听路径、转发地址/类型/超时或根目录/首页/超时、状态、备注；保存调用服务校验/重载，错误显示在弹窗内。
  - `Views/SiteLocationWindow.cs` + `Views/LocationEditDialog.cs`：Location 列表子窗口（添加/编辑/复制/上移/下移/删除/查看站点配置）；添加弹窗右上角“自定义 location”切换完整配置输入；顶部预设“SPA 前端路由”（`/` + 静态文件 + 无 + `$uri $uri/ /index.html`）与“代理后端”（`/prod-api/` + `http://127.0.0.1:8080/`）；表单按类型动态显示目录指向/目录/try_files/转发地址/重定向地址与状态码。
- **实测**：
  - 服务层控制台 harness 实测通过：安装 1.31.11、扫描、启动、安装第二实例启动时自动停止第一实例、反向代理/WebSocket/静态站点+多 Location、自定义 location、非法配置校验失败回滚（元数据/conf 均恢复且 Nginx 继续运行）、启停 include 更新、复制、删除、主配置校验、停止卸载。
  - 用真实 Nginx 1.31.11 运行生成的配置，验证静态首页/SPA 回退、alias、301 重定向、自定义 location、反向代理及请求头（Host/X-Real-IP/REMOTE-HOST/X-Forwarded-For/X-Forwarded-Proto）均正确。
  - 双语文案 932 个键两边完全一致，无缺失 `Tr` 键；Debug 构建 0 警告 0 错误；Release 单文件发布成功并截图确认 Web 服务器分类/图标/Nginx 页面/建站页面渲染正常。

## 踩过的坑（第二十一轮补充）
- **可编辑 ComboBox 的 Text**：`IsEditable=true` 时选中后 `Text` 取的是选中项 `Content`，如果 Content 带说明文字（如“127.0.0.1（仅本机）”）会把整段当 IP 提交；下拉项显示纯 IP，`GetComboValue` 优先校验 `IPAddress.TryParse(Text)` 再回退 `Tag`。
- **旧安装注入 include**：手动装好的 Nginx 默认 `conf/nginx.conf` 末尾是 http 块的 `}`，用 `LastIndexOf('}')` 前插入 `include daen-env/sites.inc;` 并备份原文件；新安装直接写托管基础配置，避免默认 80 server 与站点冲突。
- **Nginx include 相对路径**：include 路径相对 `conf/` 目录解析，因此使用 `include daen-env/sites.inc;`（文件在 `conf/daen-env/sites.inc`），并且 `sites.inc` 内继续写 `include daen-env/sites/<id>.conf;`。
- **静态站点基础 location 冲突**：原先为根路径额外生成 `location / { try_files ...; }`，添加 SPA 预设（同样 `/`）会产生重复 location；改为 root/index 放在 server 级，仅在监听路径非 `/` 时生成 alias location。
- **Nginx 启动方式**：Windows 下直接启动 nginx.exe 不会像 Linux 那样自动后台化，C# 中 `Process.Start` 后不要等待退出，也不要对其 stdout/stderr 管道 `ReadToEnd`；验证/信号（`-t`/`-s`）命令短生命周期可捕获输出。停止用 `-s quit`，失败回退 `-s stop`/结束进程。
- **hosts 换行比较**：比较是否变化前先把原 hosts 统一成 CRLF 再比较，避免每次保存都触发无意义的 hosts 写盘（无管理员权限时会误报同步失败）。
- **旧构建锁文件**：若旧版 `build\DaenEnv.exe` 正在运行，`build.bat` 复制产物会因文件占用失败；需要先退出旧实例再运行构建脚本。


## 修复（Nginx 下载完成后自动安装不生效）
- **原因**：Nginx 安装弹窗原来的自动安装依赖弹窗内的 `_autoInstallPending` 集合 + `DispatcherQueueTimer` 刷新触发；当下载在弹窗关闭后完成（或界面刷新定时器未触发）时，待安装状态随弹窗丢失，导致只下载不安装。其他模块同样是弹窗内状态，若关闭弹窗也会如此。
- **修复**：`NginxInstallDialog` 改为在 `DownloadService.Enqueue(..., onCompleted)` 中注册下载完成回调 `AutoInstallFromDownloadAsync`；自动安装逻辑独立于弹窗生命周期与界面定时器，弹窗关闭后仍会继续安装，成功刷新 Nginx 页面并发送托盘通知；需要管理员权限时切回 UI 线程弹提权提示，失败时弹错误框。手动安装前增加 `_installingStatus` 防重复触发；移除旧的 `_autoInstallPending` / `TryAutoInstall` 逻辑。
- **文案**：设置-自动安装说明改为“适用于 Java / MySQL / PostgreSQL / Redis / Nginx”。
- **实测**：复现验证（新版 `build\DaenEnv.exe`）：在安装弹窗点击下载 Nginx 1.28.3 后立即关闭弹窗，下载完成后自动解压并安装到 `D:\Program Files\Nginx\1.28.3`；弹窗保持打开时自动安装同样正常。测试后已清理 1.28.3/1.30.9 测试安装与临时文件。


## 最新变更（第二十二轮：常用功能全部模块 + 页面内右侧纵向二级菜单）
- **导航结构重构**：侧边栏只保留一级分类（Java / 数据库 / 文件服务器 / Web 服务器 / 常用功能），点击一级分类直接进入该分类页面（记住上次访问的二级页，默认第一个）；所有二级菜单改为页面内右侧纵向菜单（`Views/CategoryShell.cs`，左侧内容 + 右侧 152px 卡片菜单，选中项强调色高亮，支持图标与语言切换刷新）。`MainWindow` 改为按分类缓存 `CategoryShell`，`CurrentPageTag` 仍保留原叶子标识以兼容提权恢复。
- **HOST**：`Services/HostsService.cs` + `Views/HostsPage.cs`。展示系统 hosts 路径/内容（只读等宽文本框）、打开目录/复制路径；备份目录为 `data/hosts`，备份文件名 `hosts_备份名字`（名字必填、校验非法字符/长度/重名）；支持新建备份、列表、查看内容、复制路径、删除、恢复；恢复时若当前进程不可写 hosts 会自动走提权重启恢复（`restore-hosts` pending action，`App.RestoreFromElevationAsync` 执行并刷新页面）。
- **Git 身份**：菜单文案改名“Git身份”（`Page.GitIdentity`），`Services/GitIdentityService.cs` + `Views/GitIdentityPage.cs`：
  - 身份档案保存于 `data/config/git-identities.json`，支持添加/编辑/删除/复制姓名邮箱；切换全局身份使用 `git config --global user.name/user.email`。
  - SSH 密钥管理：扫描 `~/.ssh` 下 `.pub` 对应密钥对，调用 `ssh-keygen` 生成 ed25519/rsa(4096) 密钥（名称/类型/注释/可选密码短语/可选 Host 映射），支持复制公钥、查看公钥、复制私钥路径、配置 Host（写入/更新 `~/.ssh/config` 中带 `# >>> DaenEnv SSH key: <name> >>>` 标记的托管块，删除密钥时清理）、删除密钥。
  - 项目身份：拖入项目文件夹或选择文件夹，通过 `git -C folder rev-parse` 识别仓库，读取 `--local user.name/email` 与全局配置，显示“全局身份/私有身份”及生效值；下拉可切换为全局（清除本地 user.name/email）或任一身份档案（写入本地配置），未匹配本地配置时提供“保持当前本地配置”。
- **代理（本地 HTTP/Socks5 代理）**：`Services/LocalProxyService.cs` + `Views/LocalProxyPage.cs`。横向 Tab HTTP/Socks5，多配置持久化到 `data/config/localproxy.json`，每条可独立启停/重启/编辑/复制/删除；支持监听地址（127/局域网/0.0.0.0）、客户端认证（HTTP Basic 407 / SOCKS5 RFC1929）、上级代理（HTTP CONNECT 或 SOCKS5，含上级认证）；HTTP 代理支持普通请求与 CONNECT 隧道，SOCKS5 支持 CONNECT；右键菜单含启停/重启/编辑/复制配置/复制连接地址/带凭据地址/监听地址/用户名/密码/删除。
- **端口转发**：`Services/PortForwardService.cs` + `Views/PortForwardPage.cs`。支持 TCP/UDP 规则（监听地址、监听端口、协议、转发地址、转发端口、备注、显示日志），规则持久化到 `data/config/portforward.json`；TCP 双向转发、UDP 会话映射与 2 分钟空闲清理；勾选“显示日志”的规则在内存中保留最近 400 行（不持久化，退出清空），页面底部日志卡片实时刷新并可清空；右键菜单含启停/重启/编辑/复制/复制监听地址/复制目标/清空日志/删除。
- **端口扫描**：`PortToolsService.ScanAsync` + `Views/PortScanPage.cs`。支持 IP 或域名（DNS 解析，优先 IPv4）、端口范围、单端口超时，256 并发 worker 扫描，进度条/已扫描数，可停止；结果展示开放端口与常见服务名，右键复制端口/主机:端口。
- **端口检测**：`PortToolsService.GetPortUsage`（P/Invoke `GetExtendedTcpTable`/`GetExtendedUdpTable`，解析 IPv4/IPv6 TCP/UDP 表）+ `Views/PortCheckPage.cs`。检测端口占用，展示协议/本地地址/状态/PID/进程名/进程路径/启动时间/内存，支持结束进程（含子进程树）并自动复检；右键复制 PID/路径/地址；进程路径无权限时显示权限不足。
- **node_modules 删除**：`Services/NodeModulesService.cs` + `Views/NodeModulesPage.cs`。支持拖入 node_modules 或包含它的项目文件夹；不依赖 npm/rimraf，内置 .NET 递归删除：`\?\` 扩展路径支持超长路径、清除只读属性、重命名/联接点仅删链接不递归目标、失败重试并明确报告错误项，进度显示当前路径；页面含方案说明、确认弹窗、取消删除。
- **其他**：`DataPathService` 新增 `HostsDir`；`App.ExitApplication` 退出时停止本地代理与端口转发；`NginxUiHelpers.DescribeError` 扩展为通用服务层语言键映射（支持所有 `Xxx.*` 键）；双语文案新增约 300 个键，当前中英各 1233 个键完全一致。
- **实测**：服务层 harness 全通过——NodeModules 长路径/只读/嵌套删除；Hosts 备份命名/列表/删除/重名校验；端口检测 P/Invoke（PID/地址/端口字节序/LISTEN 状态）、端口扫描 IP/域名；Git 身份档案 CRUD、临时仓库本地身份切换与回退、ssh-keygen 创建密钥+Host 配置+删除（并恢复原 `~/.ssh/config`）；端口转发 TCP/UDP 回显与内存日志；本地代理 HTTP 直连/CONNECT/认证 407/上级 HTTP 链/上级 SOCKS5 链/SOCKS5 直连与 RFC1929 认证全部通过。Debug 构建 0 警告 0 错误；Release 单文件发布并截图确认右侧纵向菜单、HOST/Git身份/代理/端口转发/端口扫描/端口检测/node_modules 页面及代理添加弹窗正常渲染。

## 踩过的坑（第二十二轮补充）
- **右侧菜单按钮可访问性**：`Button.Content` 为 `StackPanel` 时自动化树拿不到名称，需设置 `AutomationProperties.SetName(button, text)` 并在语言切换时更新；选中态显式给内部 `TextBlock` 设置白色前景，避免 `AccentButtonStyle` 下文字颜色不跟随。
- **可编辑 ComboBox / 错误映射**：`NginxUiHelpers.DescribeMessage` 改为通用键检测（`Xxx.Yyy` 形式且不含空格/路径分隔符才尝试翻译），新增模块的错误键无需重复写映射。
- **NodeModules 根目录删除**：递归函数只删子项，需在递归后额外 `Directory.Delete(rootExt, false)` 并验证 `Directory.Exists(rootExt)` 才能判定成功；否则会误报 `DeleteIncomplete`。
- **端口检测字节序**：`MIB_TCPROW_OWNER_PID` 的 `dwLocalPort` 为网络字节序低 16 位，需交换字节；本地地址用 `BitConverter.GetBytes(rawAddr)` 还原；已实测 127.0.0.1:18300 匹配自身 PID。
- **SSH 测试隔离**：测试生成密钥/写入 `~/.ssh/config` 前先备份原配置字节，删除测试密钥后恢复原配置，避免污染用户环境。


## 修复（侧边栏范围纠正）
- 只有“常用功能”使用页面内右侧纵向二级菜单，侧边栏中的“常用功能”为单个可点击一级项；
- 恢复 Java / 数据库 / 文件服务器 / Web 服务器的侧边栏可展开二级菜单（OpenJDK/Oracle/Azul、MySQL/PostgreSQL/Redis、FTP/WebDAV、Nginx/建站），内容区直接显示对应页面，不再显示右侧纵向菜单。
- 修复右侧菜单选中项文字不可见：不使用 `AccentButtonStyle`（其背景会被本地 transparent 覆盖），改为直接设置选中背景 `AccentFillColorDefaultBrush` 与白色前景。

- 常用功能右侧二级菜单改为复用设置窗口的 NavigationView 风格（字体图标 + 左侧选中指示条 + 原生悬停/选中背景），位置仍在页面右侧，宽度 168。


## 修复与体验优化（常用功能细节）
- **列表行样式**：`NginxUiHelpers.StyleListRow` 统一给常用功能页列表行增加浅色背景、边框与悬停高亮（HOST 备份、Git 身份/SSH 密钥、网络代理、端口转发、端口扫描结果、端口检测结果）。
- **HOST 可编辑**：hosts 文本框改为可编辑并新增“保存”按钮；`HostsService.WriteHostsText` 统一 CRLF 保存，无写入权限时通过 `save-hosts` pending action 提权重启后保存；支持直接编辑/刷新/备份/恢复。
- **Git 身份合并密钥创建**：添加身份弹窗默认勾选“自动创建并关联 SSH 密钥”，填写姓名/邮箱及密钥参数后保存时自动调用 ssh-keygen 生成并关联密钥（密钥名可留空自动根据邮箱生成）；编辑身份可关联已有密钥或勾选创建新密钥替换；SSH 卡片移除独立创建按钮，仅保留密钥管理。
- **代理改名“网络代理”+日志窗口**：`Page.Proxy` 中文改为“网络代理”；`LocalProxyService` 新增内存日志（仅日志窗口打开期间记录：请求、认证、直连/上级代理、CONNECT 结果），右键菜单“查看日志”打开 `LocalProxyLogWindow`，关闭窗口调用 `DisableLogging` 停止输出并清空内存日志。
- **端口转发日志改为右键“查看日志”**：移除模型 `ShowLog` 与添加/编辑弹窗中的日志控件、移除页面底部日志卡片；`PortForwardService` 仅在 `PortForwardLogWindow` 打开期间记录内存日志，关闭窗口停止输出并清空；右键菜单新增“查看日志”。
- **端口检测**：进程路径移到所有字段最下方，使用两列 Grid + `TextWrapping.Wrap` 保证长路径自动换行不撑破布局。
- **node_modules删除** 菜单改名“node包删除”（en: Delete node packages）。
- 实测：日志服务 harness 验证代理/转发日志开启、输出、关闭后停止输出并清空内存日志均通过；Debug 构建 0 警告 0 错误；中英 1252 键一致；Release 单文件已更新 `build\DaenEnv.exe`。


## 最新变更（Git 身份按文件模型重构）
- **数据来源**：新增 `Services/GitConfigFile.cs`（直接读写 `.gitconfig` / `.git\config` 的 section，保留其他 section/注释/顺序）与 `Services/SshConfigFile.cs`（解析/增删改 `~/.ssh/config` Host 块，保留原有注释与额外指令）。
- **Git 身份列表**：`GitIdentityService` 重写。读取 `~/.gitconfig` `[user]` 的 name/email/HostName；解析 `~/.ssh/config` 每个 Host 块的 `Host`/`HostName`/`User`/`IdentityFile`，并读取 `IdentityFile + .pub` 末尾注释中的邮箱作为身份邮箱；列表展示 用户名、邮箱、HostName/Host、密钥文件与默认标识。默认判断：优先匹配 `[user]` 的 HostName；旧配置没有 HostName 时在相同 name+email 的身份中任选第一个展示为默认（不自动改写配置）。
- **设为默认**：写入 `~/.gitconfig` 的 `name`、`email` 并额外写入 `HostName = <HostName>`（Git 忽略该键，仅用于区分同用户名/邮箱的不同平台身份）。
- **新增身份**：新增弹窗可选择“创建新的 SSH 公私钥”（可自定义密钥文件名，或留空按邮箱生成，邮箱写入公钥注释）或“关联已有 SSH 公私钥”；保存时写入 `~/.ssh/config` Host 块（Host/HostName/User/IdentityFile/PreferredAuthentications）。
- **修改 / 删除身份**：修改用户名/邮箱/Host 别名/HostName/关联密钥；改邮箱会同步更新公钥文件末尾注释；若修改的是当前默认身份会同步更新 `~/.gitconfig`；删除身份只移除对应 ssh config 块，不删除密钥文件。
- **SSH 公私钥**：恢复独立列表与“创建密钥”按钮（自定义文件名、类型、注释、密码短语）；删除密钥同时移除引用它的 ssh config 块。
- **项目身份**：直接读取项目 `.git\config`（支持 `.git` 为 gitdir 文件）；`[user]` 为空/缺失显示全局身份，否则显示私有身份与本地/全局值；下拉选择 `使用全局身份` 或任一 Git 身份后点击“保存”：私有身份写入 `[user] name/email` 并在缺失时补充 `signingkey =`，全局身份清除本地 name/email，保留其他 section。
- **验证**：使用真实用户 `.gitconfig`/`.ssh/config` 只读验证解析出 3 个身份（gitee/github/gitlab）、默认 gitee、2 把密钥及测试项目 `D:\code\fnnas\fn-daen-edgeone-dnspod - 副本` 的私有身份 JeWang/sdjewang@chinaums.com 并匹配 172.16.111.14；临时 profile 全流程验证创建自定义文件名密钥、创建/关联密钥新增身份、写入 HostName 默认身份并保留其他 gitconfig section、修改身份同步公钥注释、项目私有/全局切换（保留 remote/core 等 section 与 signingkey）、删除身份保留密钥、删除密钥清理引用块，全部通过。Debug 构建 0 警告 0 错误；中英 1288 键一致；Release 已更新 `build\DaenEnv.exe` 并截图确认页面展示真实 3 个身份/默认标识。

- Git 优化：SSH 创建密钥时邮箱（公钥注释）改为必填并校验邮箱格式（服务层强制）；添加 Git 身份弹窗默认选择“关联已有 SSH 公私钥”（已有密钥带邮箱时自动填充并锁定邮箱输入）。

- Git 页面精简：移除 Git 身份实现说明提示词与仓库配置文件路径展示；项目身份提示改为面向用户的描述；拖入项目文件夹额外支持拖入 .git 文件夹（自动定位到所在项目根目录）。

## 最新变更（第二十三轮：总览页面）
- 新增侧边栏最上方“总览”一级菜单（`MenuGroup.IsSinglePage`，图标资源 `Assets/icons/ic_overview.png` 不存在时回退 Home 字体图标），启动默认页面改为 `overview`。
- 新增 `Views/OverviewPage.cs`：
  - 顶部汇总卡片：运行中服务类别数 / 其他运行项数量 / 已安装实例数量（按用户要求不显示总览插画，已移除插图占位及相关资源加载）。
  - 侧边栏“总览”直接使用 Home 字体图标（`\uE80F`），不加载图片资源。
  - 开发环境：显示当前默认 Java（读取系统 `JAVA_HOME`，经厂商扫描匹配 + `JavaService.ReadReleaseInfo` 解析 release 文件，未设置/无效路径提示）。
  - 服务运行状态：MySQL / PostgreSQL / Redis / FTP / WebDAV / Nginx 六张卡片（2 列布局）；标题后带“一键停止”按钮（停止该分组全部运行项，无运行项时禁用）；显示运行中实例版本/端口或 URL，每个运行中实例带“停止”按钮；未运行/未安装状态徽章与说明。
  - 其他运行情况：网络代理、端口转发两张卡片，标题后同样带“一键停止”；列出运行中的配置/规则并提供“停止”按钮，空时显示未运行提示。
  - 卡片不提供“管理”跳转按钮（用户要求移除）。
  - 3 秒轮询 + 服务事件刷新，签名未变化不重建界面；停止操作有 busy 状态并禁用按钮，失败使用可复制日志弹窗；订阅 FTP/WebDAV/LocalProxy/PortForward/DbCatalog/Nginx/Java 事件。
- 中英语言包新增 `Menu.Overview`、`Page.Overview`、`Common.Manage` 及 `Overview.*` 文案；Debug 构建 0 警告 0 错误。

## 最新变更（README 文档）
- 编写根目录 `README.md`：按“总览 → Java → 数据库 → 文件服务器 → Web 服务器与建站 → 常用功能 → 设置 → 深色主题与下载管理器 → 技术栈 → 下载运行 → 源码构建 → 数据目录 → 网络与版本目录 → License”的顺序介绍项目。
- 使用 `预览/1.png` ~ `预览/30.png` 共 30 张截图，按内容重新编排（与文件名数字顺序无关），已校验 30 张全部被引用且文件存在；`预览/` 目录目前尚未加入 git 跟踪。
- 新增英文版 `README_EN.md`（与中文版结构一致，同样引用全部 30 张截图）；两份 README 顶部互相添加语言切换链接。
- 新增博客园推广文章 `blog-cnblogs.md`，按功能介绍顺序使用 30 张博客园在线图片直链（与 `预览/1.png`~`30.png` 一一对应）。
- 中英文 README 补充“绿色便携 / Portable & Green”说明：所有配置与数据默认位于软件目录 `data`，无需安装、不创建启动项/计划任务/系统服务，仅在主动执行设默认 Java/hosts 等系统级操作时才修改对应系统设置。

## 最新变更（管理员模式拖放/文件夹选择修复、下载管理器网络信息）
- **管理员模式文件夹选择修复**：新增 `Services/FolderPickerService.cs`，使用 Win32 `IFileOpenDialog`（`FOS_PICKFOLDERS`）替代 WinRT `FolderPicker`；`UiHelpers.PickFolderAsync` 改为调用该服务，解决管理员身份运行时点击“选择文件夹”无反应的问题（设置/数据/Java/数据库/FTP/WebDAV/建站/node包删除/Git身份等所有调用处一并生效）。
- **管理员模式拖放修复**：新增 `Services/WindowDropHelper.cs`（`DragAcceptFiles` + `ChangeWindowMessageFilterEx` 放行 `WM_DROPFILES`/`WM_COPYDATA`/`WM_COPYGLOBALDATA` + `SetWindowSubclass` 解析拖入路径）；`MainWindow` 按当前页面（`nodemodules` / `gitidentity`）且仅管理员模式启用；管理员模式下 NodeModulesPage 与 GitIdentityPage 不再注册 XAML `AllowDrop`（普通权限仍沿用原 XAML 拖放），分别通过 `HandleDroppedPaths` 接收路径。
- **下载管理器显示下载地址与网络方式**：`DownloadTask` 新增持久化字段 `ResolvedUrl`、`DownloadProxyMode`、`DownloadProxyHost`、`DownloadProxyPort`、`DownloadUsedGitHubAccelerator`；`DownloadService.DownloadLoopAsync` 开始时记录实际请求地址（含 GitHub 加速前缀）与代理快照；`DownloadWindow` 每个任务新增两行显示“下载地址”与“网络”（GitHub 加速 / HTTP 或 SOCKS5 代理 / 系统代理 / 直连），中英文语言包新增 `Download.Field.*` 与 `Download.Network.*`。

## 最新变更（版本 1.0.1）
- 版本号更新：`DaenEnv/DaenEnv.csproj`（`Version` 1.0.1 / `ApplicationVersion` 1.0.1.0）、`Services/ThemeService.cs` `AppInfoService.Version = "1.0.1"`、`app.manifest` 1.0.1.0。
- 新增更新日志：`updateLog/1.0.1_zh_cn.md`、`updateLog/1.0.1_en_us.md`，汇总 1.0.0 之后的新增模块（总览/数据库/文件服务器/Web 服务器与建站/常用功能/界面体验）与修复优化（管理员模式文件夹选择与拖放、下载管理器网络信息、Redis 换行、路径 `#` 等）。
- Debug 构建 0 警告 0 错误。

## 修复（通知仍显示旧 Logo）
- **现象**：更新完成等托盘通知左上角仍显示旧版 Logo。
- **排查**：应用内 `Assets/logo/logo.ico`、`logo_64.png`、exe 图标、窗口任务栏图标、托盘图标均已为新 Logo；根因是 Windows 为 `Shell_NotifyIcon` 气泡通知自动生成的 AUMID 图标缓存：`HKCU\Software\Classes\AppUserModelId\NotifyIconGeneratedAumid_14960637008271387875`（`DisplayName=DaenEnv`，`IconUri=%TEMP%\NotifyIconGeneratedAumid_14960637008271387875.png`）是首次（旧 Logo 版本）通知时生成的，升级替换 exe 后不会自动刷新。
- **修复**：`IconHelper.RefreshNotificationIconCache()` 枚举 `HKCU\Software\Classes\AppUserModelId\NotifyIconGeneratedAumid_*` 中 `DisplayName` 等于本应用名的项，按现有缓存尺寸把 `logo_64.png` 渲染为 PNG 覆写 `IconUri` 指向的缓存文件；`TrayService.Initialize()` 启动时调用。已实测用旧缓存文件覆盖后启动程序，缓存被替换为新 Logo 渲染图，Debug 构建 0 警告 0 错误。

## 最新变更（第二十四轮：文件服务器新增 MinIO 模块）
- **菜单与总览**：文件服务器新增二级项 MinIO（`Page.MinIO`），图标 `Assets/icons/ic_minio.png`（红底白色 MinIO logo）；`MainWindow` 接入 `minio` 页面、激活刷新、语言刷新；`OverviewPage` 服务卡片新增 MinIO（运行中显示绑定地址+API/控制台地址并支持一键停止，已安装计数 +1）。
- **固定版本**：`MinioDefaults.Version = RELEASE.2025-04-22T22-12-26Z`（阉割版之前保留完整旧版控制台的最后版本）；下载地址 `https://github.com/minio/minio/releases/download/RELEASE.2025-04-22T22-12-26Z/minio.windows-amd64.RELEASE.2025-04-22T22-12-26Z.exe`；不提供版本列表/升级。
- **服务层** `Services/MinioService.cs` + 模型 `Models/MinioModels.cs`：
  - 安装到 `<MinioInstallDir 或 exe同级\Extensions\MinIO>\<版本>\minio.exe`；配置 `data/config/minio.json`（BindAddress、ApiPort=9000、ConsolePort=9001、DataDirectory、AccessKey/SecretKey=minioadmin）；默认数据目录 `data/minio/data`；日志 `data/logs/minio.log`；
  - 启动 `minio.exe server <dataDir> --address <bind:apiPort> --console-address <bind:consolePort>`，凭据通过 `MINIO_ROOT_USER`/`MINIO_ROOT_PASSWORD` 环境变量，`MINIO_UPDATE=off`；启动前检查 API/控制台端口占用并等待两个端口就绪；停止使用进程树 Kill；状态通过进程路径探测；
  - 配置校验：端口 1-65535 且 API 与控制台端口不同、监听地址有效、账号 ≥3 字符、密钥 ≥8 字符、数据目录为绝对路径；原始 JSON 保存严格校验；常用配置/原始配置保存时如运行中自动停止→保存→重启；
  - 支持常用配置（监听地址/API端口/控制台端口/数据目录/访问账号/密钥）、原始 JSON 配置、日志读取/清空、卸载（保留数据目录与配置）。
- **设置**：`AppSettings.MinioInstallDir`；设置-数据新增“MinIO 安装目录”卡片（复用 `AddDbInstallDirCard`，默认 exe 同级 `Extensions\MinIO`）。
- **界面**：`Views/MinioPage.cs` 未安装时显示固定版本安装卡片（下载/下载中/已下载/安装/安装中流程，复用 MySql 状态与按钮文案，显示进度与错误，安装目录无效时提示并可“去设置”）；已安装后显示状态徽章/API 地址、启动停止、卸载（运行中禁用）、详情（版本/API/控制台地址/端口/监听地址/安装时间/账号密钥/数据目录/配置/日志/安装目录）与管理操作（常用配置、修改配置文件、查看日志、复制连接信息、打开安装目录、打开数据目录）；`Views/MinioToolWindows.cs` 实现三个子窗口；下载完成后自动安装受 `AutoInstallAfterDownload` 控制且回调独立于页面生命周期，无写权限时走 `install-minio` 提权重启恢复，安装成功发送托盘通知。
- **退出行为**：`KeepServicesRunningOnExit=false` 时同步停止 MinIO。
- 语言包中英同步新增 57 键，共 1385 键完全一致。
- **实测**：真实版本（121,008,640 字节）下载并安装到自定义目录、启动后 API 9000/控制台 9001 健康检查 200；常用配置修改账号/密钥后重启（日志无默认凭据警告）、运行中改端口 19000/19001 自动停止重启成功、停止后卸载删除安装目录并回到安装视图；设置-数据 MinIO 安装目录卡片显示与保存正常；Debug 构建 0 警告 0 错误。

## 踩过的坑（第二十四轮补充）
- **stderr 日志级别**：MinIO 的普通启动信息也输出到 stderr，`ErrorDataReceived` 不能全部记为 ERROR；仅包含 ERROR/FATAL 的行记 Error，其余记 Info。
- **端口就绪探测**：绑定 `localhost` 时可能解析为 IPv4/IPv6，探测保留主机名交给 `TcpClient` 依次尝试；`0.0.0.0` 用 `127.0.0.1` 探测，局域网 IP 直接探测该 IP。
- **版本固定原因**：20250524 之后新版 Console 被精简（基本只剩 Bucket 管理），因此固定使用阉割之前的最后一个版本 `RELEASE.2025-04-22T22-12-26Z`，避免升级后控制台功能缺失。
- **凭据限制**：MinIO 要求 Root User 至少 3 个字符、Root Password 至少 8 个字符，配置层提前校验避免启动后才报错。
- **路径参数传递**：启动参数使用 `ProcessStartInfo.ArgumentList` 传递，数据目录包含 `#`、空格等字符也不需要 shell 转义；安装根目录沿用 `InstallPathValidator` 与现有模块保持一致。

## 调整（MinIO 存储路径与打开控制台）
- MinIO 的数据目录、配置文件、日志文件默认改为存放在设置中配置的 MinIO 安装目录下：`<安装目录>\data`、`<安装目录>\config\minio.json`、`<安装目录>\logs\minio.log`；安装目录无效时回退默认 `Extensions\MinIO`；卸载仍只删除版本安装子目录，保留这些数据/配置/日志。
- MinIO 已安装页面在“卸载”按钮左侧新增“打开控制台”按钮（服务运行中可用，点击用默认浏览器打开 `http://<主机>:<控制台端口>`）。
- 语言包同步新增/更新对应中英文文案。

## 界面调整（总览汇总卡片）
- 总览顶部“环境总览”汇总卡片中，运行中服务 / 其他运行项 / 已安装实例三项统计从标题下方移到卡片右侧横排显示。

## 最新变更（版本 1.0.2）
- `README.md` / `README_EN.md` 同步补充 MinIO 模块说明（固定版本、安装/启停/配置/日志/打开控制台、默认存储路径）以及设置-数据安装目录与目录说明更新。
- 版本号更新为 1.0.2：`DaenEnv/DaenEnv.csproj`（Version 1.0.2 / ApplicationVersion 1.0.2.0）、`Services/ThemeService.cs` `AppInfoService.Version = "1.0.2"`、`app.manifest` 1.0.2.0。
- 新增更新日志：`updateLog/1.0.2_zh_cn.md`、`updateLog/1.0.2_en_us.md`（MinIO 模块、总览统计布局与文档版本更新）。

## 最新变更（第二十五轮：修复自动安装丢失、常用功能新增 URL Protocol）

### 修复：关闭安装版本列表弹窗后下载完成不自动安装
- **根因**：Java / MySQL / PostgreSQL / Redis 安装弹窗仍使用弹窗内 `_autoInstallPending` + 刷新定时器 `TryAutoInstall`，弹窗关闭后 `_closed=true`，待安装集合随弹窗丢失且定时器停止，下载完成后只落盘不自动安装。
- **修复**：四个安装弹窗的 `StartDownload` 改为与 Nginx 一致的 `DownloadService.Enqueue(..., onCompleted)` 回调方式，新增 `AutoInstallFromDownloadAsync`；自动安装独立于弹窗生命周期与刷新定时器，弹窗关闭后仍继续安装并刷新页面、发送托盘通知。
- 需要管理员权限时通过 UI 线程关闭弹窗并调用 `AdminService.RequireAdminAsync`（pending action 分别保持 `install-java` / `install-mysql` / `install-postgresql` / `install-redis`）；安装失败显示可复制日志错误框；新增 `RequestElevationOnUiAsync` / `ShowBackgroundErrorAsync` / `CloseDialogSilently` 辅助方法。

### 新增：常用功能 - URL Protocol
- **菜单**：常用功能右侧菜单新增 `URL Protocol`（`Page.UrlProtocol`，页面 tag `urlprotocol`，链接图标 `\uE71B`）；`MainWindow` 接入页面创建、窗口激活刷新与语言切换刷新。
- **模型与服务**：`Models/UrlProtocolModels.cs`（`UrlProtocolEntry` / `UrlProtocolDefaults`）+ `Services/UrlProtocolService.cs`。
  - 参考 xifangczy/URLProtocol 的注册表结构，但**直接注册到目标程序**（本软件不做协议中转）：`HKCU\Software\Classes\<协议名>` 默认值 `URL:<协议名> Protocol`、空值 `URL Protocol`，`shell\open\command` 默认值 `"目标程序.exe" [附加参数] "%1"`；当前用户级别，无需管理员权限。
  - 支持列出当前用户所有 URL 协议（跳过含 `.` 的注册表项）、新增/更新（允许改协议名，旧项删除）、删除；测试打开使用系统 Shell。
  - 命令解析兼容带引号、未加引号以及含空格未加引号的程序路径（按 `.exe/.bat/.cmd/.com/.msc/.ps1` 结尾识别），并保留用户自定义的 `%1` 位置（如 `"%1" -StartType:ed2k`）；协议名输入支持 `daen` / `daen:` / `daen://` 规范化，校验 `^[A-Za-z][A-Za-z0-9+_-]*$` 且长度 ≤64。
- **页面与弹窗** `Views/UrlProtocolPage.cs`：列表显示协议名、示例链接、目标程序、附加参数与完整注册命令；每行有编辑/删除按钮，右键菜单包含编辑、测试打开、复制协议名/示例链接/目标程序/注册命令、删除；添加/编辑弹窗实时预览示例链接、目标程序与注册命令，目标程序支持“浏览”选择（新增 `FolderPickerService.PickFile` + `UiHelpers.PickFileAsync`，管理员权限下也可用）。
- **文案**：中英文新增 `Page.UrlProtocol` / `UrlProtocol.*` 共 49 个键，两边各 1434 键一致。
- **实测**：用 `C:\Users\Microsoft\Desktop\大恩URL协议测试.exe` 注册 `daen`：
  - 注册表命令为 `"C:\Users\Microsoft\Desktop\大恩URL协议测试.exe" "%1"`；
  - 打开 `daen:asdasdasd`：测试软件启动，“解析后的URL参数”显示 `asdasdasd`；
  - 打开 `daen://asdasdasd`：测试软件启动，“当前进程启动参数”为 `"测试.exe" "daen://asdasdasd/"`，“解析后的URL参数”显示 `//asdasdasd/`（系统 Shell 会自动给 URL 末尾补 `/`，直接注册到目标程序时目标程序收到完整 URL）；
  - 编辑附加参数/改回空参数、删除协议、未加引号路径解析（Clash/weixin 等）均验证通过；测试后已删除 `daen` / `daentest` 测试项与临时 harness。
- Debug 构建 0 警告 0 错误；Release 单文件发布，截图确认 URL Protocol 页面（列出 79 项 HKCU 协议）、添加弹窗、UI 添加保存写入注册表正常。

## 最新变更（版本 1.0.3）
- **URL Protocol 筛选**：页面工具栏新增搜索输入框（`UrlProtocol.Search.Placeholder`），实时按协议名、目标程序、附加参数与完整注册命令进行不区分大小写筛选；有筛选词时列表标题显示 `匹配的协议（匹配数 / 总数）`，无匹配显示 `UrlProtocol.EmptyFiltered`；语言切换保留当前筛选词。
- **版本号更新**：`DaenEnv/DaenEnv.csproj`（Version 1.0.3 / ApplicationVersion 1.0.3.0）、`Services/ThemeService.cs` `AppInfoService.Version = "1.0.3"`、`app.manifest` 1.0.3.0。
- **更新日志**：新增 `updateLog/1.0.3_zh_cn.md`、`updateLog/1.0.3_en_us.md`（URL Protocol 模块、自动安装修复、列表筛选）。
- 中英语言包各 1437 键，完全一致。

## 最新变更（版本 1.0.4：退出时显示不可关闭的服务停止进度提示）
- **新增 `Views/ExitProgressWindow.cs`**：无边框、置顶、无关闭按钮的退出进度提示窗口；`OverlappedPresenter.SetBorderAndTitleBar(false,false)`、`IsResizable/IsMaximizable/IsMinimizable=false`、`IsAlwaysOnTop=true`；`AppWindow.Closing` 中未允许时 `Cancel=true`，拦截 Alt+F4/任务栏关闭；`SetServiceName` 线程安全更新“正在退出 {0} 服务…”，`CloseForExit` 放行关闭。
- **`App.ExitApplication` 改为异步流程**：保持方法签名不变（入口立即返回，`_exitInProgress` 防重入），`ExitApplicationCoreAsync` 在 UI 线程执行：
  - 未勾选“退出软件时保留正在运行的服务”时，后台 `DetectRunningServices` 扫描 MySQL / PostgreSQL / Redis / Nginx / MinIO 及进程内本地代理 / 端口转发是否运行；有运行项才创建 `ExitProgressWindow`，逐个 `await Task.Run(stop)` 并更新提示文案，全部结束后关闭提示窗口；
  - 无运行服务或勾选保留服务时静默停止仅进程内代理/转发，不闪提示窗口；
  - 最后释放激活监听、销毁托盘、关闭主/设置/下载窗口、释放单实例互斥体并 `Current.Exit()`。
- `LocalProxyService` / `PortForwardService` 新增 `HasRunningServices` 属性（锁内判断运行词典数量）。
- **文案**：zh-CN / en-US 新增 `Exit.Progress.Title`、`Exit.StoppingService`、`Exit.StoppingServiceFallback`、`Exit.Service.*`（MySQL / PostgreSQL / Redis / Nginx / MinIO / LocalProxy / PortForward）共 10 键，两边一致。
- **版本与日志**：`DaenEnv.csproj` Version 1.0.4 / ApplicationVersion 1.0.4.0、`AppInfoService.Version = "1.0.4"`、`app.manifest` 1.0.4.0；新增 `updateLog/1.0.4_zh_cn.md`、`updateLog/1.0.4_en_us.md`。
- Debug 构建 0 警告 0 错误。

## 最新变更（第二十七轮：常用功能新增 JetBrains 软件激活）
- **菜单**：常用功能右侧菜单新增 `JetBrains 激活`（`Page.JetBrains`，页面 tag `jetbrains`，图标 ``）；`MainWindow` 接入页面创建、窗口激活刷新、语言切换刷新。
- **页面** `Views/JetBrainsActivationPage.cs`：后台（无窗口）执行激活脚本并实时显示日志。
  - 脚本流程：写临时包装脚本 `data/temp/jetbrains_activate.ps1` → 包装脚本用 `Invoke-WebRequest` 拉取 `https://ckey.run`（PS 5.1 UA 自动得到 Windows 版脚本）→ 用正则移除 `Start-Process "http(s)://..."` 行（去掉激活完成后自动打开 ckey.run 网页）→ `Invoke-Expression` 执行。
  - 启动进程：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File <包装脚本>`，`UseShellExecute=false`、`CreateNoWindow=true`、重定向 stdin/stdout/stderr、UTF-8；`BeginOutputReadLine`/`BeginErrorReadLine` 实时追加日志到页面日志区并自动滚到底部。
  - 自动应答脚本 `Read-Host`：启动后向 stdin 写入 16 个换行并关闭 stdin（脚本默认选项：关闭软件确认、默认许可证名 `ckey.run`、默认到期日 `2099-12-31`、结尾提示）。
  - 非管理员：走统一提权 `AdminService.RequireAdminAsync(XamlRoot, PendingActionTag)`（`PendingActionTag = "jetbrains-activate"`），重启后 `App.xaml.cs` 恢复待办调 `MainWindow.StartJetBrainsActivation()` → 页面 `StartActivation()` 自动开始；管理员：确认弹窗后开始。
  - 页面提供“开始激活 / 停止（终止进程树）/ 复制命令 / 复制日志”，状态文字显示运行中/完成/失败（退出码）/已停止，日志区无内容时显示空提示。
- **文案**：zh-CN / en-US 同步更新 `JetBrains.*` 键（共 22 键），两边一致。
- Debug 构建 0 警告 0 错误。
- **踩坑/验证**：`ckey.run` 按 User-Agent 分发脚本，PowerShell 5.1 `Invoke-WebRequest` 默认 UA 会跳转到 `/win` 返回 Windows 版脚本（含 `WindowsPrincipal` 提权检测）；无窗口子进程下 `Clear-Host`、`[Console]::ForegroundColor`、`[Console]::Write("`r"...")` 均可用；正则补丁验证命中 1 次 `Start-Process "https://ckey.run"` 并成功替换。
- **版本与日志**：版本号更新为 1.0.5（`DaenEnv.csproj` / `AppInfoService.Version` / `app.manifest`），新增 `updateLog/1.0.5_zh_cn.md`、`updateLog/1.0.5_en_us.md`。

## 最新变更（第二十八轮：MySQL 连接慢修复、管理窗口去 N+1、子窗口加载遮罩）

### 修复：MySQL 8.4 / 5.7 “数据库管理 / 用户管理 / Navicat 连接都很慢”，9.7 却很快
- **实测根因**（用户机器，直接计时 `mysql.exe`）：
  - 5.7.44（`bind-address=127.0.0.1`）：默认 host（localhost）连接 **~2100 ms**，`--host=127.0.0.1` 仅 50 ms，`--host=::1` 约 2 s 后失败；
  - 9.7.4.1（`bind-address=127.0.0.1,::1`）：三种方式都是 50 ms；
  - 结论：mysql 客户端（Navicat 同理）连 `localhost` 时**优先尝试 IPv6 的 `::1`**；服务端只监听 IPv4 时要等 `::1` 失败再回退。正常机器这一步瞬间完成，但该机器上回环“连接被拒绝”要 ~2 s 才返回（空跑 `TcpClient` 同样 2 s，属于系统/安全软件层面，非本软件可控），每次连接白白多等 2 s；软件每条 SQL 都启动一次 `mysql.exe` 连一次，用户管理又是 N+1 查询，于是“几秒才出列表”。
  - 已排除：DNS 反解（`host_cache` 为空，回环名本地瞬间解析）；`skip-name-resolve` **不能用**（实测开启后 `root@localhost` 直接 1130/1045 拒绝登录，mysqladmin shutdown 也连不上）。
- **修复 1（对所有已装版本立即生效）**：`MySqlService.RunMySqlClientAsync` 统一启动 mysql / mysqladmin，显式传 `--protocol=TCP --host=<地址>`；`ResolveClientHost(installPath)` 按 my.ini 的 `bind-address` 选服务端真正监听的地址（含 127.0.0.1 / * / 0.0.0.0 / :: / localhost → 127.0.0.1；仅 ::1 → ::1；具体网卡 IP → 该 IP）；首选地址 `ERROR 2003` 时自动换另一个回环地址重试一次。`RunMySqlCommandAsync / QueryAsync / AdminAsync` 全部走该入口（连接超时常量化 10 s / 5 s）。
- **修复 2（新装实例）**：`MySqlService.GetDefaultBindAddress(version)`，`BuildDefaultConfig` 生成的 my.ini 在 8.0.13+ 默认 `bind-address=127.0.0.1,::1`（5.7 仍 `127.0.0.1`），让 Navicat 等用 `localhost` 的客户端也能直接命中；生成前用临时 socket 探测 `::1` 能否绑定（`IsIpv6LoopbackBindable`），机器整体禁用 IPv6 时只写 `127.0.0.1`，避免 mysqld 绑定失败。已安装实例的 my.ini 不改动（可在“常用配置”勾选“同时支持 IPv6”）。
- **修复 3（去 N+1）**：新增 `MySqlService.GetAllUserGrantsAsync`，一条 SQL（`information_schema.USER_PRIVILEGES` + `SCHEMA_PRIVILEGES` UNION ALL）读取全部账号的 `HasGlobal` / `Databases`，键为 `MySqlService.UserMetaKey(user, host)`（已改为 public）；USAGE 行占位保证每个账号都有条目。用户管理、数据库管理、“分配用户”弹窗改用它，并与用户列表 / 数据库列表 **并发**（`Task.WhenAll`）；`GetUserGrantsAsync`（SHOW GRANTS）仍用于单用户弹窗与授权修改。
- **实测**（临时控制台 harness 直接调用编译出的 `MySqlService`，真实启停 5.7.44 / 9.7.4.1）：用户列表 + 全部授权并发读取 5.7.44 ≈ 155 ms、9.7.4.1 ≈ 120 ms；批量结果与逐用户 `SHOW GRANTS` 全部一致（含无权限账号、`mysql.sys` 等系统账号）；`StartAsync` / `StopAsync`（mysqladmin 走新 host）正常，测完实例均已停止、配置未改动。Debug 构建 0 警告 0 错误。

### 新增：工具子窗口“加载中”遮罩（`Views/ToolWindowBase.cs`）
- 基类内置遮罩层（覆盖内容区域、阻挡点击）：半透明蒙版 `SolidBackgroundFillColorBaseBrush`（不透明度 0.55）+ 居中卡片（`CardBackgroundFillColorDefaultBrush` / `CardStrokeColorDefaultBrush`，取不到时回退）+ `ProgressRing` + “加载中...”（`Common.Loading`，中英同步新增）。
- 子类调用 `ShowLoading(string? text)` / `HideLoading()`（可嵌套，计数到 0 才隐藏）；**延迟 150 ms 显示**（`DispatcherQueueTimer`），操作在此之前完成则不出现，避免闪烁；显示时 150 ms 淡入（Storyboard），隐藏时关闭旋转圈动画；窗口 Closed 时停止定时器。
- 接入：MySQL / PostgreSQL 的数据库管理、用户管理窗口 `ReloadAsync`；MySQL 的“分配用户 / 添加用户 / 修改数据库权限”弹窗、PostgreSQL 的“分配用户 / 添加用户 / 修改数据库权限”弹窗在**弹窗打开前的数据读取**期间也显示遮罩；PostgreSQL 两个窗口的多条 psql 查询同样改为并发。

## 踩过的坑（第二十八轮补充）
- **localhost 不是 127.0.0.1**：Windows 上 MySQL 客户端对 `localhost` 先试 `::1`，服务端只监听 IPv4 时每次连接都要先失败一次；写死 `--host`（PostgreSQL 的 psql 早就传了 `-h 127.0.0.1`，MySQL 这边之前漏了）才是稳的。
- **别用 `--skip-name-resolve` 修这个问题**：开启后服务端按 IP 匹配账号，`'root'@'localhost'` 无法登录，软件所有管理功能与 `mysqladmin shutdown` 都会失败。
- **information_schema 批量授权口径**：`USER_PRIVILEGES` 对没有全局权限的账号只有一行 `USAGE`，过滤掉后该账号在结果里没有条目，需要用 USAGE 行占位才是“每个账号都有条目”。
- **在普通控制台里调用 DaenEnv.dll**：程序集带 Windows App SDK 自动初始化器，直接反射/引用调用会报找不到 `Microsoft.WindowsAppRuntime.dll`；把 Debug 输出目录里的运行时 DLL 复制到 harness 输出目录即可。
- **Git Bash 里不要用 `python - <<EOF` 传脚本**：会卡住不返回；临时脚本写文件后再执行。

## 最新变更（版本 1.0.6）
- 版本号更新为 1.0.6：`DaenEnv/DaenEnv.csproj`（Version 1.0.6 / ApplicationVersion 1.0.6.0）、`Services/ThemeService.cs` `AppInfoService.Version = "1.0.6"`、`app.manifest` 1.0.6.0。
- 新增更新日志：`updateLog/1.0.6_zh_cn.md`、`updateLog/1.0.6_en_us.md`（MySQL 管理窗口加载慢修复、授权批量读取、新装实例默认双栈监听、子窗口加载遮罩）。
- 中英语言包各 1470 键，完全一致；Debug 构建 0 警告 0 错误。
