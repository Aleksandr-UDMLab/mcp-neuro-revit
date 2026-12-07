[CmdletBinding()]
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..')
$stage = Join-Path $repo 'dist\stage\Neuro.RevitMcp'
$zip = Join-Path $repo 'dist\Neuro.RevitMcp-win-x64.zip'

if (-not $SkipBuild) {
    foreach ($suffix in 20..27) {
        dotnet build (Join-Path $repo 'src\Neuro.RevitMcp.Addin\Neuro.RevitMcp.Addin.csproj') -c "Release.R$suffix" -p:DeployAddin=false --nologo
        if ($LASTEXITCODE -ne 0) {
            throw "Release.R$suffix failed."
        }
    }

    dotnet publish (Join-Path $repo 'src\Neuro.RevitMcp.Server\Neuro.RevitMcp.Server.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $repo 'dist\server-publish') --nologo
    if ($LASTEXITCODE -ne 0) {
        throw 'Server publish failed.'
    }
}

if (Test-Path -LiteralPath $stage) {
    Remove-Item -LiteralPath $stage -Recurse -Force
}

New-Item -ItemType Directory -Force -Path (Join-Path $stage 'server') | Out-Null
Copy-Item -Path (Join-Path $repo 'dist\server-publish\*') -Destination (Join-Path $stage 'server') -Recurse -Force
Get-ChildItem -Path (Join-Path $stage 'server') -Recurse -Filter '*.pdb' | Remove-Item -Force

foreach ($year in 2020..2027) {
    $suffix = $year - 2000
    $publish = Join-Path $repo "src\Neuro.RevitMcp.Addin\bin\Release.R$suffix\publish"
    $manifest = Join-Path $publish 'Neuro.RevitMcp.addin'
    if (-not (Test-Path -LiteralPath $manifest)) {
        throw "Missing publish output for Revit $year."
    }

    $destination = Join-Path $stage "Addins\$year"
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    Copy-Item -Path (Join-Path $publish '*') -Destination $destination -Recurse -Force
    Get-ChildItem -Path $destination -Recurse -Filter '*.pdb' | Remove-Item -Force
}

Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $stage 'LICENSE')
Copy-Item -LiteralPath (Join-Path $repo 'NOTICE') -Destination (Join-Path $stage 'NOTICE')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.ps1') -Destination (Join-Path $stage 'install.ps1')

if (Test-Path -LiteralPath $zip) {
    Remove-Item -LiteralPath $zip -Force
}

Compress-Archive -Path $stage -DestinationPath $zip
Write-Output $zip
