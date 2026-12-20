<#
.SYNOPSIS
  Scarica agent-desktop (Vercel Labs, Apache-2.0) da GitHub Releases e lo
  prepara in .grail-cache\agent-desktop\agent-desktop.exe (cache fuori da
  artifacts, che build-exe.ps1 svuota), da includere nel pacchetto Grail
  accanto a Grail.App.exe. La build Windows lo lancia da sola se manca;
  l'utente finale non installa niente: niente account, niente Node/npm,
  niente setup al primo avvio.
.NOTES
  Il binario upstream e' NON firmato: SmartScreen puo' avvisare e Smart App
  Control su Windows 11 pulito puo' bloccarlo (nessun metodo di download lo
  evita). Grail dichiara l'errore e non ripiega su immagini.
  Verifica: SHA256 contro checksums.txt della release, se presente.
.EXAMPLE
  .\scripts\fetch-agent-desktop.ps1
  .\scripts\fetch-agent-desktop.ps1 -Version 1.4.1 -Arch arm64
#>
[CmdletBinding()]
param(
    [string]$Version = '1.4.1',
    [ValidateSet('x64', 'arm64')]
    [string]$Arch = 'x64',
    [string]$OutputDir = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root '.grail-cache\agent-desktop'
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$headers = @{ 'User-Agent' = 'Grail-build'; 'Accept' = 'application/vnd.github+json' }
$release = Invoke-RestMethod -Headers $headers `
    -Uri "https://api.github.com/repos/vercel-labs/agent-desktop/releases/tags/v$Version"

$archPattern = if ($Arch -eq 'x64') { 'x64|x86_64|amd64' } else { 'arm64|aarch64' }
# Asset CLI Windows upstream: agent-desktop-v<ver>-x86_64-pc-windows-msvc.tar.gz
# (lo zip esiste solo per la variante ffi, che non usiamo). Accetta entrambi.
$asset = $release.assets | Where-Object {
    $_.name -match '(?i)windows' -and $_.name -match "(?i)($archPattern)" -and
    $_.name -match '(?i)(\.zip|\.tar\.gz)$' -and $_.name -notmatch '(?i)ffi'
} | Select-Object -First 1
if (-not $asset) {
    throw "Nessun archivio Windows $Arch nella release v$Version di vercel-labs/agent-desktop. Asset: $($release.assets.name -join ', ')"
}

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "agent-desktop-$Version-$Arch"
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$archive = Join-Path $tmp $asset.name
Write-Host "Scarico $($asset.name) (v$Version)..." -ForegroundColor Cyan
Invoke-WebRequest -Headers $headers -Uri $asset.browser_download_url -OutFile $archive

$checksums = $release.assets | Where-Object { $_.name -eq 'checksums.txt' } | Select-Object -First 1
if ($checksums) {
    $sumsPath = Join-Path $tmp 'checksums.txt'
    Invoke-WebRequest -Headers $headers -Uri $checksums.browser_download_url -OutFile $sumsPath
    $expected = (Get-Content $sumsPath | Where-Object { $_ -match [regex]::Escape($asset.name) } |
        Select-Object -First 1) -split '\s+' | Select-Object -First 1
    $actual = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not $expected -or $expected.ToLowerInvariant() -ne $actual) {
        throw "SHA256 non corrisponde per $($asset.name): atteso $expected, ottenuto $actual"
    }
    Write-Host "SHA256 verificato: $actual" -ForegroundColor Green
} else {
    Write-Warning 'checksums.txt non presente nella release: verifica SHA256 saltata.'
}

if ($asset.name -match '(?i)\.tar\.gz$') {
    # tar.exe (bsdtar) e' incluso in Windows 10 1803+/11: niente dipendenze.
    $tar = Get-Command tar.exe -ErrorAction SilentlyContinue
    if (-not $tar) { throw 'tar.exe non trovato: impossibile estrarre il .tar.gz di agent-desktop.' }
    & $tar.Source -xzf $archive -C $tmp
    if ($LASTEXITCODE -ne 0) { throw "Estrazione tar.gz fallita (exit $LASTEXITCODE) per $($asset.name)" }
} else {
    Expand-Archive -Path $archive -DestinationPath $tmp -Force
}
$exe = Get-ChildItem $tmp -Recurse -Filter '*.exe' |
    Where-Object { $_.Name -match '(?i)agent-desktop' } | Select-Object -First 1
if (-not $exe) { throw "agent-desktop.exe non trovato in $($asset.name)" }
# Tieni insieme i file dell'archivio upstream (exe + eventuali dll/dati accanto).
Get-ChildItem $exe.DirectoryName -File | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $OutputDir $_.Name) -Force
}
if ($exe.Name -ne 'agent-desktop.exe') {
    Copy-Item $exe.FullName (Join-Path $OutputDir 'agent-desktop.exe') -Force
}
$license = Get-ChildItem $tmp -Recurse -Filter 'LICENSE*' | Select-Object -First 1
if ($license) { Copy-Item $license.FullName (Join-Path $OutputDir 'LICENSE-agent-desktop.txt') -Force }
"agent-desktop v$Version ($Arch) - vercel-labs/agent-desktop - Apache-2.0 - binario non firmato" |
    Set-Content (Join-Path $OutputDir 'VERSION.txt') -Encoding ascii
Write-Host "Pronto: $(Join-Path $OutputDir 'agent-desktop.exe')" -ForegroundColor Green
Write-Warning 'Binario non firmato: Smart App Control su Windows 11 pulito puo'' bloccarlo; Grail lo dichiarera'' senza ripiegare su immagini.'
