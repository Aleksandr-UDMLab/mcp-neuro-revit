$ErrorActionPreference = 'Stop'

function Assert-TestTrue {
    param(
        [bool]$Condition,
        [string]$Message
    )

    if (-not $Condition) {
        throw "Assertion failed: $Message"
    }
}

function Write-TestUtf8File {
    param(
        [string]$Path,
        [string]$Text
    )

    $encoding = New-Object System.Text.UTF8Encoding -ArgumentList @($false)
    [System.IO.File]::WriteAllText($Path, $Text, $encoding)
}

function Get-TestPropertyValue {
    param(
        $Object,
        [string]$Name
    )

    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) {
        throw "Missing property $Name"
    }

    return (,$property.Value)
}

function Assert-MergeFailsWithoutChange {
    param(
        [string]$Path,
        [string]$ExePath
    )

    $before = [System.IO.File]::ReadAllBytes($Path)
    $failed = $false
    try {
        Merge-McpJsonConfig -Path $Path -ExePath $ExePath
    }
    catch {
        $failed = $true
    }

    Assert-TestTrue $failed "Merge must fail for $Path"
    $after = [System.IO.File]::ReadAllBytes($Path)
    Assert-TestTrue (Test-McpJsonBytesEqual -Left $before -Right $after) "File must stay unchanged after failed merge: $Path"
}

$installPath = Join-Path $PSScriptRoot '..\install\install.ps1'
if (-not (Test-Path -LiteralPath $installPath -PathType Leaf)) {
    throw "install.ps1 not found: $installPath"
}

$tokens = $null
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installPath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors -and $parseErrors.Count -gt 0) {
    throw ('install.ps1 has parse errors: ' + (($parseErrors | ForEach-Object { $_.Message }) -join '; '))
}

$functionNames = @(
    'ConvertFrom-McpJsonStringLiteral',
    'ConvertTo-McpJsonStringLiteral',
    'Skip-McpJsonWhitespace',
    'Read-McpJsonStringToken',
    'Read-McpJsonNumberToken',
    'Read-McpJsonValue',
    'Read-McpJsonDocument',
    'Get-McpJsonObjectMember',
    'Set-McpJsonObjectMemberText',
    'Test-McpJsonBytesEqual',
    'ConvertFrom-McpJsonFileBytes',
    'Write-McpJsonFileAtomically',
    'Get-McpJsonMergeMutex',
    'Merge-McpJsonConfig',
    'Merge-CodexTomlConfig'
)

