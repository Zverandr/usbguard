@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

net session >nul 2>&1
if errorlevel 1 (
    echo Требуются права администратора. Запустите файл правой кнопкой -^> "Запуск от имени администратора".
    pause
    exit /b 1
)

echo Удаление службы "USBDRIVE (OFF\ON)" и снятие блокировки...
"%~dp0UsbGuard.exe" --uninstall
echo.
pause
