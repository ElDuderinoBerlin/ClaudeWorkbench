#Requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [int]$ExpectedBuildNumber = -1
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root "ClaudeVsix\bin\$Configuration\net472"
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $bin 'ClaudeWorkbench.dll')).Version
$version = $assemblyVersion.ToString(3)
[version]$baseline = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'ClaudeVsix\source.extension.vsixmanifest'))).PackageManifest.Metadata.Identity.Version
if ($assemblyVersion.ToString(2) -ne $baseline.ToString(2) -or $assemblyVersion.Revision -ne 0) {
    throw "Expected an assembly version of $($baseline.ToString(2)).N.0, got $assemblyVersion."
}
if ($ExpectedBuildNumber -ge 0 -and $assemblyVersion.Build -ne $ExpectedBuildNumber) {
    throw "Expected build number $ExpectedBuildNumber, got $version."
}
$vsix = Join-Path $root "ClaudeVsix\bin\$Configuration\Claude-Workbench-for-Visual-Studio-$version.vsix"
$archive = [IO.Compression.ZipFile]::OpenRead($vsix)
try {
    $required = @(
        'extension.vsixmanifest', 'ClaudeWorkbench.dll', 'ClaudeWorkbench.pkgdef', 'Menus.ctmenu',
        'Newtonsoft.Json.dll', 'Resources/MarketplaceIcon.png', 'LICENSE', 'THIRD-PARTY-NOTICES.md',
        'UI/Webview/webview/index.html', 'UI/Webview/webview/assets/codex-workbench-progress.js', 'UI/Webview/claude-brand.js', 'UI/Webview/claude-settings.js', 'UI/Webview/claude-quota.js', 'UI/Webview/workbench-commands.js', 'UI/Webview/workbench-spelling.js', 'UI/Webview/workbench-resources.js', 'UI/Webview/workbench-paste.js', 'UI/Webview/workbench-submit.js',
        'UI/Webview/ClaudeWorkbench.svg', 'claude-worker/ClaudeWorker.exe', 'claude-worker/Workbench.Resources.targets', 'claude-worker/Workbench.Tasks.dll',
        'claude-worker/test-runner/dotnet/dotnet.exe', 'claude-worker/test-runner/vstest/vstest.console.exe', 'claude-worker/DOTNET-LICENSE.txt',
        'claude-worker/DOTNET-THIRD-PARTY-NOTICES.txt'
    )
    foreach ($path in $required) {
        if (!$archive.GetEntry($path)) { throw "Missing VSIX entry: $path" }
    }
    # Visual Studio sizes the image in WPF units, which depend on the resolution in the PNG.
    Add-Type -AssemblyName PresentationCore
    $iconStream = $archive.GetEntry('Resources/MarketplaceIcon.png').Open()
    $buffer = [IO.MemoryStream]::new()
    try {
        $iconStream.CopyTo($buffer)
        $buffer.Position = 0
        $icon = [Windows.Media.Imaging.BitmapFrame]::Create($buffer,
            [Windows.Media.Imaging.BitmapCreateOptions]::None, [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
        if ($icon.Width -ne 128 -or $icon.Height -ne 128) {
            throw "Unexpected Marketplace icon size in WPF: $($icon.Width) x $($icon.Height)"
        }
    }
    finally { $buffer.Dispose(); $iconStream.Dispose() }
    $manifestReader = [IO.StreamReader]::new($archive.GetEntry('extension.vsixmanifest').Open())
    try { [xml]$manifest = $manifestReader.ReadToEnd() }
    finally { $manifestReader.Dispose() }
    if ($manifest.PackageManifest.Metadata.Identity.Version -ne $version) {
        throw 'The packaged version differs from the built assembly'
    }
    if ($manifest.PackageManifest.Metadata.Identity.Id -ne 'ElDuderinoBerlin.ClaudeWorkbench') {
        throw 'Unexpected VSIX identity'
    }
    # The Marketplace upload form can interpret the entire manifest value as one tag.
    $tags = [string]$manifest.PackageManifest.Metadata.Tags
    if ($tags.Length -ge 50) { throw 'The Marketplace tag field must contain fewer than 50 characters.' }
    $pkgReader = [IO.StreamReader]::new($archive.GetEntry('ClaudeWorkbench.pkgdef').Open())
    try { $registration = $pkgReader.ReadToEnd() }
    finally { $pkgReader.Dispose() }
    foreach ($component in 'ClaudeVsix.ClaudeToolWindow','ClaudeVsix.UI.ClaudeInlineDiffWindow','Menus.ctmenu') {
        if (!$registration.Contains($component)) { throw "Missing registration: $component" }
    }
    $webview = Join-Path $root 'ClaudeVsix\UI\Webview\webview'
    foreach ($locale in 'de-DE', 'es-ES', 'fr-FR', 'pt-BR') {
        if (!(Get-ChildItem -LiteralPath (Join-Path $webview 'assets') -Filter "$locale-*.js" -File)) {
            throw "Missing chat translation: $locale"
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $webview -File -Recurse) {
        $path = 'UI/Webview/webview/' + [IO.Path]::GetRelativePath($webview, $file.FullName).Replace('\', '/')
        if ($archive.GetEntry($path).Length -ne $file.Length) { throw "Missing or truncated webview asset: $path" }
    }
    $worker = Join-Path $bin 'claude-worker\ClaudeWorker.exe'
    if ((Get-Item $worker).VersionInfo.FileVersion -ne $assemblyVersion.ToString()) {
        throw 'The worker version differs from the VSIX version'
    }
    if ($archive.GetEntry('claude-worker/ClaudeWorker.exe').Length -ne (Get-Item $worker).Length) {
        throw 'The packaged worker differs from the built worker'
    }
    Write-Host "VSIX verified: $vsix"
    Write-Output $vsix
}
finally { $archive.Dispose() }