$definitions = foreach ($name in $functionNames) {
    $functionAst = $ast.Find({
        param($node)
        $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $true)
    if ($null -eq $functionAst) {
        throw "Function not found in install.ps1: $name"
    }

    $functionAst.Extent.Text
}

$testRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('InstallerMerge.Tests.' + [System.Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $testRoot | Out-Null

try {
    $extractedPath = Join-Path $testRoot 'extracted-functions.ps1'
    Write-TestUtf8File -Path $extractedPath -Text ($definitions -join ([Environment]::NewLine + [Environment]::NewLine))
    . $extractedPath
    $utf8 = New-Object System.Text.UTF8Encoding -ArgumentList @($false)

    $exe = 'C:\Program Files\Neuro Revit\Neuro.RevitMcp.Server.exe'
    $unicodeText = [System.Text.Encoding]::UTF8.GetString([byte[]]@(0xD0, 0x9F, 0xD1, 0x80, 0xD0, 0xB8, 0xD0, 0xB2, 0xD0, 0xB5, 0xD1, 0x82, 0x20, 0xF0, 0x9F, 0x98, 0x80))

    $preservePath = Join-Path $testRoot 'preserve.json'
    $initial = '{"unicode":"' + $unicodeText + '","emptyObject":{},"emptyArray":[],"boolValue":true,"nullValue":null,"nested":{"array":[false,null,{"keep":"yes"}]},"mcpServers":{"other":{"command":"other.exe","env":{"A":"B"}},"neuro-revit":{"command":"old.exe","args":["--keep"],"nested":{"empty":{}}}},"settings":{"deep":{"deeper":[{"keep":true}]}}}'
    Write-TestUtf8File -Path $preservePath -Text $initial

    Merge-McpJsonConfig -Path $preservePath -ExePath $exe
    $firstBytes = [System.IO.File]::ReadAllBytes($preservePath)
    $firstText = [System.Text.Encoding]::UTF8.GetString($firstBytes)
    $parsed = $firstText | ConvertFrom-Json

    $mcpServers = Get-TestPropertyValue -Object $parsed -Name 'mcpServers'
    $neuro = Get-TestPropertyValue -Object $mcpServers -Name 'neuro-revit'
    $other = Get-TestPropertyValue -Object $mcpServers -Name 'other'
    $argsValue = Get-TestPropertyValue -Object $neuro -Name 'args'
    $nested = Get-TestPropertyValue -Object $neuro -Name 'nested'
    $otherEnv = Get-TestPropertyValue -Object $other -Name 'env'

    Assert-TestTrue ((Get-TestPropertyValue -Object $neuro -Name 'command') -eq $exe) 'Target command must be updated.'
    Assert-TestTrue ((Get-TestPropertyValue -Object $other -Name 'command') -eq 'other.exe') 'Other MCP server must be preserved.'
    Assert-TestTrue ((Get-TestPropertyValue -Object $otherEnv -Name 'A') -eq 'B') 'Other MCP nested settings must be preserved.'
    Assert-TestTrue ($argsValue.Count -eq 1 -and $argsValue[0] -eq '--keep') 'Target server extra array must be preserved.'
    Assert-TestTrue ($null -ne (Get-TestPropertyValue -Object $nested -Name 'empty')) 'Target server nested object must be preserved.'
    Assert-TestTrue $firstText.Contains('"emptyObject":{}') 'Empty object JSON must be preserved.'
    Assert-TestTrue $firstText.Contains('"emptyArray":[]') 'Empty array JSON must be preserved.'
    Assert-TestTrue $firstText.Contains('"boolValue":true') 'Boolean JSON value must be preserved.'
    Assert-TestTrue $firstText.Contains('"nullValue":null') 'Null JSON value must be preserved.'
    Assert-TestTrue $firstText.Contains($unicodeText) 'Unicode JSON text must be preserved.'
    Assert-TestTrue $firstText.Contains('"other":{"command":"other.exe","env":{"A":"B"}}') 'Other MCP raw object must be preserved.'
    Assert-TestTrue $firstText.Contains('"settings":{"deep":{"deeper":[{"keep":true}]}}') 'Unrelated nested settings must be preserved.'
    Assert-TestTrue (-not ($firstBytes.Length -ge 3 -and $firstBytes[0] -eq 0xEF -and $firstBytes[1] -eq 0xBB -and $firstBytes[2] -eq 0xBF)) 'Output must not have a UTF-8 BOM.'

    Merge-McpJsonConfig -Path $preservePath -ExePath $exe
    $secondBytes = [System.IO.File]::ReadAllBytes($preservePath)
    Assert-TestTrue (Test-McpJsonBytesEqual -Left $firstBytes -Right $secondBytes) 'Repeated merge must be idempotent.'

    $insertPath = Join-Path $testRoot 'insert.json'
    $insertInitial = '{"settings":{"empty":{},"items":[true,false,null]},"mcpServers":{"other":{"command":"other.exe","extra":{"empty":[]}}}}'
    Write-TestUtf8File -Path $insertPath -Text $insertInitial
    Merge-McpJsonConfig -Path $insertPath -ExePath $exe
    $insertText = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($insertPath))
    $insertParsed = $insertText | ConvertFrom-Json
    $insertMcpServers = Get-TestPropertyValue -Object $insertParsed -Name 'mcpServers'
    $insertNeuro = Get-TestPropertyValue -Object $insertMcpServers -Name 'neuro-revit'
    Assert-TestTrue ((Get-TestPropertyValue -Object $insertNeuro -Name 'command') -eq $exe) 'Missing neuro-revit entry must be inserted.'
    Assert-TestTrue $insertText.Contains('"other":{"command":"other.exe","extra":{"empty":[]}}') 'Existing MCP server must be preserved during insertion.'
    Assert-TestTrue $insertText.Contains('"settings":{"empty":{},"items":[true,false,null]}') 'Unrelated root settings must be preserved during insertion.'

    $noMcpPath = Join-Path $testRoot 'no-mcp.json'
    Write-TestUtf8File -Path $noMcpPath -Text '{"root":{"keep":[{}]}}'
    Merge-McpJsonConfig -Path $noMcpPath -ExePath $exe
    $noMcpText = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($noMcpPath))
    $noMcpParsed = $noMcpText | ConvertFrom-Json
    $noMcpServers = Get-TestPropertyValue -Object $noMcpParsed -Name 'mcpServers'
    $noMcpNeuro = Get-TestPropertyValue -Object $noMcpServers -Name 'neuro-revit'
    Assert-TestTrue ((Get-TestPropertyValue -Object $noMcpNeuro -Name 'command') -eq $exe) 'Missing mcpServers object must be inserted.'
    Assert-TestTrue $noMcpText.Contains('"root":{"keep":[{}]}') 'Unrelated root object must be preserved when mcpServers is inserted.'

    $newPath = Join-Path $testRoot 'new.json'
    Merge-McpJsonConfig -Path $newPath -ExePath $exe
    $newBytes = [System.IO.File]::ReadAllBytes($newPath)
    $newParsed = [System.Text.Encoding]::UTF8.GetString($newBytes) | ConvertFrom-Json
    $newMcpServers = Get-TestPropertyValue -Object $newParsed -Name 'mcpServers'
    $newNeuro = Get-TestPropertyValue -Object $newMcpServers -Name 'neuro-revit'
    Assert-TestTrue ((Get-TestPropertyValue -Object $newNeuro -Name 'command') -eq $exe) 'New config must contain neuro-revit.'
    Assert-TestTrue (-not ($newBytes.Length -ge 3 -and $newBytes[0] -eq 0xEF -and $newBytes[1] -eq 0xBB -and $newBytes[2] -eq 0xBF)) 'New config must not have a UTF-8 BOM.'

    $failureCases = @(
        @{ Name = 'invalid.json'; Text = '{"mcpServers":{' },
        @{ Name = 'root-array.json'; Text = '[]' },
        @{ Name = 'bad-mcp.json'; Text = '{"mcpServers":[]}' },
        @{ Name = 'bad-target.json'; Text = '{"mcpServers":{"neuro-revit":"keep-me"}}' },
        @{ Name = 'duplicate.json'; Text = '{"mcpServers":{},"mcpServers":{}}' }
    )

    foreach ($case in $failureCases) {
        $casePath = Join-Path $testRoot $case.Name
        Write-TestUtf8File -Path $casePath -Text $case.Text
        Assert-MergeFailsWithoutChange -Path $casePath -ExePath $exe
    }

    $concurrentPath = Join-Path $testRoot 'concurrent.json'
    $concurrentInitial = '{"mcpServers":{}}'
    Write-TestUtf8File -Path $concurrentPath -Text $concurrentInitial
    $staleBytes = [System.Text.Encoding]::UTF8.GetBytes('{"stale":true}')
    $concurrentFailed = $false
    try {
        Write-McpJsonFileAtomically -Path $concurrentPath -Text '{"mcpServers":{"neuro-revit":{"command":"x"}}}' -OriginalBytes $staleBytes -OriginalExisted $true
    }
    catch {
        $concurrentFailed = $true
    }

    Assert-TestTrue $concurrentFailed 'Atomic writer must reject stale original bytes.'
    Assert-TestTrue ([System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($concurrentPath)) -eq $concurrentInitial) 'Atomic writer must leave a concurrently changed file untouched.'
    $leftovers = @(Get-ChildItem -LiteralPath $testRoot -Filter '*.tmp-*' -File -ErrorAction SilentlyContinue)
    Assert-TestTrue ($leftovers.Count -eq 0) 'Temporary atomic-write files must be cleaned up.'

    $tomlPath = Join-Path $testRoot 'codex-final-section.toml'
    $newline = [Environment]::NewLine
    $tomlInitial = "[mcp_servers.other]" + $newline + "command = 'other.exe'" + $newline + "[mcp_servers.neuro-revit]"
    Write-TestUtf8File -Path $tomlPath -Text $tomlInitial

    Merge-CodexTomlConfig -Path $tomlPath -ExePath $exe
    $tomlText = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($tomlPath))
    $expectedToml = "[mcp_servers.other]" + $newline + "command = 'other.exe'" + $newline + "[mcp_servers.neuro-revit]" + $newline + "command = '$exe'" + $newline
    $tomlHeaderCount = ([regex]::Matches($tomlText, [regex]::Escape('[mcp_servers.neuro-revit]'))).Count

    Assert-TestTrue ($tomlText -eq $expectedToml) 'Final TOML section must receive command without losing neighboring sections.'
    Assert-TestTrue ($tomlHeaderCount -eq 1) 'Final TOML section header must not be duplicated.'
    Assert-TestTrue $tomlText.Contains("[mcp_servers.other]" + $newline + "command = 'other.exe'") 'Neighboring TOML server must be preserved.'

    $tomlFirstBytes = [System.IO.File]::ReadAllBytes($tomlPath)
    Merge-CodexTomlConfig -Path $tomlPath -ExePath $exe
    $tomlSecondBytes = [System.IO.File]::ReadAllBytes($tomlPath)
    Assert-TestTrue (Test-McpJsonBytesEqual -Left $tomlFirstBytes -Right $tomlSecondBytes) 'Repeated TOML registration must be idempotent.'

    Write-Output 'InstallerMerge tests passed.'
}
finally {
    if (Test-Path -LiteralPath $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
