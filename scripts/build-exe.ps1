<#
.SYNOPSIS
  Costruisce Grail.App.exe (single-file, self-contained, win-x64) in Docker.
.EXAMPLE
  .\scripts\build-exe.ps1            # container Linux (Docker Desktop default)
  .\scripts\build-exe.ps1 -Mode Windows   # container Windows (WPF garantito)
  .\scripts\build-exe.ps1 -Mode Local     # senza Docker, dotnet publish locale
#>
[CmdletBinding()]
param(
    [ValidateSet('Linux', 'Windows', 'Local')]
    [string]$Mode = 'Linux',
    [string]$OutputDir = 'artifacts'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$out = Join-Path $root $OutputDir
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Path $out | Out-Null

if ($Mode -eq 'Local') {
    dotnet publish src/Grail.App/Grail.App.csproj -c Release -r win-x64 --self-contained true -o $out `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish fallito ($LASTEXITCODE)" }
} else {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw 'Docker non trovato. Installa Docker Desktop: https://www.docker.com/products/docker-desktop/ poi riapri PowerShell.'
    }
    docker info | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Docker non è avviato. Apri Docker Desktop, aspetta che dica "Engine running" e riprova.' }
    $dockerfile = if ($Mode -eq 'Windows') { 'Dockerfile.windows' } else { 'Dockerfile' }
    Write-Host "Build exe in container $Mode ($dockerfile)..." -ForegroundColor Cyan
    docker build --file $dockerfile --target export --output "type=local,dest=$out" .
    if ($LASTEXITCODE -ne 0) {
        if ($Mode -eq 'Linux') {
            throw 'Build Linux fallita (possibile limite WPF/XAML fuori Windows). Passa Docker Desktop a Windows containers e lancia: .\scripts\build-exe.ps1 -Mode Windows'
        }
        throw "docker build fallita ($LASTEXITCODE). Controlla che Docker Desktop sia in modalità Windows containers."
    }
}

$exe = Join-Path $out 'Grail.App.exe'
if (-not (Test-Path $exe)) { throw "Exe non trovato in $out" }
# Task 76: agent-desktop incluso accanto all'exe (occhi, nessuna installazione
# utente, nessun passo manuale: se manca nella cache lo scarichiamo ora).
# La cache sta in .grail-cache, fuori da artifacts che questo script svuota.
$agentDesktopSrc = Join-Path $root '.grail-cache\agent-desktop'
$agentDesktopDst = Join-Path $out 'agent-desktop'
if (-not (Test-Path (Join-Path $agentDesktopSrc 'agent-desktop.exe'))) {
    Write-Host 'agent-desktop assente: lo scarico (una tantum, SHA256 verificato)...' -ForegroundColor Cyan
    & (Join-Path $root 'scripts\fetch-agent-desktop.ps1')
}
if (Test-Path (Join-Path $agentDesktopSrc 'agent-desktop.exe')) {
    if (Test-Path $agentDesktopDst) { Remove-Item $agentDesktopDst -Recurse -Force }
    Copy-Item $agentDesktopSrc $agentDesktopDst -Recurse -Force
    Write-Host "agent-desktop incluso: $agentDesktopDst" -ForegroundColor Green
} else {
    Write-Warning 'agent-desktop non scaricato (rete?): gli occhi dichiareranno il componente assente. Rebuild con rete attiva.'
}
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
"$hash  Grail.App.exe" | Set-Content (Join-Path $out 'SHA256.txt') -Encoding ascii
$zip = Join-Path $out 'Grail-win-x64.zip'
$packageItems = @($exe, (Join-Path $out 'SHA256.txt'))
$helper = Join-Path $out 'Grail.ElevatedHelper.exe'
if (Test-Path $helper) { $packageItems += $helper }
$runtime = Join-Path $out 'runtime'
if (Test-Path $runtime) { $packageItems += $runtime }
if (Test-Path $agentDesktopDst) { $packageItems += $agentDesktopDst }
Compress-Archive -Path $packageItems -DestinationPath $zip -Force
Write-Host "Fatto: $exe" -ForegroundColor Green
Write-Host "SHA256: $hash"
Write-Host "Pacchetto da condividere: $zip"
