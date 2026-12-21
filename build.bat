@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ОШИБКА] Не найден компилятор C# .NET Framework ^(csc.exe^).
    echo Установите .NET Framework 4.8 или соберите проект в Visual Studio.
    pause
    exit /b 1
)

echo Компиляция...
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /utf8output ^
 /win32manifest:"src\app.manifest" /out:"UsbGuard.exe" ^
 /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.ServiceProcess.dll ^
 "src\Native.cs" "src\Core.cs" "src\UsbDevices.cs" "src\UsbPolicy.cs" "src\Ipc.cs" ^
 "src\GuardService.cs" "src\Installer.cs" "src\MainForm.cs" "src\Program.cs"

if errorlevel 1 (
    echo.
    echo [ОШИБКА] Сборка не удалась.
    pause
    exit /b 1
)

echo.
echo Готово: %~dp0UsbGuard.exe
echo Для установки запустите install.bat от имени администратора.
pause
