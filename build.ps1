# Agentni CLI bilan build qilish. Outlook add-in (net462 VSTO) bu yerda build qilinmaydi —
# uni Visual Studio'da (Office/SharePoint workload bilan) build qiling.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$projects = @(
    'ProFlowSvc\ProFlowSvc\ProFlowSvc.csproj',
    'ProFlow\ProFlow\ProFlow.csproj'
)
foreach ($p in $projects) {
    Write-Host "== $p" -ForegroundColor Cyan
    dotnet build (Join-Path $root $p) -c Debug -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Build xatosi: $p" }
}
Write-Host "Tayyor. Agent exe'lari: $root\dist-debug\" -ForegroundColor Green
