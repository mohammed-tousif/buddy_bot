@echo off
rem One-click install for Buddy. Downloads the ready-made app from the latest GitHub Release,
rem or builds it from this source folder if no release can be downloaded.
rem Options: Install-Buddy.cmd -FromSource   (always build locally)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\bootstrap-install.ps1" %*
echo.
pause
