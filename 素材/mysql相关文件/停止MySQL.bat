@echo off
chcp 65001 >nul
title 停止 MySQL 服务
echo ===============================================
echo           停止 MySQL 服务 By DaenQQ13301666564
echo ===============================================
echo.

tasklist | findstr /i "mysqld.exe" >nul
if %errorLevel% equ 0 (
    echo 正在停止 MySQL 服务...
    taskkill /f /im mysqld.exe >nul 2>&1
    if %errorLevel% equ 0 (
        echo ✓ MySQL 服务已停止
    ) else (
        echo × 停止服务失败
    )
) else (
    echo MySQL 服务未在运行
)

echo.
pause