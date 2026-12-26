# DaenEnv

> An all-in-one Windows development environment manager built with WinUI 3 — bringing Java, databases, file servers, web servers and everyday developer utilities together in one app.

English | [简体中文](README.md)

DaenEnv is a desktop environment management tool for Windows developers. It provides a unified visual interface to download, install, start/stop and configure common local development software and services. It ships with Simplified Chinese / English UI and light/dark themes, and is published as a self-contained single `exe` so end users do not need to install .NET or the Windows App SDK runtime.

## ✨ Highlights

- 🧭 **Overview dashboard**: Shows the current default Java, status of all databases / file servers (FTP/WebDAV/MinIO) / Nginx, plus local network proxies and port forwarding, with per-item stop and one-click stop for each section.
- ☕ **Java environment management**: OpenJDK JDK, Oracle JDK and Azul Zulu; download/install multiple versions, switch the default, and maintain the system `JAVA_HOME`.
- 🗄️ **Database management**: Install, start/stop, configure, and manage databases and users for MySQL, PostgreSQL and Redis.
- 🌐 **File servers**: In-process FTP and WebDAV servers with no extra software required; also manages MinIO object storage (S3-compatible) download, installation, start/stop and configuration.
- 🚀 **Web server & sites**: Nginx version management, main config editing, reload, and visual management of reverse proxies and static websites.
- 🧰 **Utilities**: HOST file editor & backups, Git identities, local network proxy, port forwarding, port scan, port check, `node_modules` cleanup, and JetBrains software activation.
- 🎨 **Modern UI**: WinUI 3 with Acrylic/Mica backdrops, system/light/dark themes, and instant Chinese/English switching.
- 📦 **Ready to run**: Self-contained single-file release, portable; tray support, built-in app updates and a download manager.
- 🟢 **Portable & green**: All settings and data are stored in the `data` folder next to the executable by default; no installation, startup entries, scheduled tasks or Windows services are created, and deleting the folder removes everything.

---

## 🧭 Overview

The app opens on the Overview page by default, giving you a single screen for the current development environment:

- Top summary: running services, other running items, and installed instances.
- Development environment: current default Java (read from system `JAVA_HOME` and JDK `release` file).
- Service status: MySQL, PostgreSQL, Redis, FTP, WebDAV, MinIO and Nginx status, version/port info; stop individual instances or use one-click stop for the whole group.
- Other running items: network proxies and port forwarding; stop individual items or use one-click stop for the group.

![Overview](预览/1.png)

---

## ☕ Java Environment Management

Supports **OpenJDK JDK / Oracle JDK / Azul Zulu** distributions:

- Version lists come from remote `java.json`, follow the app proxy and GitHub accelerator settings, and are cached locally.
- Version states: **Not installed / Downloaded / Installed** — download when not installed, install when downloaded, re-download when installed.
- Downloads show progress and support pause/resume and HTTP Range resume; zip files stay in the data directory `temp` for reuse.
- Installation extracts into the Java install directory and strips the top-level folder inside the zip automatically.
- Optionally **Set as default**, which writes system `JAVA_HOME` and ensures `Path` contains `%JAVA_HOME%\bin`.
- Supports editing `net.properties`, opening the install directory, and uninstalling installed JDKs.

| Install new Java | Downloading |
| :---: | :---: |
| ![Install new Java](预览/2.png) | ![Downloading](预览/3.png) |

> Operations that modify system environment variables require administrator privileges; the app prompts to restart elevated and automatically restores the current page and pending action after restart.

---

## 🗄️ Database Management

### MySQL

- Install multiple versions and run multiple instances side by side; the list shows status, port and version.
- Start/stop instances with one click; the first start initializes the data directory and sets the root password automatically.
- Common configuration (bind address, charset/collation, storage engine, max connections, InnoDB buffer pool, timeout, max packet size, etc.), config file editor, port editor, log viewer, root password, open install directory and uninstall.
- Database management: add databases (charset/collation recommended by MySQL version), drop databases and assign users.
- User management: add/edit users, change password, database privileges, connection host, lock/unlock, copy username/password, delete users, and allow root connections from any host.

