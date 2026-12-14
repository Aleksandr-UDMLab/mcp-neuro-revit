[CmdletBinding()]
param(
    [int[]]$Years,
    [switch]$RegisterCursor,
    [switch]$RegisterDevin,
    [switch]$RegisterCodex,
    [switch]$RegisterAll,
    [string]$ServerDir,
    [string]$AddinsRoot,
    [string]$CursorConfig,
    [string]$DevinConfig,
    [string]$CodexConfig,
    [ValidateSet('Full', 'Viewer')]
    [string]$LaunchMode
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

if (-not $DevinConfig) {
    $DevinConfig = Join-Path $env:APPDATA 'devin\mcp_config.json'
}

if (-not $CodexConfig) {
    $CodexConfig = Join-Path $env:USERPROFILE '.codex\config.toml'
}

if ($RegisterAll) {
    $RegisterCursor = $true
    $RegisterDevin = $true
    $RegisterCodex = $true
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

$settingsDir = Split-Path -Parent $ServerDir
$fragmentPath = Join-Path $settingsDir 'mcp.json'
$launchPath = Join-Path $settingsDir 'launch.json'
$utf8 = New-Object System.Text.UTF8Encoding $false
$viewer = $false
$launchChoice = 'kept'

if ($PSBoundParameters.ContainsKey('LaunchMode')) {
    $viewer = $LaunchMode -eq 'Viewer'
    $launchChoice = 'set'
}
elseif (Test-Path -LiteralPath $launchPath) {
    $launchChoice = 'kept'
}
else {
    $interactive = $false
    try {
        $interactive = [Environment]::UserInteractive -and -not [Console]::IsInputRedirected
    }
    catch {
        $interactive = $false
    }

    if (-not $interactive) {
        throw 'Pass -LaunchMode Full or -LaunchMode Viewer. The script asks for this once and saves the answer.'
    }

    while ($true) {
        $answer = Read-Host 'This is asked once. Full Revit needs a license. Viewer does not. Enter Full or Viewer [Full]'
        if ([string]::IsNullOrWhiteSpace($answer)) {
            $answer = 'Full'
        }

        $normalized = $answer.Trim().ToLowerInvariant()
        if ($normalized -eq 'full' -or $normalized -eq 'viewer') {
            $viewer = $normalized -eq 'viewer'
            $launchChoice = 'set'
            break
        }

        Write-Output 'Enter Full or Viewer.'
    }
}

if ($launchChoice -eq 'set') {
    New-Item -ItemType Directory -Force -Path $settingsDir | Out-Null
    $launchFile = [ordered]@{ viewer = [bool]$viewer }
    [System.IO.File]::WriteAllText($launchPath, (($launchFile | ConvertTo-Json) + [Environment]::NewLine), $utf8)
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

$fragment = [ordered]@{
    mcpServers = [ordered]@{
        'neuro-revit' = [ordered]@{
            command = $exe
        }
    }
}
[System.IO.File]::WriteAllText($fragmentPath, (($fragment | ConvertTo-Json -Depth 6) + [Environment]::NewLine), $utf8)

function ConvertFrom-McpJsonStringLiteral {
    param([string]$Literal)

    if ($Literal.Length -lt 2 -or $Literal[0] -ne [char]34 -or $Literal[$Literal.Length - 1] -ne [char]34) {
        throw 'Invalid JSON string literal.'
    }

    $builder = New-Object System.Text.StringBuilder
    for ($i = 1; $i -lt ($Literal.Length - 1); $i++) {
        $ch = $Literal[$i]
        if ($ch -ne [char]92) {
            [void]$builder.Append($ch)
            continue
        }

        $i++
        if ($i -ge ($Literal.Length - 1)) {
            throw 'Invalid JSON string escape.'
        }

        $escape = $Literal[$i]
        if ($escape -eq [char]34 -or $escape -eq [char]92 -or $escape -eq '/') {
            [void]$builder.Append($escape)
        }
        elseif ($escape -eq 'b') {
            [void]$builder.Append([char]8)
        }
        elseif ($escape -eq 'f') {
            [void]$builder.Append([char]12)
        }
        elseif ($escape -eq 'n') {
            [void]$builder.Append([char]10)
        }
        elseif ($escape -eq 'r') {
            [void]$builder.Append([char]13)
        }
        elseif ($escape -eq 't') {
            [void]$builder.Append([char]9)
        }
        elseif ($escape -eq 'u') {
            if (($i + 5) -gt ($Literal.Length - 1)) {
                throw 'Invalid JSON Unicode escape.'
            }

            $hex = $Literal.Substring($i + 1, 4)
            if ($hex -notmatch '^[0-9A-Fa-f]{4}$') {
                throw 'Invalid JSON Unicode escape.'
            }

            [void]$builder.Append([char]([System.Convert]::ToInt32($hex, 16)))
            $i += 4
        }
        else {
            throw 'Invalid JSON string escape.'
        }
    }

    return $builder.ToString()
}

function ConvertTo-McpJsonStringLiteral {
    param([string]$Value)

    if ($null -eq $Value) {
        throw 'JSON string value cannot be null.'
    }

    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append([char]34)
    foreach ($ch in $Value.ToCharArray()) {
        $code = [int]$ch
        if ($ch -eq [char]34 -or $ch -eq [char]92) {
            [void]$builder.Append([char]92)
            [void]$builder.Append($ch)
        }
        elseif ($code -eq 8) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('b')
        }
        elseif ($code -eq 9) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('t')
        }
        elseif ($code -eq 10) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('n')
        }
        elseif ($code -eq 12) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('f')
        }
        elseif ($code -eq 13) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('r')
        }
        elseif ($code -lt 32) {
            [void]$builder.Append([char]92)
            [void]$builder.Append('u' + $code.ToString('x4'))
        }
        else {
            [void]$builder.Append($ch)
        }
    }

    [void]$builder.Append([char]34)
    return $builder.ToString()
}

