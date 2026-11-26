@echo off
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

echo [DELETE] "TxtConverter\Core\Enums\CompressionLevel.cs"
if exist "TxtConverter\Core\Enums\CompressionLevel.cs" (
    del /f /q "TxtConverter\Core\Enums\CompressionLevel.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Core\Enums\CompressionLevel.cs" not found
)

echo [OK] Filesystem operations completed.
exit /b 0

:fail
echo [ERROR] Filesystem operation failed.
exit /b 1