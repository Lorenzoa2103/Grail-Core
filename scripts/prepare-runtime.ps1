<#
.SYNOPSIS
    Prepara la cartella runtime\ per la build exe finale di Grail (n8n, Playwright MCP, Ollama, RustDesk).
.DESCRIPTION
    Esegue installazioni ufficiali senza shell libere in Grail e lascia all'utente finale solo API key e scelte personali.
#>
param(
    [string]$OutputRuntimeDir = (Join-Path $PSScriptRoot "..\artifacts\runtime"),
    [switch]$IncludeN8n,
    [switch]$IncludePlaywrightMcp
)

$ErrorActionPreference = "Stop"
$OutputRuntimeDir = [System.IO.Path]::GetFullPath($OutputRuntimeDir)
New-Item -ItemType Directory -Force -Path $OutputRuntimeDir | Out-Null

if (-not ($IncludeN8n -or $IncludePlaywrightMcp)) {
    $IncludeN8n = $true
    $IncludePlaywrightMcp = $true
}

if ($IncludePlaywrightMcp) {
    $pwDir = Join-Path $OutputRuntimeDir "playwright-mcp"
    New-Item -ItemType Directory -Force -Path $pwDir | Out-Null
    Write-Host "[1/2] Staging @playwright/mcp in $pwDir ..."
    & npm install --prefix $pwDir --no-audit --no-fund @playwright/mcp@latest
}

if ($IncludeN8n) {
    $n8nDir = Join-Path $OutputRuntimeDir "n8n"
    New-Item -ItemType Directory -Force -Path $n8nDir | Out-Null
    Write-Host "[2/2] Staging n8n in $n8nDir ..."
    & npm install --prefix $n8nDir --no-audit --no-fund n8n@latest
}

Write-Host "Runtime staging completato in $OutputRuntimeDir."
Write-Host "Nota: Ollama, RustDesk e Tailscale restano gestiti tramite installer/winget ufficiali in Impostazioni -> Dipendenze."
