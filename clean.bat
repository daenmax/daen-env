@echo off
chcp 65001 >nul
echo ============================================
echo   DaenEnv 清理编译产物脚本
echo ============================================

cd /d "%~dp0"

echo 正在清理 bin、obj、build 目录...
if exist "DaenEnv\bin" rd /s /q "DaenEnv\bin"
if exist "DaenEnv\obj" rd /s /q "DaenEnv\obj"
if exist "build" rd /s /q "build"

echo 清理完成！
pause
