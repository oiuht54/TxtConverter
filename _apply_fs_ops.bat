@echo off
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

if exist "TxtConverter\Cli\Commands\AiCommand.cs" (
    echo [DELETE] "TxtConverter\Cli\Commands\AiCommand.cs"
    del /f /q "TxtConverter\Cli\Commands\AiCommand.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Cli\Commands\AiCommand.cs" not found
)

if exist "TxtConverter\Cli\AiSelectionService.cs" (
    echo [DELETE] "TxtConverter\Cli\AiSelectionService.cs"
    del /f /q "TxtConverter\Cli\AiSelectionService.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Cli\AiSelectionService.cs" not found
)

if exist "TxtConverter\Cli\AiRequestOptions.cs" (
    echo [DELETE] "TxtConverter\Cli\AiRequestOptions.cs"
    del /f /q "TxtConverter\Cli\AiRequestOptions.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Cli\AiRequestOptions.cs" not found
)

if exist "TxtConverter\Views\AiTaskWindow.xaml" (
    echo [DELETE] "TxtConverter\Views\AiTaskWindow.xaml"
    del /f /q "TxtConverter\Views\AiTaskWindow.xaml"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Views\AiTaskWindow.xaml" not found
)

if exist "TxtConverter\Views\AiTaskWindow.xaml.cs" (
    echo [DELETE] "TxtConverter\Views\AiTaskWindow.xaml.cs"
    del /f /q "TxtConverter\Views\AiTaskWindow.xaml.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Views\AiTaskWindow.xaml.cs" not found
)

if exist "TxtConverter\Services\GeminiClient.cs" (
    echo [DELETE] "TxtConverter\Services\GeminiClient.cs"
    del /f /q "TxtConverter\Services\GeminiClient.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\GeminiClient.cs" not found
)

if exist "TxtConverter\Services\Ai\AiAnalysisResult.cs" (
    echo [DELETE] "TxtConverter\Services\Ai\AiAnalysisResult.cs"
    del /f /q "TxtConverter\Services\Ai\AiAnalysisResult.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai\AiAnalysisResult.cs" not found
)

if exist "TxtConverter\Services\Ai\AiClientFactory.cs" (
    echo [DELETE] "TxtConverter\Services\Ai\AiClientFactory.cs"
    del /f /q "TxtConverter\Services\Ai\AiClientFactory.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai\AiClientFactory.cs" not found
)

if exist "TxtConverter\Services\Ai\IAiClient.cs" (
    echo [DELETE] "TxtConverter\Services\Ai\IAiClient.cs"
    del /f /q "TxtConverter\Services\Ai\IAiClient.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai\IAiClient.cs" not found
)

if exist "TxtConverter\Services\Ai\NvidiaClient.cs" (
    echo [DELETE] "TxtConverter\Services\Ai\NvidiaClient.cs"
    del /f /q "TxtConverter\Services\Ai\NvidiaClient.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai\NvidiaClient.cs" not found
)

if exist "TxtConverter\Services\Ai\OpenAiCompatibleClient.cs" (
    echo [DELETE] "TxtConverter\Services\Ai\OpenAiCompatibleClient.cs"
    del /f /q "TxtConverter\Services\Ai\OpenAiCompatibleClient.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai\OpenAiCompatibleClient.cs" not found
)

if exist "TxtConverter\Services\Ai" (
    echo [RMDIR] "TxtConverter\Services\Ai"
    rmdir /s /q "TxtConverter\Services\Ai"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Services\Ai" not found
)

if exist "TxtConverter\Core\Enums\AiProvider.cs" (
    echo [DELETE] "TxtConverter\Core\Enums\AiProvider.cs"
    del /f /q "TxtConverter\Core\Enums\AiProvider.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Core\Enums\AiProvider.cs" not found
)

if exist "TxtConverter\Core\Logic\AiFileMatcher.cs" (
    echo [DELETE] "TxtConverter\Core\Logic\AiFileMatcher.cs"
    del /f /q "TxtConverter\Core\Logic\AiFileMatcher.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Core\Logic\AiFileMatcher.cs" not found
)

if exist "TxtConverter\Core\Logic\ContextBuilder.cs" (
    echo [DELETE] "TxtConverter\Core\Logic\ContextBuilder.cs"
    del /f /q "TxtConverter\Core\Logic\ContextBuilder.cs"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "TxtConverter\Core\Logic\ContextBuilder.cs" not found
)

if exist "docs\CLI_PARITY_PLAN.md" (
    echo [DELETE] "docs\CLI_PARITY_PLAN.md"
    del /f /q "docs\CLI_PARITY_PLAN.md"
    if errorlevel 1 goto :fail
) else (
    echo [SKIP] "docs\CLI_PARITY_PLAN.md" not found
)

echo [OK] Filesystem operations completed.
exit /b 0

:fail
echo [ERROR] Filesystem operation failed.
exit /b 1