function Skip-McpJsonWhitespace {
    param($State)

    while ($State.Position -lt $State.Length) {
        $ch = $State.Text[$State.Position]
        if ($ch -ne ' ' -and $ch -ne "`t" -and $ch -ne "`r" -and $ch -ne "`n") {
            return
        }

        $State.Position += 1
    }
}

function Read-McpJsonStringToken {
    param($State)

    if ($State.Position -ge $State.Length -or $State.Text[$State.Position] -ne [char]34) {
        throw "Expected JSON string at offset $($State.Position)."
    }

    $State.Position += 1
    while ($State.Position -lt $State.Length) {
        $ch = $State.Text[$State.Position]
        if ($ch -eq [char]34) {
            $State.Position += 1
            return
        }

        if ($ch -eq [char]92) {
            $State.Position += 1
            if ($State.Position -ge $State.Length) {
                throw 'Unterminated JSON string escape.'
            }

            $escape = $State.Text[$State.Position]
            if ($escape -eq [char]34 -or $escape -eq [char]92 -or $escape -eq '/' -or $escape -eq 'b' -or $escape -eq 'f' -or $escape -eq 'n' -or $escape -eq 'r' -or $escape -eq 't') {
                $State.Position += 1
            }
            elseif ($escape -eq 'u') {
                if (($State.Position + 4) -ge $State.Length) {
                    throw 'Invalid JSON Unicode escape.'
                }

                for ($i = $State.Position + 1; $i -le ($State.Position + 4); $i++) {
                    $digit = [int]$State.Text[$i]
                    $isHex = (($digit -ge 48 -and $digit -le 57) -or ($digit -ge 65 -and $digit -le 70) -or ($digit -ge 97 -and $digit -le 102))
                    if (-not $isHex) {
                        throw 'Invalid JSON Unicode escape.'
                    }
                }

                $State.Position += 5
            }
            else {
                throw 'Invalid JSON string escape.'
            }
        }
        elseif ([int]$ch -lt 32) {
            throw 'Unescaped control character in JSON string.'
        }
        else {
            $State.Position += 1
        }
    }

    throw 'Unterminated JSON string.'
}

