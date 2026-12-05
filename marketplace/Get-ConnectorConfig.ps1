param([string]$NodePath)

$ErrorActionPreference = 'Stop'
if (!$NodePath) {
    $command = Get-Command node.exe -ErrorAction SilentlyContinue
    if ($command) { $NodePath = $command.Source }
    else {
        $homeRuntime = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.workbuddy\binaries\node\versions'
        $NodePath = Get-ChildItem -LiteralPath $homeRuntime -Recurse -File -Filter node.exe -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
}
if (!$NodePath) { throw 'Select Node.js 22 or later with -NodePath.' }
$node = (Resolve-Path -LiteralPath $NodePath).Path
$version = & $node --version
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^v(\d+)\.' -or [int]$Matches[1] -lt 22) {
    throw 'Select Node.js 22 or later with -NodePath.'
}
$plugin = Join-Path $PSScriptRoot 'plugins\workbuddy-computer-use'
$entry = Join-Path $plugin 'engine\server.mjs'
@{
    mcpServers = @{
        'workbuddy-computer-use' = @{
            type = 'stdio'; command = $node; args = @($entry)
        }
    }
} | ConvertTo-Json -Depth 5
