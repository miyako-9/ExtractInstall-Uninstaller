@echo off
rem CLI 辅助启动器：优先调用发布的自包含 CLI；缺失时回退到 Debug 构建的 CLI DLL（内部验收/AI 调用）。
setlocal
set "STANDALONE=%~dp0publish\standalone\Uninstaller.Cli\Uninstaller.Cli.exe"
if exist "%STANDALONE%" (
  "%STANDALONE%" %*
  exit /b %errorlevel%
)
set "CLI_DLL=%~dp0src\Uninstaller.Cli\bin\Debug\net11.0-windows\Uninstaller.Cli.dll"
if not exist "%CLI_DLL%" (
  echo [错误] 未找到 CLI 产物：%CLI_DLL%
  echo 请先运行: dotnet build Uninstaller.slnx -c Debug 或执行 Publish-Release.ps1
  exit /b 1
)
"C:\Program Files\dotnet\dotnet.exe" "%CLI_DLL%" %*
