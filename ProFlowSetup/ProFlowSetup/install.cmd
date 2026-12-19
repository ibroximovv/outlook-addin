@echo off
rem install.ps1 ni ishga tushiradi (ikki marta bosish uchun). Argumentlar o'tkaziladi: install.cmd -ServerIp 1.2.3.4  yoki  install.cmd -Uninstall
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