function Read-McpJsonNumberToken {
    param($State)

    if ($State.Text[$State.Position] -eq '-') {
        $State.Position += 1
        if ($State.Position -ge $State.Length) {
            throw 'Invalid JSON number.'
        }
    }

    if ($State.Text[$State.Position] -eq '0') {
        $State.Position += 1
        if ($State.Position -lt $State.Length -and $State.Text[$State.Position] -ge '0' -and $State.Text[$State.Position] -le '9') {
            throw 'Invalid JSON number with leading zero.'
        }
    }
    elseif ($State.Text[$State.Position] -ge '1' -and $State.Text[$State.Position] -le '9') {
        $State.Position += 1
        while ($State.Position -lt $State.Length -and $State.Text[$State.Position] -ge '0' -and $State.Text[$State.Position] -le '9') {
            $State.Position += 1
        }
    }
    else {
        throw 'Invalid JSON number.'
    }

    if ($State.Position -lt $State.Length -and $State.Text[$State.Position] -eq '.') {
        $State.Position += 1
        if ($State.Position -ge $State.Length -or $State.Text[$State.Position] -lt '0' -or $State.Text[$State.Position] -gt '9') {
            throw 'Invalid JSON number fraction.'
        }

        while ($State.Position -lt $State.Length -and $State.Text[$State.Position] -ge '0' -and $State.Text[$State.Position] -le '9') {
            $State.Position += 1
        }
    }

    if ($State.Position -lt $State.Length -and ($State.Text[$State.Position] -eq 'e' -or $State.Text[$State.Position] -eq 'E')) {
        $State.Position += 1
        if ($State.Position -lt $State.Length -and ($State.Text[$State.Position] -eq '+' -or $State.Text[$State.Position] -eq '-')) {
            $State.Position += 1
        }

        if ($State.Position -ge $State.Length -or $State.Text[$State.Position] -lt '0' -or $State.Text[$State.Position] -gt '9') {
            throw 'Invalid JSON number exponent.'
        }

        while ($State.Position -lt $State.Length -and $State.Text[$State.Position] -ge '0' -and $State.Text[$State.Position] -le '9') {
            $State.Position += 1
        }
    }
}

