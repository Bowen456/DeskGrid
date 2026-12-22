param(
    [string] $UpstreamRoot,
    [string] $OutputFolder = (Join-Path $PSScriptRoot '.build\DeskGrid-preview'),
    [string] $RustToolchain = 'stable-x86_64-pc-windows-msvc',
    [string] $ThirdPartyNotice,
    [string] $Cargo = 'cargo',
    [switch] $NoSync,
    [Alias('PackageOnly')][switch] $StageOnly
)

$ErrorActionPreference = 'Stop'
$revision = '0f8f73ee54eeeb8d323729e627d461e1d4c7e0ad'

function Assert-Success([string] $Step) {
    if ($LASTEXITCODE -ne 0) { throw "$Step failed with exit code $LASTEXITCODE." }
}

if (-not $UpstreamRoot) {
    $UpstreamRoot = Join-Path $PSScriptRoot '.build\PecoFence'
    if (-not (Test-Path -LiteralPath $UpstreamRoot)) {
        New-Item -Path (Split-Path -Parent $UpstreamRoot) -ItemType Directory -Force | Out-Null
        git clone --no-checkout --filter=blob:none https://github.com/DayuanJiang/PecoFence.git $UpstreamRoot
        Assert-Success 'Checking out PecoFence'
        git -C $UpstreamRoot checkout --detach $revision
        Assert-Success 'Selecting the pinned PecoFence revision'
    }
}
$UpstreamRoot = (Resolve-Path -LiteralPath $UpstreamRoot).Path
$head = git -C $UpstreamRoot rev-parse HEAD
Assert-Success 'Reading the upstream revision'
if ($head -ne $revision) { throw "Expected PecoFence revision $revision, found $head." }

$patch = Join-Path $PSScriptRoot 'upstream.patch'
git -C $UpstreamRoot apply --check --reverse $patch 2>$null
if ($LASTEXITCODE -ne 0) {
    if ($StageOnly) { throw 'The supplied build must already include upstream.patch.' }
    git -C $UpstreamRoot apply $patch
    Assert-Success 'Applying desktop integration'
}
$appIcon = Join-Path $PSScriptRoot 'assets\DeskGrid.ico'
$upstreamIcon = Join-Path $UpstreamRoot 'crates\app\assets\pecofence.ico'
if (-not $StageOnly) {
    Copy-Item -LiteralPath $appIcon -Destination $upstreamIcon -Force
    Push-Location -LiteralPath $UpstreamRoot
    try {
        & $Cargo "+$RustToolchain" build --locked --release -p pecofence -p pecofence-watchdog -p pecofence-shell -p pecofence-cli
        Assert-Success 'Building the desktop engine'
    }
    finally { Pop-Location }
}

$target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $UpstreamRoot 'target' }
$release = Join-Path $target 'release'
New-Item -Path $OutputFolder -ItemType Directory -Force | Out-Null
$OutputFolder = (Resolve-Path -LiteralPath $OutputFolder).Path
Copy-Item -LiteralPath (Join-Path $release 'pecofence.exe') -Destination (Join-Path $OutputFolder 'DeskGrid.exe') -Force
foreach ($file in @('pecofence-watchdog.exe', 'pecofence-shell.exe', 'pecofence-cli.exe')) {
    Copy-Item -LiteralPath (Join-Path $release $file) -Destination $OutputFolder -Force
}
Copy-Item -LiteralPath (Join-Path $UpstreamRoot 'third_party\webview2\WebView2Loader.x64.dll') `
    -Destination (Join-Path $OutputFolder 'WebView2Loader.dll') -Force
Copy-Item -LiteralPath (Join-Path $UpstreamRoot 'third_party\webview2\LICENSE.txt') `
    -Destination (Join-Path $OutputFolder 'LICENSE-WebView2.txt') -Force
foreach ($file in @('LICENSE', 'NOTICE', 'third_party\README.md')) {
    $name = if ($file.EndsWith('.md')) { 'THIRD-PARTY.md' } else { $file }
    Copy-Item -LiteralPath (Join-Path $UpstreamRoot $file) -Destination (Join-Path $OutputFolder $name) -Force
}

$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$moduleFolder = Join-Path $OutputFolder 'modules'
New-Item -Path $moduleFolder -ItemType Directory -Force | Out-Null
$archiveModule = Join-Path $moduleFolder 'ArchiveModule.dll'
$archiveSources = @('src\ArchiveEngine.cs', 'src\ArchiveStyle.cs', 'src\ArchiveWindow.cs', 'src\FolderPicker.cs', 'src\QuickPreview.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$meta = Join-Path $env:WINDIR 'System32\WinMetadata'
$runtime = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime" -Recurse -Filter System.Runtime.dll | Select-Object -First 1).FullName
& $compiler /nologo /utf8output /codepage:65001 /target:library /platform:x64 /optimize+ `
    /reference:System.Runtime.Serialization.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    /reference:System.IO.Compression.dll /reference:System.Xml.Linq.dll /reference:System.Runtime.WindowsRuntime.dll `
    "/reference:$runtime" "/reference:$meta\Windows.Foundation.winmd" "/reference:$meta\Windows.Data.winmd" "/reference:$meta\Windows.Storage.winmd" `
    "/out:$archiveModule" @archiveSources
Assert-Success 'Building archive and quick preview windows'

$notices = Join-Path $OutputFolder 'THIRD-PARTY-LICENSES.txt'
if ($ThirdPartyNotice) {
    Copy-Item -LiteralPath $ThirdPartyNotice -Destination $notices -Force
}
else {
    Push-Location -LiteralPath $UpstreamRoot
    try {
        python ./scripts/write-license-notices.py $notices
        Assert-Success 'Collecting third-party licenses'
    }
    finally { Pop-Location }
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $OutputFolder -Force
Write-Output "Created $OutputFolder"

if (-not $StageOnly -and -not $NoSync -and
    (git -C $PSScriptRoot config --local --bool --default=false deskgrid.autosync) -eq 'true') {
    & (Join-Path $PSScriptRoot 'test.ps1') -UpstreamRoot $UpstreamRoot
}
