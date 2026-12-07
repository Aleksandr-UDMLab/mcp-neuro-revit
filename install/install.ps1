[CmdletBinding()]
param(
    [int[]]$Years,
    [switch]$RegisterCursor,
    [string]$ServerDir,
    [string]$AddinsRoot,
    [string]$CursorConfig
)

$ErrorActionPreference = 'Stop'

$bundleRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$serverSource = Join-Path $bundleRoot 'server'
$addinsSource = Join-Path $bundleRoot 'Addins'
$exeName = 'Neuro.RevitMcp.Server.exe'
$exeSource = Join-Path $serverSource $exeName

if (-not (Test-Path -LiteralPath $exeSource)) {
    throw "The archive has no $exeName next to install.ps1."
}

if (-not $ServerDir) {
    $ServerDir = Join-Path $env:LOCALAPPDATA 'Neuro\RevitMcp\server'
}

if (-not $AddinsRoot) {
    $AddinsRoot = Join-Path $env:APPDATA 'Autodesk\Revit\Addins'
}

if (-not $CursorConfig) {
    $CursorConfig = Join-Path $env:USERPROFILE '.cursor\mcp.json'
}

$defaultAddins = [System.IO.Path]::GetFullPath((Join-Path $env:APPDATA 'Autodesk\Revit\Addins'))
$targetAddins = [System.IO.Path]::GetFullPath($AddinsRoot)
if ($targetAddins.TrimEnd('\') -eq $defaultAddins.TrimEnd('\')) {
    $running = @(Get-Process -Name 'Revit' -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        throw 'Revit is running. Close Revit and run install.ps1 again.'
    }
}

if ($Years) {
    $selected = @($Years)
}
else {
    $selected = @()
    foreach ($year in 2020..2027) {
        $revit = Join-Path $env:ProgramFiles "Autodesk\Revit $year\Revit.exe"
        $payload = Join-Path $addinsSource "$year"
        if ((Test-Path -LiteralPath $revit) -and (Test-Path -LiteralPath $payload)) {
            $selected += $year
        }
    }
}

New-Item -ItemType Directory -Force -Path $ServerDir | Out-Null
Copy-Item -Path (Join-Path $serverSource '*') -Destination $ServerDir -Recurse -Force
$exe = Join-Path $ServerDir $exeName

$installed = @()
foreach ($year in $selected) {
    $payload = Join-Path $addinsSource "$year"
    if (-not (Test-Path -LiteralPath $payload)) {
        throw "The archive has no add-in for Revit $year."
    }

    $destination = Join-Path $AddinsRoot "$year"
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    Copy-Item -Path (Join-Path $payload '*') -Destination $destination -Recurse -Force
    $installed += $year
}

$fragmentPath = Join-Path (Split-Path -Parent $ServerDir) 'mcp.json'
$fragment = [ordered]@{
    mcpServers = [ordered]@{
        'neuro-revit' = [ordered]@{
            command = $exe
        }
    }
}
$utf8 = New-Object System.Text.UTF8Encoding $false
[System.IO.File]::WriteAllText($fragmentPath, (($fragment | ConvertTo-Json -Depth 6) + [Environment]::NewLine), $utf8)

if ($RegisterCursor) {
    $configDirectory = Split-Path -Parent $CursorConfig
    if (-not (Test-Path -LiteralPath $configDirectory)) {
        New-Item -ItemType Directory -Force -Path $configDirectory | Out-Null
    }

    $servers = [ordered]@{}
    if (Test-Path -LiteralPath $CursorConfig) {
        $raw = [System.IO.File]::ReadAllText($CursorConfig)
        if (-not [string]::IsNullOrWhiteSpace($raw)) {
            try {
                $parsed = $raw | ConvertFrom-Json
            }
            catch {
                throw "Cannot read $CursorConfig. The file is unchanged."
            }

            if ($parsed.mcpServers) {
                foreach ($property in $parsed.mcpServers.PSObject.Properties) {
                    $servers[$property.Name] = $property.Value
                }
            }
        }
    }

    $servers['neuro-revit'] = [pscustomobject]@{ command = $exe }
    $merged = [pscustomobject]@{ mcpServers = [pscustomobject]$servers }
    [System.IO.File]::WriteAllText($CursorConfig, (($merged | ConvertTo-Json -Depth 8) + [Environment]::NewLine), $utf8)
}

if ($installed.Count -eq 0) {
    Write-Output 'No installed Revit matched an add-in in this archive.'
}
else {
    Write-Output ('Add-in copied for Revit ' + ($installed -join ', ') + '.')
}

Write-Output "Server: $exe"
Write-Output "MCP entry: $fragmentPath"
if ($RegisterCursor) {
    Write-Output "Cursor config: $CursorConfig"
}
