@echo off
chcp 65001 >nul
title NetMeter Installer
rem ============================================================================
rem  NetMeter Installer: bitta fayl, hamma narsa avtomatik.
rem  1) kerakli dasturlarni (.NET SDK, Inno Setup) tayyorlaydi,
rem  2) dasturni yig'adi va o'rnatuvchini yaratadi (build-installer.ps1, o'zgarishsiz),
rem  3) tayyor NetMeter-Installer.exe ni o'zi ishga tushiradi: faqat administrator ruxsati (UAC) so'raladi.
rem ============================================================================
cd /d "%~dp0"

rem Ikonkali "Installer" yorlig'ini shu papkada yangilab qo'yamiz (keyingi safar ikonkadan ishga tushirish uchun)
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $s=(New-Object -ComObject WScript.Shell).CreateShortcut('%~dp0Installer.lnk'); $s.TargetPath='%~dp0Installer.cmd'; $s.WorkingDirectory='%~dp0'; $s.IconLocation='%~dp0installer\installer.ico'; $s.Description='NetMeter Installer'; $s.Save() } catch { }" >nul 2>&1

echo.
echo  NetMeter o'rnatilmoqda. Iltimos, kuting: birinchi marta bir necha daqiqa ketishi mumkin...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-installer.ps1"
if errorlevel 1 (
    echo.
    echo  XATO: o'rnatuvchi yaratilmadi. Yuqoridagi xabarni o'qing yoki skrinshotini yuboring.
    pause
    exit /b 1
)

if exist "%~dp0dist\NetMeter-Installer.exe" (
    start "" "%~dp0dist\NetMeter-Installer.exe"
    exit /b 0
)
echo.
echo  XATO: dist\NetMeter-Installer.exe topilmadi.
pause
exit /b 1
