@echo off
setlocal EnableExtensions

pushd "%~dp0" >nul 2>&1
if errorlevel 1 (
    echo [ERROR] Failed to switch to script directory "%~dp0".
    exit /b 1
)

set "EXIT_CODE=0"

call :DeleteFile "TxtConverter\Core\Logic\Reporting\PdfReportGenerator.cs"
call :DeleteFile "TxtConverter\Core\Enums\PdfMode.cs"

popd >nul 2>&1

if "%EXIT_CODE%"=="0" (
    echo Cleanup completed successfully.
) else (
    echo Cleanup finished with errors.
)
exit /b %EXIT_CODE%

:DeleteFile
set "TARGET=%~1"
if not exist "%TARGET%" (
    echo [SKIPPED] Not found: "%TARGET%"
    exit /b 0
)
del /f /q "%TARGET%"
if exist "%TARGET%" (
    echo [ERROR] Failed to delete: "%TARGET%"
    set "EXIT_CODE=1"
    exit /b 1
)
echo [DELETED] "%TARGET%"
exit /b 0