@echo off
chcp 65001 >nul
title MySQL 服务启动
echo ===============================================
echo        MySQL 服务启动 By DaenQQ13301666564
echo ===============================================
echo.

set MYSQL_HOME=%~dp0
set MYSQL_HOME=%MYSQL_HOME:~0,-1%

echo 检查MySQL是否已在运行...
tasklist | findstr /i "mysqld.exe" >nul
if %errorLevel% equ 0 (
    echo MySQL 服务已经在运行中！
    echo.
    echo 按任意键退出...
    pause >nul
    exit /b 0
)

echo 启动 MySQL 服务...
cd /d "%MYSQL_HOME%\bin"

REM 使用 start /B 在后台启动，不显示窗口
start "MySQL Server" /B mysqld --defaults-file=../my.ini

REM 等待2秒让服务启动
timeout /t 2 /nobreak >nul

echo 检查MySQL启动状态...
timeout /t 3 /nobreak >nul

tasklist | findstr /i "mysqld.exe" >nul
if %errorLevel% equ 0 (
    echo ✓ MySQL 服务已成功在后台启动！
    echo.
    echo 请不要关闭此窗口，否则MySQL服务会停止运行。
    echo.
    echo 要停止服务，请直接关闭该窗口
) else (
    echo × MySQL 服务启动失败！
    echo 请检查错误日志：%MYSQL_HOME%\data\*.err
)

echo.
pause >nul