function Read-McpJsonValue {
    param(
        $State,
        [int]$Depth
    )

    if ($Depth -gt 256) {
        throw "JSON nesting deeper than 256 levels is unsupported at offset $($State.Position)."
    }

    Skip-McpJsonWhitespace -State $State
    if ($State.Position -ge $State.Length) {
        throw 'Expected JSON value at end of input.'
    }

    $start = $State.Position
    $ch = $State.Text[$State.Position]
    if ($ch -eq '{') {
        $State.Position += 1
        Skip-McpJsonWhitespace -State $State
        $collectMembers = $Depth -le 2
        $members = New-Object System.Collections.ArrayList
        $seen = New-Object 'System.Collections.Generic.Dictionary[string,bool]'

        if ($State.Position -lt $State.Length -and $State.Text[$State.Position] -eq '}') {
            $State.Position += 1
            $memberArray = $null
            if ($collectMembers) {
                $memberArray = $members.ToArray()
            }

            return [pscustomobject]@{ Type = 'object'; Start = $start; End = $State.Position; Members = $memberArray }
        }

        while ($true) {
            if ($State.Position -ge $State.Length) {
                throw 'Unterminated JSON object.'
            }

            if ($State.Text[$State.Position] -ne [char]34) {
                throw "Expected JSON object key at offset $($State.Position)."
            }

            $nameStart = $State.Position
            Read-McpJsonStringToken -State $State
            $nameEnd = $State.Position
            $name = ConvertFrom-McpJsonStringLiteral -Literal $State.Text.Substring($nameStart, $nameEnd - $nameStart)
            if ($seen.ContainsKey($name)) {
                throw "Duplicate JSON object key '$name'."
            }

            [void]$seen.Add($name, $true)
            Skip-McpJsonWhitespace -State $State
            if ($State.Position -ge $State.Length -or $State.Text[$State.Position] -ne ':') {
                throw "Expected ':' after JSON object key at offset $($State.Position)."
            }

            $State.Position += 1
            $value = Read-McpJsonValue -State $State -Depth ($Depth + 1)
            if ($collectMembers) {
                [void]$members.Add([pscustomobject]@{
                    Name = $name
                    NameStart = $nameStart
                    NameEnd = $nameEnd
                    ValueStart = $value.Start
                    ValueEnd = $value.End
                    Value = $value
                })
            }

            Skip-McpJsonWhitespace -State $State
            if ($State.Position -ge $State.Length) {
                throw 'Unterminated JSON object.'
            }

            if ($State.Text[$State.Position] -eq ',') {
                $State.Position += 1
                Skip-McpJsonWhitespace -State $State
                continue
            }

            if ($State.Text[$State.Position] -eq '}') {
                $State.Position += 1
                $memberArray = $null
                if ($collectMembers) {
                    $memberArray = $members.ToArray()
                }

                return [pscustomobject]@{ Type = 'object'; Start = $start; End = $State.Position; Members = $memberArray }
            }

            throw "Expected ',' or '}' in JSON object at offset $($State.Position)."
        }
    }
    elseif ($ch -eq '[') {
        $State.Position += 1
        Skip-McpJsonWhitespace -State $State
        if ($State.Position -lt $State.Length -and $State.Text[$State.Position] -eq ']') {
            $State.Position += 1
            return [pscustomobject]@{ Type = 'array'; Start = $start; End = $State.Position; Members = $null }
        }

        while ($true) {
            $item = Read-McpJsonValue -State $State -Depth ($Depth + 1)
            Skip-McpJsonWhitespace -State $State
            if ($State.Position -ge $State.Length) {
                throw 'Unterminated JSON array.'
            }

            if ($State.Text[$State.Position] -eq ',') {
                $State.Position += 1
                continue
            }

            if ($State.Text[$State.Position] -eq ']') {
                $State.Position += 1
                return [pscustomobject]@{ Type = 'array'; Start = $start; End = $State.Position; Members = $null }
            }

            throw "Expected ',' or ']' in JSON array at offset $($State.Position)."
        }
    }
    elseif ($ch -eq [char]34) {
        Read-McpJsonStringToken -State $State
        return [pscustomobject]@{ Type = 'string'; Start = $start; End = $State.Position; Members = $null }
    }
    elseif ($ch -eq 't') {
        if (($State.Position + 4) -gt $State.Length -or $State.Text.Substring($State.Position, 4) -ne 'true') {
            throw "Invalid JSON literal at offset $($State.Position)."
        }

        $State.Position += 4
        return [pscustomobject]@{ Type = 'boolean'; Start = $start; End = $State.Position; Members = $null }
    }
    elseif ($ch -eq 'f') {
        if (($State.Position + 5) -gt $State.Length -or $State.Text.Substring($State.Position, 5) -ne 'false') {
            throw "Invalid JSON literal at offset $($State.Position)."
        }

        $State.Position += 5
        return [pscustomobject]@{ Type = 'boolean'; Start = $start; End = $State.Position; Members = $null }
    }
    elseif ($ch -eq 'n') {
        if (($State.Position + 4) -gt $State.Length -or $State.Text.Substring($State.Position, 4) -ne 'null') {
            throw "Invalid JSON literal at offset $($State.Position)."
        }

        $State.Position += 4
        return [pscustomobject]@{ Type = 'null'; Start = $start; End = $State.Position; Members = $null }
    }
    elseif ($ch -eq '-' -or ($ch -ge '0' -and $ch -le '9')) {
        Read-McpJsonNumberToken -State $State
        return [pscustomobject]@{ Type = 'number'; Start = $start; End = $State.Position; Members = $null }
    }

    throw "Unexpected JSON character at offset $($State.Position)."
}