| MySQL common config | Databases · Add database |
| :---: | :---: |
| ![MySQL common config](预览/4.png) | ![Add database](预览/5.png) |
| **Databases · Assign users** | **Users · Edit database privileges** |
| ![Assign users](预览/6.png) | ![Edit database privileges](预览/7.png) |

![MySQL user management context menu](预览/8.png)

### PostgreSQL

PostgreSQL also supports version installation, start/stop, common configuration, config file/port/log viewing, password management, database management and user/role management (password, login permission, role privileges, database access grants, etc.).

### Redis

- Install multiple versions and monitor running status.
- Common configuration covers bind address, IPv6, max memory, eviction policy, AOF persistence and fsync policy, database count, timeout, max clients, log level, protected mode, data directory/RDB file name, etc.
- Supports config file editing, port editing, log viewing, changing/clearing `requirepass`, and opening the install directory.

![Redis page and common config](预览/9.png)

---

## 🌐 File Servers

FTP and WebDAV servers run inside the app process, and MinIO object storage (S3-compatible) download, installation, start/stop and configuration management is integrated as well:

- Start/stop, common config, raw config editor, user management, root directory management, log viewer, copy connection info and open root directory.
- Each user can have an independent root directory, read/write or read-only permission, and enabled/disabled state.
- Supports listen address selection, optional IPv6, port conflict detection and quick copying of connection addresses.

### FTP

Configurable port, bind address, IPv6, max connections, idle timeout and passive mode port range.

| FTP page and common config | FTP user management |
| :---: | :---: |
| ![FTP page and common config](预览/10.png) | ![FTP user management](预览/11.png) |

### WebDAV

Configurable port, bind address, IPv6, path prefix (e.g. `/webdav`), anonymous read-only access and user management.

![WebDAV page](预览/12.png)

### MinIO

- Supports the fixed release `RELEASE.2025-04-22T22-12-26Z` (the last build before the console was slimmed down, keeping the full legacy console), with download, installation, uninstall and reinstall after uninstall.
- Default API port `9000` and console port `9001`; configurable listen address, API/console ports, data directory, access key (Root User) and secret key (Root Password).
- Supports start/stop, common config, config file editor, log viewer, copying connection info, opening the console (opens the web console in the default browser), and opening the install/data directories.
- The data directory, configuration file and log file are stored by default under the MinIO install directory configured in Settings: `data\`, `config\minio.json` and `logs\minio.log`.

---

## 🚀 Web Server & Site Management

### Nginx

- Install and manage multiple versions; only one Nginx instance may run at a time — starting another version stops the running one automatically.
- View running status, start/stop, site count and listening port summary.
- Edit main config, view logs, reload config, go to site management, open install/config directories.
- Install and uninstall Nginx versions.

| Install Nginx | Nginx running status |
| :---: | :---: |
| ![Install Nginx](预览/13.png) | ![Nginx running status](预览/14.png) |

### Site Management

Supports **Reverse Proxy** and **Static Website** sites, automatically generating Nginx configs and reloading:

- **Reverse proxy**: IP or domain (multiple domains) entry, optionally sync to system hosts; IPv6, match path, HTTP/WebSocket, timeout and enabled state; automatically generates common proxy headers.
- **Static website**: listen path, root directory, index files, timeout and enabled state.
- **Location management**: add static file, reverse proxy or custom Location rules per site.
- Context menu supports edit, view config file, disable/enable, duplicate site, copy URL, open config directory, reload Nginx and delete.

| Reverse proxy sites | Edit reverse proxy |
| :---: | :---: |
| ![Reverse proxy sites](预览/15.png) | ![Edit reverse proxy](预览/16.png) |
| **Static website** | **Location management** |
| ![Static website](预览/17.png) | ![Location management](预览/18.png) |

---

## 🧰 Utilities

### HOST

- View and edit the system hosts file directly; click Save to apply.
- Requests elevation and saves after restart if the current process lacks write permission.
- Backup management: create, restore and delete backups, plus open the backup folder and copy the file path.

![HOST](预览/19.png)

### Git Identities

- Reads `~/.gitconfig` and `~/.ssh/config` to manage multiple Git identities (username, email, HostName, Host, key).
- Set a default identity to write into global Git config; add, edit and delete identities.
- SSH key management: create keys, link existing keys, copy public keys, view and delete.
- Project identity: drag a project folder (or its `.git` folder) to inspect the effective identity and switch between global or a specific identity by writing the project `.git\config`.

![Git identities](预览/20.png)

### Network Proxy

- Manage multiple local HTTP / SOCKS5 proxy configurations with independent start/stop.
- Supports client username/password authentication and an upstream proxy (protocol, host, port and optional auth).
- Supports in-memory logs, copying proxy URL/listen address/credentials, rename and delete.

![Network proxy](预览/21.png)

### Port Forwarding

- Manage multiple TCP / UDP forwarding rules (listen address/port, target address/port, note).
- Each rule starts/stops independently; supports edit, duplicate and delete.
- Supports per-rule in-memory log viewer and copying listen/target addresses.

![Port forwarding](预览/22.png)

### Port Scan

- Enter a target IP or domain, port range and per-port timeout to scan open ports.
- Results show common service hints for ports (e.g. HTTP, SMB) and elapsed time.

![Port scan](预览/23.png)

### Port Check

- Check TCP (listening/connections) and UDP port usage.
- Shows the occupying process: PID, name, path, start time and memory usage.
- Supports ending the process and copying PID, process path and local address.

![Port check](预览/24.png)

### node_modules Cleanup

- Drag a `node_modules` folder or a project folder containing it to delete it quickly.
- Uses .NET built-in file APIs recursively, with no dependency on Node/npm or rimraf; handles read-only files, `\\?\` long paths, directory junctions/symlinks, and retries locked files with a clear failure report.

![node_modules cleanup](预览/25.png)

### JetBrains Software Activation

- Runs the JetBrains activation script (`irm ckey.run | iex`) in the background with one click, without opening a PowerShell window.
- Streams the script log to the page in real time and confirms interactive prompts automatically with Enter (using default options).
- Removes the script's behavior of automatically opening the `https://ckey.run` webpage after completion.
- Supports stopping the script and copying the command or log; when not running as administrator, the app prompts to restart elevated and starts activation automatically afterwards.

