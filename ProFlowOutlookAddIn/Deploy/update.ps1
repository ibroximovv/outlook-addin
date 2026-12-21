# update.ps1 — o'rnatilgan ProFlowOutlook'ni shu papkadagi yangi versiyaga almashtiradi.
#   HKLM kaliti va policy o'zgarmaydi (yo'l o'sha). Fayllar .new/.old papkalar orqali almashtiriladi:
#   yangi nusxa to'liq tayyor bo'lmaguncha eski papkaga tegilmaydi, xato bo'lsa eskisi qaytariladi.
# Ishga tushirish (admin PowerShell, shu papkada): powershell -ExecutionPolicy Bypass -File .\update.ps1

$ErrorActionPreference = 'Stop'

$target = 'C:\Program Files\ProFlowOutlook'     # o'rnatilgan papka
$src    = Join-Path $PSScriptRoot 'files'       # yangi versiya fayllari (make-package yig'gan)
$id     = 'ProFlowOutlookAddIn'

# install.ps1 dagi bilan bir xil: avvalgi muvaffaqiyatsiz yuklanishdan qolgan Inactive/Disabled izlarni tozalaydi.
function Clear-AddinUserState([string]$Sid, [string]$Id) {
    $office = "Registry::HKEY_USERS\$Sid\Software\Microsoft\Office"
    $userKey = "$office\Outlook\Addins\$Id"
    if (Test-Path $userKey) { Remove-Item $userKey -Recurse; Write-Host "  HKCU Addins\$Id o'chirildi" }
    foreach ($list in 'DisabledItems', 'CrashingAddinList') {
        $k = "$office\16.0\Outlook\Resiliency\$list"
        if (-not (Test-Path $k)) { continue }
        $item = Get-Item $k
        foreach ($name in $item.GetValueNames()) {
            if (-not $name) { continue }
            $data = $item.GetValue($name)
            $text = if ($data -is [byte[]]) { [Text.Encoding]::Unicode.GetString($data) } else { "$data" }
            if ("$name $text" -match [regex]::Escape($Id)) {
                Remove-ItemProperty $k -Name $name
                Write-Host "  Resiliency\$list\$name o'chirildi"
            }
        }
    }
}

# 0. Tekshiruvlar (install.ps1 dagi bilan bir xil).
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw "Admin PowerShell'da ishga tushiring (Run as administrator)." }
if (-not [Environment]::Is64BitProcess) { throw "64-bit PowerShell'da ishga tushiring." }
if (Get-Process OUTLOOK -ErrorAction SilentlyContinue) { throw "Outlook'ni yoping va qayta ishga tushiring." }

# Kirgan foydalanuvchi: 4-bosqichdagi Inactive/Disabled holat uning registry qismida (HKEY_USERS\<SID>).
$user = (Get-CimInstance Win32_ComputerSystem).UserName
if (-not $user) { throw "Kompyuterga hech kim kirmagan. Foydalanuvchi kirgach qayta ishga tushiring." }
$sid = ([Security.Principal.NTAccount]$user).Translate([Security.Principal.SecurityIdentifier]).Value

# Paket zip'dan ochilgan bo'lsa, hamma faylda "internetdan kelgan" belgisi (Zone.Identifier) bor.
# Avval paketning o'zidan olib tashlaymiz, shunda .new nusxaga belgi umuman o'tmaydi.
Get-ChildItem $PSScriptRoot -File -Recurse | Unblock-File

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
# Ikkinchi himoya (install.ps1 dagi kabi): belgi baribir o'tgan bo'lsa, nusxadan ham olib tashlaymiz.
# VSTO belgili .vsto/.dll'ni "administrator has listed ... as untrusted" deb yuklamaydi.
Get-ChildItem $new -File -Recurse | Unblock-File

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

# 4. Eski versiya bloklangan fayllar bilan o'rnatilgan bo'lsa, Outlook uni Inactive/Disabled qilib qo'ygan bo'ladi.
#    Yangi fayllar to'g'ri bo'lsa ham bu holat qoladi, shuning uchun tozalaymiz.
Clear-AddinUserState $sid $id
Write-Host "Outlook'dagi eski Inactive/Disabled holat tozalandi." -ForegroundColor Green
Write-Host "Yangilandi: $oldVer -> $newVer. Outlook'ni oching." -ForegroundColor Green