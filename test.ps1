param(
    [string] $UpstreamRoot,
    [switch] $NoSync,
    [string] $Message
)
$ErrorActionPreference = 'Stop'
if (-not $UpstreamRoot) {
    $UpstreamRoot = Join-Path $PSScriptRoot '.build\OledSrc'
    if (-not (Test-Path -LiteralPath $UpstreamRoot)) {
        $UpstreamRoot = Join-Path $PSScriptRoot '.build\PecoFence'
    }
}
$options = @((Resolve-Path -LiteralPath $UpstreamRoot).Path)
if ($NoSync) { $options += '--no-sync' }
if ($Message) { $options += @('--message', $Message) }
$localProfile = Join-Path $PSScriptRoot '.build\test-env.json'
$previous = @{}
try {
    if (Test-Path -LiteralPath $localProfile) {
        $settings = Get-Content -LiteralPath $localProfile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($entry in $settings.PSObject.Properties) {
            $previous[$entry.Name] = [Environment]::GetEnvironmentVariable($entry.Name)
            $value = $entry.Value
            if ($entry.Name -eq 'PATH') { $value += ";$env:PATH" }
            [Environment]::SetEnvironmentVariable($entry.Name, $value)
        }
        $options += '--offline'
    }
    python (Join-Path $PSScriptRoot 'tools\verify.py') @options
    if ($LASTEXITCODE -ne 0) { throw "DeskGrid checks failed ($LASTEXITCODE)." }
}
finally {
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previous[$key])
    }
}