---

## ⚙️ Settings

| Section | Description |
| --- | --- |
| **General** | UI language, app network proxy (none/system/HTTP/SOCKS5), GitHub accelerator, update policy and channel, max concurrent downloads, auto-install after download, keep services running on exit. |
| **Appearance** | Theme (system/light/dark), window backdrop (Acrylic/Mica), custom app title. |
| **Data** | View/open the current data directory, change and migrate the data directory (restart required), and set install directories for Java / MySQL / PostgreSQL / Redis / Nginx / MinIO. |
| **About** | Project homepage, current version, check for updates and install updates. |

| General | Appearance |
| :---: | :---: |
| ![Settings - General](预览/26.png) | ![Settings - Appearance](预览/27.png) |
| **Data** | **About** |
| ![Settings - Data](预览/28.png) | ![Settings - About](预览/29.png) |

---

## 🌙 Dark Theme & Download Manager

- Supports light, dark and system themes; title bar, controls and cards adapt together, with switchable Acrylic/Mica backdrops.
- The download manager lists active and completed tasks, supports pause/resume, HTTP Range resume, context-menu resume/delete/open folder and clearing task history. Each task also shows the actual download URL and network method (GitHub accelerator / HTTP or SOCKS5 proxy / system proxy / direct), so you can tell at a glance how it is being downloaded. When downloads are active, the title bar icon shows a badge and pulse animation.

![Dark theme and download manager](预览/30.png)

---

## 🛠 Tech Stack

| Item | Technology |
| --- | --- |
| Language | C# / .NET 10 (`net10.0-windows10.0.22621.0`) |
| UI framework | WinUI 3 (Windows App SDK 2.5.1) |
| Architecture | Code-built UI + layered services (Models / Services / Views), MVVM notifications |
| Tray icon | H.NotifyIcon.WinUI |
| FTP server | FubarDev.FtpServer 3.x |
| WebDAV server | NWebDav 0.1.x |
| Localization | Simplified Chinese / English (embedded JSON language packs, instant switching) |
| Distribution | Self-contained single-file Unpackaged (`win-x64`, no runtime installation required) |