function Read-McpJsonDocument {
    param([string]$Text)

    $state = [pscustomobject]@{
        Text = $Text
        Length = $Text.Length
        Position = 0
    }
    $root = Read-McpJsonValue -State $state -Depth 0
    Skip-McpJsonWhitespace -State $state
    if ($state.Position -ne $state.Length) {
        throw "Unexpected data after JSON document at offset $($state.Position)."
    }

    return $root
}

function Get-McpJsonObjectMember {
    param(
        $ObjectNode,
        [string]$Name
    )

    foreach ($member in @($ObjectNode.Members)) {
        if ([string]::Equals($member.Name, $Name, [System.StringComparison]::Ordinal)) {
            return $member
        }
    }

    return $null
}

function Set-McpJsonObjectMemberText {
    param(
        [string]$Text,
        $ObjectNode,
        [string]$MemberName,
        [string]$MemberValueJson
    )

    if ($ObjectNode.Type -ne 'object') {
        throw 'Internal JSON merge error: expected an object node.'
    }

    $member = Get-McpJsonObjectMember -ObjectNode $ObjectNode -Name $MemberName
    if ($null -ne $member) {
        return $Text.Substring($ObjectNode.Start, $member.ValueStart - $ObjectNode.Start) + $MemberValueJson + $Text.Substring($member.ValueEnd, $ObjectNode.End - $member.ValueEnd)
    }

    $memberCount = 0
    if ($null -ne $ObjectNode.Members) {
        $memberCount = @($ObjectNode.Members).Count
    }

    $insertion = (ConvertTo-McpJsonStringLiteral -Value $MemberName) + ':' + $MemberValueJson
    if ($memberCount -gt 0) {
        $insertion = ',' + $insertion
    }

    $closeIndex = $ObjectNode.End - 1
    return $Text.Substring($ObjectNode.Start, $closeIndex - $ObjectNode.Start) + $insertion + $Text.Substring($closeIndex, $ObjectNode.End - $closeIndex)
}

function Test-McpJsonBytesEqual {
    param(
        [byte[]]$Left,
        [byte[]]$Right
    )

    if ($null -eq $Left -or $null -eq $Right) {
        return ($null -eq $Left -and $null -eq $Right)
    }

    if ($Left.Length -ne $Right.Length) {
        return $false
    }

    for ($i = 0; $i -lt $Left.Length; $i++) {
        if ($Left[$i] -ne $Right[$i]) {
            return $false
        }
    }

    return $true
}

function ConvertFrom-McpJsonFileBytes {
    param([byte[]]$Bytes)

    $offset = 0
    if ($Bytes.Length -ge 3 -and $Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB -and $Bytes[2] -eq 0xBF) {
        $offset = 3
    }

    $encoding = New-Object System.Text.UTF8Encoding -ArgumentList @($false, $true)
    try {
        $text = $encoding.GetString($Bytes, $offset, $Bytes.Length - $offset)
    }
    catch {
        throw 'The JSON config is not valid UTF-8.'
    }

    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) {
        $text = $text.Substring(1)
    }

    return $text
}

