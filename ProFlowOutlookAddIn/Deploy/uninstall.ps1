# uninstall.ps1 — ProFlowOutlook'ni o'chiradi: policy qiymati, HKLM kalitlari, Program Files papkasi, sertifikat.
#   Agent bunga bog'liq emas: add-in o'chsa, agentga /outlook so'rovlari kelmay qoladi, xolos.
#   Foydalanuvchi ma'lumoti (%LOCALAPPDATA%\ProFlowOutlook) o'chirilmaydi (ProFlowSetup'dagi kabi).
# Ishga tushirish (admin PowerShell, shu papkada): powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 [-Force]
#   -Force: navbatda yuborilmagan xatlar bo'lsa ham o'chiradi (ular agentga hech qachon yetib bormaydi).

param(
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$id     = 'ProFlowOutlookAddIn'
$target = 'C:\Program Files\ProFlowOutlook'

# install.ps1 dagi bilan bir xil. Bu yerda: add-in'ning HKCU izlari qolmasin, keyingi o'rnatish toza boshlansin.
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

# Kirgan foydalanuvchi: policy uning registry qismida, navbat uning profilida.
$user = (Get-CimInstance Win32_ComputerSystem).UserName
if (-not $user) { throw "Kompyuterga hech kim kirmagan. Foydalanuvchi kirgach qayta ishga tushiring." }
$sid = ([Security.Principal.NTAccount]$user).Translate([Security.Principal.SecurityIdentifier]).Value

# 1. Navbat: agent o'chiq paytda bloklangan, hali yuborilmagan xatlar. Add-in o'chgach ularni hech kim yubormaydi.
$profileDir = (Get-CimInstance Win32_UserProfile -Filter "SID='$sid'").LocalPath
$queue      = Join-Path $profileDir 'AppData\Local\ProFlowOutlook\queue'
$queued     = @(Get-ChildItem $queue -File -ErrorAction SilentlyContinue).Count
if ($queued -gt 0 -and -not $Force) {
    throw "Navbatda $queued ta yuborilmagan xat bor ($queue). Agentni yoqib, Outlook'ni oching: add-in ularni yuboradi. Keyin qayta ishga tushiring (yoki -Force)."
}
Write-Host "Foydalanuvchi: $user   navbatda: $queued ta xat" -ForegroundColor Cyan

# 2. Policy: faqat bizning qiymat. AddinList kalitida boshqa add-in'larning qiymatlari ham bo'lishi mumkin.
$pol = "Registry::HKEY_USERS\$sid\Software\Policies\Microsoft\Office\16.0\Outlook\Resiliency\AddinList"
if (Get-ItemProperty $pol -Name $id -ErrorAction SilentlyContinue) { Remove-ItemProperty $pol -Name $id }

# Outlook eslab qolgan Inactive/Disabled holat va HKCU Addins kaliti (bo'lsa).
Clear-AddinUserState $sid $id

# 3. HKLM Addins kalitlari (64-bit va 32-bit Office).
foreach ($root in 'HKLM:\SOFTWARE', 'HKLM:\SOFTWARE\WOW6432Node') {
    $key = "$root\Microsoft\Office\Outlook\Addins\$id"
    if (Test-Path $key) { Remove-Item $key -Recurse }
}
Write-Host "Registry tozalandi." -ForegroundColor Green

# 4. Fayllar: o'rnatilgan papka va oldingi update urinishlaridan qolgan .new/.old.
foreach ($p in $target, "$target.new", "$target.old") {
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}
Write-Host "Fayllar o'chirildi: $target" -ForegroundColor Green

# 5. Sertifikat: paketdagi .cer thumbprint'i bo'yicha. Root'dan faqat self-signed bo'lsa (install.ps1 shunday qo'ygan).
#    CurrentUser\My dagi imzolash sertifikatiga tegilmaydi, chunki uni install.ps1 o'rnatmagan.
$cerFile = Get-ChildItem $PSScriptRoot -Filter *.cer | Select-Object -First 1
if ($cerFile) {
    $cert   = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cerFile.FullName
    $stores = @('TrustedPublisher')
    if ($cert.Subject -eq $cert.Issuer) { $stores += 'Root' }
    foreach ($s in $stores) {
        $c = "Cert:\LocalMachine\$s\$($cert.Thumbprint)"
        if (Test-Path $c) { Remove-Item $c }
    }
    Write-Host "Sertifikat olib tashlandi: $($cert.Subject) ($($stores -join ', '))" -ForegroundColor Green
}
else { Write-Host "Papkada .cer yo'q: sertifikat do'konlarda qoldi." -ForegroundColor Yellow }

Write-Host "ProFlowOutlook o'chirildi. Agent avvalgidek ishlayveradi." -ForegroundColor Green