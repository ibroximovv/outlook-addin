# ProFlowMock installerini o'rnatish/o'chirish (sinov uchun yordamchi skript).
# O'zi administrator huquqini so'raydi (UAC), shuning uchun terminalni "Run as administrator" qilish shart emas.
#
# Ishlatish (odatda install.cmd ni ikki marta bosish yetadi):
#   install.ps1                          -> o'rnatadi (SERVERIP: registry'dagi yoki default)
#   install.ps1 -ServerIp 192.168.100.21 -> server manzilini beradi
#   install.ps1 -Uninstall               -> o'chiradi
param(
    [string]$ServerIp,
    [switch]$Uninstall
)

# Administrator emasmiz — o'zimizni shu argumentlar bilan administrator sifatida qayta ishga tushiramiz.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($ServerIp)  { $argList += @('-ServerIp', $ServerIp) }
    if ($Uninstall) { $argList += '-Uninstall' }
    Start-Process powershell -Verb RunAs -ArgumentList $argList
    return
}

$msi = Join-Path $PSScriptRoot 'bin\x64\Debug\en-US\ProFlowMockSetup.msi'
$log = Join-Path $env:USERPROFILE 'Desktop\proflow-msi.log'

if ($Uninstall) {
    # ProductCode har build'da o'zgaradi, shuning uchun o'rnatilgan mahsulotni registry'dan nomi bilan topamiz.
    $p = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -eq 'ProFlowMock'
    if (-not $p) { Write-Host "ProFlowMock o'rnatilmagan." -ForegroundColor Yellow; Read-Host "Enter bosing"; return }
    Write-Host "O'chirilmoqda: $($p.DisplayName) $($p.DisplayVersion)"
    $msiArgs = @('/x', $p.PSChildName, '/passive', '/l*v', "`"$log`"")
}
else {
    if (-not (Test-Path $msi)) { Write-Host "MSI topilmadi: $msi (avval dotnet build qiling)" -ForegroundColor Red; Read-Host "Enter bosing"; return }
    Write-Host "O'rnatilmoqda: $msi"
    # /passive: progress oynasi bor, lekin savol bermaydi ("Files in use" dialogi chiqmaydi) —
    # servis ServiceControl orqali to'xtaydi va agent u bilan birga yopiladi.
    $msiArgs = @('/i', "`"$msi`"", '/passive', '/l*v', "`"$log`"")
    if ($ServerIp) { $msiArgs += "SERVERIP=$ServerIp" }
}

$proc = Start-Process msiexec -ArgumentList $msiArgs -Wait -PassThru
Write-Host "msiexec exit code: $($proc.ExitCode)  (0 = muvaffaqiyat, 3010 = qayta yoqish kerak)  Log: $log"

# Natijani ko'rsatamiz.
Write-Host "`n== Servis"
sc.exe query ProFlowSvc | Select-String 'STATE'
Read-Host "`nYopish uchun Enter bosing"
