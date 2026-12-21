# make-package.ps1 — ProFlowOutlook o'rnatish papkasini yig'adi:
#   Release build -> HKCU dasturchi kalitini tozalash -> dist-release\ProFlowOutlook-<versiya>\
# Ishga tushirish (oddiy PowerShell): powershell -ExecutionPolicy Bypass -File .\make-package.ps1

param(
    # Test sertifikatining ochiq qismi. Production'da haqiqiy sertifikatning .cer fayli beriladi.
    [string]$CerPath = 'C:\Dev\ProFlowOutlookCert\ProFlowOutlookTest.cer'
)

# Birinchi xatoda to'xtash (aks holda PowerShell xatodan keyin ham davom etadi).
$ErrorActionPreference = 'Stop'

# Yo'llar skript turgan papkaga ($PSScriptRoot) nisbatan yozilgan.
$proj    = (Resolve-Path (Join-Path $PSScriptRoot '..\ProFlowOutlookAddIn\ProFlowOutlookAddIn.csproj')).Path
$msbuild = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe'

# Versiya bitta joyda: Properties\AssemblyInfo.cs dagi AssemblyVersion.
# .vsto va .dll.manifest versiyasi ApplicationVersion'dan olinadi (berilmasa doim 1.0.0.0),
# shuning uchun uni build'ga shu qiymat bilan beramiz va uchala versiya bir xil bo'ladi.
$asmInfo = Join-Path (Split-Path $proj) 'Properties\AssemblyInfo.cs'
$m = Select-String -Path $asmInfo -Pattern 'AssemblyVersion\("([\d\.]+)"\)' | Select-Object -First 1
if (-not $m) { throw "AssemblyVersion topilmadi: $asmInfo" }
$ver = $m.Matches[0].Groups[1].Value
Write-Host "Versiya: $ver" -ForegroundColor Cyan

# 1. Release build. MSBuild manifestlarni csproj'dagi sertifikat bilan imzolaydi.
#    Rebuild = Clean + Build: eski fayllar qolib ketmasligi uchun.
Write-Host "== Release build" -ForegroundColor Cyan
& $msbuild $proj /t:Rebuild /p:Configuration=Release /p:ApplicationVersion=$ver /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw "Build xatosi (exit code $LASTEXITCODE)" }

# 2. Build add-in'ni HKCU'ga (bin\Release) ro'yxatdan o'tkazib qo'yadi.
#    HKCU HKLM'dagi o'rnatilgan nusxadan ustun turadi, shuning uchun uni o'chiramiz.
Remove-Item 'HKCU:\Software\Microsoft\Office\Outlook\Addins\ProFlowOutlookAddIn' -ErrorAction SilentlyContinue
Write-Host "HKCU dasturchi kaliti tozalandi." -ForegroundColor Green

# 3. Tekshiruv: imzolangan .vsto ichidagi versiya AssemblyVersion bilan bir xilmi.
$rel = Join-Path (Split-Path $proj) 'bin\Release'
[xml]$vsto = Get-Content (Join-Path $rel 'ProFlowOutlookAddIn.vsto')
if ($vsto.assembly.assemblyIdentity.version -ne $ver) { throw ".vsto versiyasi $ver emas" }
Write-Host ".vsto versiyasi: $ver" -ForegroundColor Green

# 4. Papkani yig'ish: dist-release\ProFlowOutlook-<versiya>\
$out = Join-Path $PSScriptRoot "..\..\dist-release\ProFlowOutlook-$ver"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }   # shu versiyaning eski yig'ilgan nusxasi
New-Item -ItemType Directory (Join-Path $out 'files') | Out-Null

# Add-in fayllari. .pdb (debug) va .xml (IntelliSense) o'rnatishga kerak emas.
Get-ChildItem $rel -File | Where-Object { $_.Extension -notin '.pdb', '.xml' } |
    Copy-Item -Destination (Join-Path $out 'files')

# Sertifikatning ochiq qismi. install.ps1 uni ishonchli qiladi.
Copy-Item $CerPath $out

# Deploy\ dagi boshqa skriptlar (install/update/uninstall). Hozircha yo'q, keyin qo'shiladi.
Get-ChildItem $PSScriptRoot -Filter *.ps1 | Where-Object Name -ne 'make-package.ps1' |
    Copy-Item -Destination $out

Write-Host "Tayyor: $((Resolve-Path $out).Path)" -ForegroundColor Green