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
