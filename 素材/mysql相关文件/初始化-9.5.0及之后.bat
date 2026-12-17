@echo off
chcp 65001 >nul
title MySQL 自动配置工具 By DaenQQ13301666564

echo ===============================================
echo        MySQL 自动配置工具 By Daen QQ13301666564
echo ===============================================
echo.
echo 将按顺序执行以下操作
echo.
echo 1.生成 MySQL 配置文件 (my.ini)
echo.
echo 2.初始化 MySQL 数据库
echo.
echo 3.启动并设置密码为 root
echo.
echo 开始执行...
echo.

REM 获取当前运行目录
set "CURRENT_DIR=%~dp0"
set "CURRENT_DIR=%CURRENT_DIR:~0,-1%"
set "MYSQL_HOME=%CURRENT_DIR%"
set "MYSQL_BIN=%MYSQL_HOME%\bin"
set "MYSQL_DATA=%MYSQL_HOME%\data"

echo ===============================================
echo           步骤 1: 生成 MySQL 配置文件
echo ===============================================
echo.

echo 当前运行目录: %CURRENT_DIR%
echo.

REM 将路径中的反斜杠替换为正斜杠
set "CURRENT_DIR_FORWARD=%CURRENT_DIR:\=/%"

echo 正在生成 my.ini 配置文件...
(
echo [mysql]
echo default-character-set=utf8mb4
echo.
echo [mysqld]
echo port=3306
echo # default_authentication_plugin=mysql_native_password
echo basedir=%CURRENT_DIR_FORWARD%/
echo datadir=%CURRENT_DIR_FORWARD%/data/
echo character-set-server=utf8mb4
echo default-storage-engine=InnoDB
echo max_connections=1000
echo collation-server=utf8mb4_unicode_ci
echo init_connect='SET NAMES utf8mb4'
echo innodb_buffer_pool_size=64M
echo innodb_flush_log_at_trx_commit=1
echo innodb_lock_wait_timeout=120
echo innodb_log_buffer_size=4M
REM echo innodb_log_file_size=256M 9.5.0不支持
echo interactive_timeout=120
echo join_buffer_size=2M
echo key_buffer_size=32M
echo log-error="%CURRENT_DIR_FORWARD%/data/mysql_error.log"
echo log_error_verbosity=1
echo max_allowed_packet=16M
echo max_heap_table_size=64M
echo myisam_max_sort_file_size=64G
echo myisam_sort_buffer_size=32M
echo read_buffer_size=512kb
echo read_rnd_buffer_size=4M
echo server_id=1
echo skip-external-locking=on
echo sort_buffer_size=256kb
echo table_open_cache=256
echo thread_cache_size=16
echo tmp_table_size=64M
echo wait_timeout=120
echo.
echo [client]
echo port=3306
echo default-character-set=utf8mb4
) > "%CURRENT_DIR%\my.ini"

REM 修复：直接检查文件是否生成成功
if exist "%CURRENT_DIR%\my.ini" (
    echo ✓ my.ini 配置文件生成成功！
	echo.
    echo 文件位置: %CURRENT_DIR%\my.ini
) else (
    echo × 配置文件生成失败！
    pause
    exit /b 1
)

echo.
echo ===============================================
echo           步骤 2: 初始化 MySQL 数据库
echo ===============================================
echo.

if not exist "%MYSQL_BIN%\mysqld.exe" (
    echo 错误：未找到 mysqld.exe，请确保脚本放在MySQL根目录
    pause
    exit /b 1
)

if not exist "%MYSQL_HOME%\my.ini" (
    echo 错误：未找到 my.ini 配置文件
    pause
    exit /b 1
)

echo 切换到 MySQL bin 目录...
cd /d "%MYSQL_BIN%"
echo 当前目录: %cd%
echo.

echo 删除旧的数据目录...
if exist "%MYSQL_DATA%" (
    rmdir /S /Q "%MYSQL_DATA%" 2>nul
    if exist "%MYSQL_DATA%" (
        echo 错误：无法删除数据目录，可能有文件被占用
        pause
        exit /b 1
    )
)

echo 创建新的数据目录...
mkdir "%MYSQL_DATA%" 2>nul

echo.
echo 开始初始化 MySQL 数据库...
echo.


echo 正在初始化数据库（无密码模式）...
mysqld --defaults-file="%MYSQL_HOME%\my.ini" --initialize-insecure --console

if %errorLevel% neq 0 (
    echo.
    echo 错误：数据库初始化失败！
    pause
    exit /b 1
)

echo.
echo ✓ 数据库初始化成功！
echo.

echo ===============================================
echo       步骤 3: 启动并设置密码为 root
echo ===============================================
echo.

REM 检查MySQL是否已在运行
tasklist | findstr /i "mysqld.exe" >nul
if %errorLevel% equ 0 (
    echo MySQL 服务已经在运行中！
    goto SET_PASSWORD
)

echo 启动 MySQL 服务...
echo.

REM 启动MySQL服务（后台方式）
cd /d "%MYSQL_BIN%"
start "MySQL Server" /B mysqld --defaults-file=../my.ini --console

REM 等待服务启动
echo 等待MySQL服务启动...
timeout /t 5 /nobreak >nul

:SET_PASSWORD
echo.
echo 设置 root 密码为 'root'...
echo.

REM 尝试设置密码，最多重试3次
set MAX_RETRY=3
set RETRY_COUNT=0

:RETRY_PASSWORD
set /a RETRY_COUNT+=1
echo 第 %RETRY_COUNT% 次尝试设置密码...

mysql -u root -e "ALTER USER 'root'@'localhost' IDENTIFIED BY 'root'; FLUSH PRIVILEGES;" --connect-timeout=10 >nul 2>&1

if %errorLevel% equ 0 (
    echo ✓ 密码设置成功！
    goto SUCCESS
) else (
    echo × 第 %RETRY_COUNT% 次设置失败，等待后重试...
    if %RETRY_COUNT% lss %MAX_RETRY% (
        timeout /t 3 /nobreak >nul
        goto RETRY_PASSWORD
    ) else (
        echo.
        echo 错误：无法设置密码，请检查：
        echo 1. MySQL服务是否正常启动
        echo 2. 手动执行以下命令设置密码：
        echo    cd bin
        echo    mysql -u root -e "ALTER USER 'root'@'localhost' IDENTIFIED BY 'root'; FLUSH PRIVILEGES;"
        pause
        exit /b 1
    )
)

:SUCCESS
echo.
echo ===============================================
echo           所有操作完成！感谢使用
echo ===============================================
echo.
echo ✓ MySQL 配置完成！
echo.
echo 连接信息
echo 地址: 127.0.0.1
echo 端口: 3306
echo 用户名: root
echo 密码: root
echo.
echo.
echo 现在可关闭该窗口，双击 启动MySQL.bat 即可
echo.
pause