# update.ps1 — o'rnatilgan ProFlowOutlook'ni shu papkadagi yangi versiyaga almashtiradi.
#   HKLM kaliti va policy o'zgarmaydi (yo'l o'sha). Fayllar .new/.old papkalar orqali almashtiriladi:
#   yangi nusxa to'liq tayyor bo'lmaguncha eski papkaga tegilmaydi, xato bo'lsa eskisi qaytariladi.
# Ishga tushirish (admin PowerShell, shu papkada): powershell -ExecutionPolicy Bypass -File .\update.ps1

$ErrorActionPreference = 'Stop'

$target = 'C:\Program Files\ProFlowOutlook'     # o'rnatilgan papka
$src    = Join-Path $PSScriptRoot 'files'       # yangi versiya fayllari (make-package yig'gan)

# 0. Tekshiruvlar (install.ps1 dagi bilan bir xil).
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Admin PowerShell'da ishga tushiring (Run as administrator)." }
if (-not [Environment]::Is64BitProcess) { throw "64-bit PowerShell'da ishga tushiring." }
if (Get-Process OUTLOOK -ErrorAction SilentlyContinue) { throw "Outlook'ni yoping va qayta ishga tushiring." }

# O'rnatilganmi: Program Files'da .vsto bo'lmasa, yangilanadigan narsa yo'q.
$installedVsto = Join-Path $target 'ProFlowOutlookAddIn.vsto'
if (-not (Test-Path $installedVsto)) { throw "ProFlowOutlook o'rnatilmagan. Avval install.ps1 ni ishga tushiring." }
[xml]$x = Get-Content $installedVsto
$oldVer = [version]$x.assembly.assemblyIdentity.version
Write-Host "O'rnatilgan versiya: $oldVer" -ForegroundColor Cyan

# 1. Yangi versiya (shu papkadagi files\ dan). Versiya oshmagan bo'lsa yangilamaymiz:
#    bir xil versiya — paket ehtimol allaqachon o'rnatilgan, kichik versiya — eskisiga qaytish (downgrade).
$newVsto = Join-Path $src 'ProFlowOutlookAddIn.vsto'
if (-not (Test-Path $newVsto)) { throw "files\ papkasida .vsto yo'q: $src" }
[xml]$y = Get-Content $newVsto
$newVer = [version]$y.assembly.assemblyIdentity.version
Write-Host "Yangi versiya       : $newVer" -ForegroundColor Cyan
if ($newVer -le $oldVer) { throw "Yangi versiya ($newVer) o'rnatilgandan ($oldVer) katta emas: yangilash kerak emas." }

# 2. Sertifikat (install.ps1 dagi bilan bir xil). Yangi versiya boshqa sertifikat bilan imzolangan bo'lishi
#    mumkin (masalan test -> production). U Outlook ochilishidan oldin ishonchli bo'lishi kerak.
$cerFile = Get-ChildItem $PSScriptRoot -Filter *.cer | Select-Object -First 1
if (-not $cerFile) { throw "Papkada .cer fayl yo'q: $PSScriptRoot" }
$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cerFile.FullName
Import-Certificate -FilePath $cerFile.FullName -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
if ($cert.Subject -eq $cert.Issuer) {
    Import-Certificate -FilePath $cerFile.FullName -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
}
Write-Host "Sertifikat: $($cert.Subject)  $($cert.Thumbprint)" -ForegroundColor Green

# 3. Almashtirish: files\ -> .new, eski papka -> .old, .new -> asosiy nom. Xato bo'lsa .old qaytariladi.
$new = "$target.new"
$old = "$target.old"
# Oldingi muvaffaqiyatsiz urinishdan qolgan papkalar.
foreach ($p in $new, $old) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }

# Yangi nusxa to'liq tayyorlanadi. Eski papkaga hali tegilmagan.
Copy-Item $src $new -Recurse

Rename-Item $target (Split-Path $old -Leaf)          # ProFlowOutlook -> ProFlowOutlook.old
try {
    Rename-Item $new (Split-Path $target -Leaf)      # ProFlowOutlook.new -> ProFlowOutlook
}
catch {
    Rename-Item $old (Split-Path $target -Leaf)      # qaytarish: eski versiya o'z joyiga
    throw "Almashtirib bo'lmadi, eski versiya ($oldVer) qaytarildi: $_"
}

# .old endi kerak emas. O'chmasa (fayl band bo'lsa) ham yangilash bajarilgan, keyingi safar tozalanadi.
Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Yangilandi: $oldVer -> $newVer. Outlook'ni oching." -ForegroundColor Green