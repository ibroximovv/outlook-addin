# install.ps1 — ProFlowOutlook Outlook add-in'ini butun kompyuterga o'rnatadi.
#   Real: real mahsulotda add-in agent MSI'si ichida ham bo'lishi mumkin (build-msi.ps1 -IncludeOutlook).
#   Mock: alohida mahsulot. VSTO: imzolangan .vsto + HKLM\...\Addins + |vstolocal, skript bilan.
# Ishga tushirish (admin PowerShell, shu papkada): powershell -ExecutionPolicy Bypass -File .\install.ps1

$ErrorActionPreference = 'Stop'

$id     = 'ProFlowOutlookAddIn'                 # ProgID: Addins kaliti va policy qiymatining nomi
$target = 'C:\Program Files\ProFlowOutlook'     # o'rnatish papkasi
$src    = Join-Path $PSScriptRoot 'files'       # add-in fayllari (make-package yig'gan)

# Kirgan foydalanuvchida add-in'ning avvalgi muvaffaqiyatsiz yuklanishidan qolgan izlarni tozalaydi.
# Outlook add-in'ni yuklay olmasa (masalan fayllar "internetdan kelgan" deb bloklangan bo'lsa), uni
# Inactive/Disabled qilib foydalanuvchi registry'sida eslab qoladi. Fayllar tuzatilgach ham bu holat qoladi
# va add-in'ni COM Add-ins oynasidan qo'lda yoqish kerak bo'ladi. Faqat o'z izlarimizga tegamiz.
# (update.ps1 va uninstall.ps1 da ham xuddi shu funksiya bor.)
function Clear-AddinUserState([string]$Sid, [string]$Id) {
    $office = "Registry::HKEY_USERS\$Sid\Software\Microsoft\Office"

    # 1) HKCU Addins kaliti (VS build qoldig'i yoki LoadBehavior=2): HKLM'dagi kalitdan ustun turadi.
    $userKey = "$office\Outlook\Addins\$Id"
    if (Test-Path $userKey) { Remove-Item $userKey -Recurse; Write-Host "  HKCU Addins\$Id o'chirildi" }

    # 2) Resiliency ro'yxatlari: Outlook o'chirib qo'ygan (DisabledItems) yoki qulagan (CrashingAddinList) add-in'lar.
    #    Qiymat nomlari tasodifiy, add-in nomi/yo'li ma'lumot ichida (DisabledItems'da UTF-16 binary).
    #    Boshqa add-in'larning qiymatlariga tegmaslik uchun faqat bizning Id'ni eslatganlarini o'chiramiz.
    foreach ($list in 'DisabledItems', 'CrashingAddinList') {
        $k = "$office\16.0\Outlook\Resiliency\$list"
        if (-not (Test-Path $k)) { continue }
        $item = Get-Item $k
        foreach ($name in $item.GetValueNames()) {
            if (-not $name) { continue }                       # (Default) qiymat
            $data = $item.GetValue($name)
            $text = if ($data -is [byte[]]) { [Text.Encoding]::Unicode.GetString($data) } else { "$data" }
            if ("$name $text" -match [regex]::Escape($Id)) {
                Remove-ItemProperty $k -Name $name
                Write-Host "  Resiliency\$list\$name o'chirildi"
            }
        }
    }
}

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

# Paket zip'dan ochilgan bo'lsa, undagi hamma faylda "internetdan kelgan" belgisi (Zone.Identifier) bor.
# Avval paketning o'zidan (files\, .cer, skriptlar) olib tashlaymiz: nusxalarga belgi umuman o'tmaydi.
Get-ChildItem $PSScriptRoot -File -Recurse | Unblock-File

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
Copy-Item (Join-Path $src '*') $target -Recurse
# Ikkinchi himoya: belgi baribir o'tgan bo'lsa (masalan paket boshqa joydan nusxalangan), nusxadan ham olib tashlaymiz.
# VSTO belgili .vsto/.dll'ni "untrusted" deb yuklamaydi. Faqat o'z fayllarimizdan belgini olib tashlaymiz.
Get-ChildItem $target -File -Recurse | Unblock-File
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

# 5. Avvalgi urinishdan qolgan Inactive/Disabled holat (masalan bloklangan fayllar bilan o'rnatilgan bo'lsa).
#    Shu bilan install.ps1 ni qayta ishga tushirish "repair" vazifasini ham bajaradi.
Clear-AddinUserState $sid $id
Write-Host "Outlook'dagi eski Inactive/Disabled holat tozalandi." -ForegroundColor Green

Write-Host "O'rnatish tugadi. Outlook'ni oching." -ForegroundColor Green