function Write-McpJsonFileAtomically {
    param(
        [string]$Path,
        [string]$Text,
        [byte[]]$OriginalBytes,
        [bool]$OriginalExisted
    )

    $directory = Split-Path -Parent $Path
    $fileName = Split-Path -Leaf $Path
    $temporaryPath = Join-Path $directory ($fileName + '.tmp-' + [System.Guid]::NewGuid().ToString('N'))
    $encoding = New-Object System.Text.UTF8Encoding -ArgumentList @($false)

    try {
        [System.IO.File]::WriteAllText($temporaryPath, $Text, $encoding)
        if ($OriginalExisted) {
            if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
                throw "The config changed while it was being merged. The original file was not overwritten: $Path"
            }

            $currentBytes = [System.IO.File]::ReadAllBytes($Path)
            if (-not (Test-McpJsonBytesEqual -Left $currentBytes -Right $OriginalBytes)) {
                throw "The config changed while it was being merged. The original file was not overwritten: $Path"
            }

            try {
                [System.IO.File]::Replace($temporaryPath, $Path, [NullString]::Value)
            }
            catch {
                throw "Could not atomically replace $Path. The original file is unchanged. $($_.Exception.Message)"
            }
        }
        else {
            if (Test-Path -LiteralPath $Path) {
                throw "The config was created while it was being merged. The existing file was not overwritten: $Path"
            }

            [System.IO.File]::Move($temporaryPath, $Path)
        }
    }
    finally {
        if (Test-Path -LiteralPath $temporaryPath -PathType Leaf) {
            Remove-Item -LiteralPath $temporaryPath -Force -ErrorAction SilentlyContinue
        }
    }
}

function Get-McpJsonMergeMutex {
    param([string]$Path)

    $fullPath = [System.IO.Path]::GetFullPath($Path).ToLowerInvariant()
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha256.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($fullPath))
    }
    finally {
        $sha256.Dispose()
    }

    $hash = [System.BitConverter]::ToString($hashBytes).Replace('-', '')
    return New-Object System.Threading.Mutex -ArgumentList @($false, ('Local\NeuroRevitMcpJsonMerge-' + $hash))
}

function Merge-McpJsonConfig {
    param(
        [string]$Path,
        [string]$ExePath
    )

    $configDirectory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $configDirectory)) {
        New-Item -ItemType Directory -Force -Path $configDirectory | Out-Null
    }

    $mutex = Get-McpJsonMergeMutex -Path $Path
    $mutexHeld = $false
    try {
        try {
            [void]$mutex.WaitOne()
        }
        catch [System.Threading.AbandonedMutexException] {
        }
        $mutexHeld = $true

        $existed = Test-Path -LiteralPath $Path -PathType Leaf
        $originalBytes = $null
        $commandJson = ConvertTo-McpJsonStringLiteral -Value $ExePath
        if (-not $existed) {
            if (Test-Path -LiteralPath $Path) {
                throw "The config path exists but is not a file. The file is unchanged: $Path"
            }

            $serverJson = '{"command":' + $commandJson + '}'
            $mcpJson = '{"neuro-revit":' + $serverJson + '}'
            $newText = '{"mcpServers":' + $mcpJson + '}' + [Environment]::NewLine
        }
        else {
            try {
                $originalBytes = [System.IO.File]::ReadAllBytes($Path)
                $raw = ConvertFrom-McpJsonFileBytes -Bytes $originalBytes
                $root = Read-McpJsonDocument -Text $raw
            }
            catch {
                throw "Cannot read or parse $Path as supported UTF-8 JSON. The file is unchanged. $($_.Exception.Message)"
            }

            if ($root.Type -ne 'object') {
                throw "The root of $Path is not a JSON object. The file is unchanged."
            }

            $mcpMember = Get-McpJsonObjectMember -ObjectNode $root -Name 'mcpServers'
            if ($null -eq $mcpMember) {
                $serverJson = '{"command":' + $commandJson + '}'
                $mcpJson = '{"neuro-revit":' + $serverJson + '}'
            }
            else {
                $mcpNode = $mcpMember.Value
                if ($mcpNode.Type -ne 'object') {
                    throw "The mcpServers value in $Path is not a JSON object. The file is unchanged."
                }

                $serverMember = Get-McpJsonObjectMember -ObjectNode $mcpNode -Name 'neuro-revit'
                if ($null -eq $serverMember) {
                    $serverJson = '{"command":' + $commandJson + '}'
                }
                else {
                    $serverNode = $serverMember.Value
                    if ($serverNode.Type -ne 'object') {
                        throw "The neuro-revit value in $Path is not a JSON object; replacing it could lose data. The file is unchanged."
                    }

                    $serverJson = Set-McpJsonObjectMemberText -Text $raw -ObjectNode $serverNode -MemberName 'command' -MemberValueJson $commandJson
                }

                $mcpJson = Set-McpJsonObjectMemberText -Text $raw -ObjectNode $mcpNode -MemberName 'neuro-revit' -MemberValueJson $serverJson
            }

            $rootJson = Set-McpJsonObjectMemberText -Text $raw -ObjectNode $root -MemberName 'mcpServers' -MemberValueJson $mcpJson
            $newText = $raw.Substring(0, $root.Start) + $rootJson + $raw.Substring($root.End)
        }

        Write-McpJsonFileAtomically -Path $Path -Text $newText -OriginalBytes $originalBytes -OriginalExisted $existed
    }
    finally {
        if ($mutexHeld) {
            $mutex.ReleaseMutex()
        }

        $mutex.Dispose()
    }
}

