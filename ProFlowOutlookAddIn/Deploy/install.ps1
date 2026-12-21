# install.ps1 — ProFlowOutlook Outlook add-in'ini butun kompyuterga o'rnatadi.
#   Real: real mahsulotda add-in agent MSI'si ichida ham bo'lishi mumkin (build-msi.ps1 -IncludeOutlook).
#   Mock: alohida mahsulot. VSTO: imzolangan .vsto + HKLM\...\Addins + |vstolocal, skript bilan.
# Ishga tushirish (admin PowerShell, shu papkada): powershell -ExecutionPolicy Bypass -File .\install.ps1

$ErrorActionPreference = 'Stop'

$id     = 'ProFlowOutlookAddIn'                 # ProgID: Addins kaliti va policy qiymatining nomi
$target = 'C:\Program Files\ProFlowOutlook'     # o'rnatish papkasi
$src    = Join-Path $PSScriptRoot 'files'       # add-in fayllari (make-package yig'gan)

# 0. Tekshiruvlar.
# Admin: HKLM, Program Files va LocalMachine sertifikat do'konlariga faqat admin yozadi.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Admin PowerShell'da ishga tushiring (Run as administrator)." }

# 64-bit: 32-bit PowerShell'da HKLM:\SOFTWARE jimgina WOW6432Node ga yo'naltiriladi.
if (-not [Environment]::Is64BitProcess) { throw "64-bit PowerShell'da ishga tushiring." }

# Outlook ochiq bo'lsa, Program Files'dagi dll band bo'ladi.
if (Get-Process OUTLOOK -ErrorAction SilentlyContinue) { throw "Outlook'ni yoping va qayta ishga tushiring." }

# Kirgan foydalanuvchi: 4-bosqichdagi policy shu foydalanuvchining registry qismida (HKEY_USERS\<SID>).
$user = (Get-CimInstance Win32_ComputerSystem).UserName      # masalan DESKTOP-RI6G4TG\ilyos
if (-not $user) { throw "Kompyuterga hech kim kirmagan. Foydalanuvchi kirgach qayta ishga tushiring." }
$sid = ([Security.Principal.NTAccount]$user).Translate([Security.Principal.SecurityIdentifier]).Value

Write-Host "Tekshiruvlar o'tdi." -ForegroundColor Green

# 1. Sertifikat. VSTO imzolangan manifestga so'roqsiz ishonishi uchun nashriyotchi TrustedPublisher'da bo'lishi kerak.
#    Self-signed sertifikat o'zining ildizi, shuning uchun uni Root'ga ham qo'yamiz. CA bergan sertifikatda bu kerak emas.
$cerFile = Get-ChildItem $PSScriptRoot -Filter *.cer | Select-Object -First 1
if (-not $cerFile) { throw "Papkada .cer fayl yo'q: $PSScriptRoot" }
$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cerFile.FullName

Import-Certificate -FilePath $cerFile.FullName -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
if ($cert.Subject -eq $cert.Issuer) {
    Import-Certificate -FilePath $cerFile.FullName -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
}
Write-Host "Sertifikat: $($cert.Subject)  $($cert.Thumbprint)" -ForegroundColor Green

# 2. Fayllar -> C:\Program Files\ProFlowOutlook. Eski papka bo'lsa, toza nusxa bilan almashtiriladi.
#    Ruxsatlarga tegilmaydi: Program Files'dan meros (Users: o'qish/ishga tushirish, yozish yo'q).
if (-not (Test-Path (Join-Path $src 'ProFlowOutlookAddIn.vsto'))) { throw "files\ papkasida .vsto yo'q: $src" }
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
New-Item -ItemType Directory $target | Out-Null
Copy-Item (Join-Path $src '*') $target
# Paket zip'dan ochilgan bo'lsa, fayllarda "internetdan kelgan" belgisi (Zone.Identifier) bor va u nusxaga ham o'tadi.
# VSTO belgili .vsto/.dll'ni "untrusted" deb yuklamaydi. Faqat o'z fayllarimizdan belgini olib tashlaymiz.
Get-ChildItem $target -File | Unblock-File
Write-Host "Fayllar: $target ($((Get-ChildItem $target -File).Count) ta)" -ForegroundColor Green

# 3. HKLM Addins kaliti: Outlook add-in'ni hamma foydalanuvchilar uchun shu yerdan topadi.
#    64-bit Office: SOFTWARE\..., 32-bit Office: SOFTWARE\WOW6432Node\... (Microsoft ikkalasini tavsiya qiladi).
#    |vstolocal: VSTO add-in'ni ClickOnce keshiga ko'chirmasdan, aynan shu papkadan yuklaydi.
#    New-Item -Force mavjud kalitni tozalab qayta yaratadi: o'z kalitimiz uchun bu ma'qul.
$manifest = 'file:///' + ($target -replace '\\', '/') + '/ProFlowOutlookAddIn.vsto|vstolocal'
foreach ($root in 'HKLM:\SOFTWARE', 'HKLM:\SOFTWARE\WOW6432Node') {
    $key = "$root\Microsoft\Office\Outlook\Addins\$id"
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key -Name FriendlyName -Value 'ProFlowOutlook'
    Set-ItemProperty $key -Name Description  -Value 'ProFlow DLP: yuborilayotgan xatlarni tekshiradi'
    Set-ItemProperty $key -Name LoadBehavior -Value 3 -Type DWord
    Set-ItemProperty $key -Name Manifest     -Value $manifest
}
Write-Host "Registry: $manifest" -ForegroundColor Green

# 4. Policy: AddinList = "1" (doim yoqilgan). Foydalanuvchi add-in'ni o'chira yoki disable qila olmaydi,
#    Outlook ham uni "sekin" yoki "xato" deb o'zi o'chirmaydi.
#    Policy foydalanuvchi bo'yicha (HKCU). Skript boshqa admin hisobidan ishlasa, HKCU o'sha admin'niki bo'ladi.
#    Shuning uchun kompyuterga KIRGAN foydalanuvchining registry qismiga (HKEY_USERS\<SID>) yozamiz.
#    $user va $sid yuqorida (0.1) aniqlangan.
$pol = "Registry::HKEY_USERS\$sid\Software\Policies\Microsoft\Office\16.0\Outlook\Resiliency\AddinList"

# AddinList'da boshqa add-in'larning qiymatlari ham bo'lishi mumkin: -Force bilan qayta yaratmaymiz.
if (-not (Test-Path $pol)) { New-Item $pol -Force | Out-Null }
Set-ItemProperty $pol -Name $id -Value '1'                     # REG_SZ "1" (6-bosqichda shu turi ishladi)
Write-Host "Policy: $user  AddinList\$id = 1" -ForegroundColor Green

Write-Host "O'rnatish tugadi. Outlook'ni oching." -ForegroundColor Green
