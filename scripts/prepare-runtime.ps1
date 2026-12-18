<#
.SYNOPSIS
    Prepara la cartella runtime\ per la build exe finale di Grail (n8n, Playwright MCP, openWakeWord, Ollama, RustDesk).
.DESCRIPTION
    Esegue installazioni ufficiali senza shell libere in Grail e lascia all'utente finale solo API key e scelte personali.
#>
param(
    [string]$OutputRuntimeDir = (Join-Path $PSScriptRoot "..\src\Grail.App\bin\Release\net10.0-windows10.0.19041.0\runtime"),
    [switch]$IncludeN8n,
    [switch]$IncludePlaywrightMcp,
    [switch]$IncludeOpenWakeWord
)

$ErrorActionPreference = "Stop"
$OutputRuntimeDir = [System.IO.Path]::GetFullPath($OutputRuntimeDir)
New-Item -ItemType Directory -Force -Path $OutputRuntimeDir | Out-Null

if (-not ($IncludeN8n -or $IncludePlaywrightMcp -or $IncludeOpenWakeWord)) {
    $IncludeN8n = $true
    $IncludePlaywrightMcp = $true
    $IncludeOpenWakeWord = $true
}

if ($IncludePlaywrightMcp) {
    $pwDir = Join-Path $OutputRuntimeDir "playwright-mcp"
    New-Item -ItemType Directory -Force -Path $pwDir | Out-Null
    Write-Host "[1/3] Staging @playwright/mcp in $pwDir ..."
    & npm install --prefix $pwDir --no-audit --no-fund @playwright/mcp@latest
}

if ($IncludeN8n) {
    $n8nDir = Join-Path $OutputRuntimeDir "n8n"
    New-Item -ItemType Directory -Force -Path $n8nDir | Out-Null
    Write-Host "[2/3] Staging n8n in $n8nDir ..."
    & npm install --prefix $n8nDir --no-audit --no-fund n8n@latest
}

if ($IncludeOpenWakeWord) {
    $owwDir = Join-Path $OutputRuntimeDir "openwakeword\.venv"
    Write-Host "[3/3] Staging openWakeWord in $owwDir ..."
    & python -m venv $owwDir
    & (Join-Path $owwDir "Scripts\python.exe") -m pip install --no-cache-dir openwakeword numpy
}

Write-Host "Runtime staging completato in $OutputRuntimeDir."
Write-Host "Nota: Ollama, RustDesk e Tailscale restano gestiti tramite installer/winget ufficiali in Impostazioni -> Dipendenze."
