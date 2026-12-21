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

if not exist "%~dp0UsbGuard.exe" (
    echo Не найден UsbGuard.exe. Сначала запустите build.bat
    pause
    exit /b 1
)

echo Установка службы "USBDRIVE (OFF\ON)"...
"%~dp0UsbGuard.exe" --install
echo.
pause
