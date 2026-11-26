@echo off
rem Local test build: stop the running FlowLing, rebuild Debug, start it with diagnostics on.
rem Raw model output of the latest translation: %APPDATA%\FlowLing\diagnostics\llm-output-latest.json
setlocal
cd /d "%~dp0"

echo Stopping running FlowLing...
taskkill /im FlowLing.App.exe /f >nul 2>&1
taskkill /im FlowLing.UiaWorker.exe /f >nul 2>&1
taskkill /im FlowLing.UiaWorker.Fast.exe /f >nul 2>&1
taskkill /im FlowLing.UiaWorker.Deep.exe /f >nul 2>&1

echo Building Debug...
dotnet build "src\FlowLing.App\FlowLing.App.csproj" -c Debug -nologo -v q
if errorlevel 1 (
    echo.
    echo Build failed.
    pause
    exit /b 1
)

set FLOWLING_DIAGNOSTICS=true
set FLOWLING_LLM_OUTPUT=true
start "" "src\FlowLing.App\bin\Debug\net10.0-windows\FlowLing.App.exe"
echo FlowLing started from the fresh Debug build.
timeout /t 2 >nul