function Merge-CodexTomlConfig {
    param(
        [string]$Path,
        [string]$ExePath
    )

    # [ai-assisted] TOML правим построчно: PowerShell не знает TOML, а секция сервера — один заголовок и одна строка command
    $configDirectory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $configDirectory)) {
        New-Item -ItemType Directory -Force -Path $configDirectory | Out-Null
    }

    $header = '[mcp_servers.neuro-revit]'
    $commandLine = "command = '$ExePath'"
    $lines = @()
    if (Test-Path -LiteralPath $Path) {
        $lines = @([System.IO.File]::ReadAllLines($Path))
    }

    $headerIndex = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Trim() -eq $header) {
            $headerIndex = $i
            break
        }
    }

    if ($headerIndex -lt 0) {
        $addition = @()
        if ($lines.Count -gt 0 -and $lines[$lines.Count - 1].Trim().Length -gt 0) {
            $addition += ''
        }

        $addition += $header
        $addition += $commandLine
        $lines += $addition
    }
    else {
        $sectionEnd = $lines.Count
        for ($i = $headerIndex + 1; $i -lt $lines.Count; $i++) {
            if ($lines[$i].TrimStart().StartsWith('[')) {
                $sectionEnd = $i
                break
            }
        }

        $commandIndex = -1
        for ($i = $headerIndex + 1; $i -lt $sectionEnd; $i++) {
            if ($lines[$i] -match '^\s*command\s*=') {
                $commandIndex = $i
                break
            }
        }

        if ($commandIndex -ge 0) {
            $lines[$commandIndex] = $commandLine
        }
        else {
            $before = @($lines[0..$headerIndex])
            $after = @()
            if (($headerIndex + 1) -lt $lines.Count) {
                $after = @($lines[($headerIndex + 1)..($lines.Count - 1)])
            }

            $lines = $before + @($commandLine) + $after
        }
    }

    [System.IO.File]::WriteAllText($Path, (($lines -join [Environment]::NewLine) + [Environment]::NewLine), $utf8)
}

if ($RegisterCursor) {
    Merge-McpJsonConfig -Path $CursorConfig -ExePath $exe
}

if ($RegisterDevin) {
    Merge-McpJsonConfig -Path $DevinConfig -ExePath $exe
}

if ($RegisterCodex) {
    Merge-CodexTomlConfig -Path $CodexConfig -ExePath $exe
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

if ($RegisterDevin) {
    Write-Output "Devin config: $DevinConfig"
}

if ($RegisterCodex) {
    Write-Output "Codex config: $CodexConfig"
}

if ($launchChoice -eq 'kept') {
    Write-Output "Launch mode unchanged: $launchPath"
}
elseif ($viewer) {
    Write-Output "Launch mode: Viewer ($launchPath)"
}
else {
    Write-Output "Launch mode: Full ($launchPath)"
}