---

## 📦 Download & Run

1. Download the latest `DaenEnv.exe` from [GitHub Releases](https://github.com/daenmax/daen-env/releases).
2. Double-click to run — no .NET or Windows App SDK runtime installation is required.
3. On first run a `data` directory is created next to the `exe`; you can change and migrate it in **Settings → Data**.
4. Closing the window lets you choose **Hide to tray** or **Exit**. The tray context menu supports show/hide, settings, about and exit.

> Operations that modify `JAVA_HOME`, system hosts or other sensitive settings prompt to restart as administrator and continue the pending action after elevation.

---

## 🟢 Portable & Green

- **Everything stays in the app folder**: by default, settings, cache, downloaded files, database / file server / Nginx data and logs are all stored in the `data` folder next to the executable (MinIO's data directory, config and logs are stored by default in the `Extensions\MinIO` install directory next to the executable), without scattering files elsewhere in the system.
- **Fully portable**: no installer is required, and no startup entries, scheduled tasks or Windows services are created; no registry configuration is written. Exit the app from the tray and delete the whole folder to clean up completely.
- **System changes only on request**: system-level actions such as Set as default Java (writing `JAVA_HOME` / `Path`), editing the system hosts file or syncing site hosts only run when you explicitly trigger them, after the elevation prompt.
- To store data on another drive, change and migrate the data directory in **Settings → Data**; in that case only a data-directory pointer is kept at `%LocalAppData%\DaenEnv\datadir.txt`.

---

## 🧑‍💻 Build from Source

Requirements:

- Windows 10 1809 (17763) or later, x64
- Visual Studio 2026 or .NET SDK 10.0.401 (with Windows App SDK support)

Two helper scripts are provided in the repository root:

- `build.bat`: restore NuGet packages → Release self-contained single-file publish → copy output to `build\DaenEnv.exe`
- `clean.bat`: remove `DaenEnv\bin`, `DaenEnv\obj` and `build`

Or run a Debug build directly:

```bash
dotnet build DaenEnv\DaenEnv.csproj -c Debug -p:Platform=x64
```

---

## 📁 Data Directory

The default data directory is the `data` folder next to the `exe` (a custom data-directory pointer is stored in `%LocalAppData%\DaenEnv\datadir.txt`). It mainly contains:

- `config/`: app settings, MySQL/PostgreSQL/Redis metadata, FTP/WebDAV configs, local proxy and port-forwarding rules
- `cache/`: remote version catalog cache and app icon cache
- `temp/`: temporary download files and downloaded installers
- `download/`: download task records
- `logs/`: in-process service logs such as FTP/WebDAV

> MinIO's data directory, config file and log file are stored by default under the MinIO install directory configured in Settings (default: `data\`, `config\minio.json` and `logs\minio.log` under `Extensions\MinIO` next to the exe).

When changing the data directory, the target directory must be empty or not exist, and cannot be a parent or child of the current data directory; a restart is required after migration.

---

## 🌐 Network & Version Catalogs

- All network features follow **Settings → General → Proxy**: no proxy, follow system, HTTP proxy or SOCKS5 proxy (with optional username/password authentication).
- By default the app uses "No proxy + GitHub accelerator" so data can be fetched without a system proxy; app updates can use either the GitHub direct URL or GitHub proxy channel.
- Downloadable version catalogs live in the repository `remote/` directory:
  - `remote/java.json`: Java vendors, versions and download URLs
  - `remote/db.json`: MySQL / PostgreSQL / Redis versions and download URLs
  - `remote/web.json`: Nginx versions and download URLs
- MinIO is fixed to `RELEASE.2025-04-22T22-12-26Z` and downloaded directly from the GitHub Release assets; it is not configured in the `remote/` catalogs.

---

## 📄 License

This project is open source under the [MIT License](LICENSE).

- Repository: <https://github.com/daenmax/daen-env>
- Issues: <https://github.com/daenmax/daen-env/issues>
