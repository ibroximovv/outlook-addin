@echo off
rem Ikki marta bosish uchun. Argumentlar install.ps1 ga o'tadi: -ServerIp 1.2.3.4 yoki -Uninstall
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
