[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$VsixPath,
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$marketplace = Join-Path $root 'marketplace'
$manifestPath = Join-Path $marketplace 'vs-publish.json'
$manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
$overview = Join-Path $marketplace $manifest.overview
if (!(Test-Path -LiteralPath $overview -PathType Leaf)) { throw 'Marketplace overview is missing.' }

$verified = & (Join-Path $PSScriptRoot 'Test-VsixPackage.ps1') -Configuration Release
if (!$VsixPath) { $VsixPath = $verified }
$package = (Resolve-Path -LiteralPath $VsixPath).Path
if ((Get-FileHash -LiteralPath $package).Hash -ne (Get-FileHash -LiteralPath $verified).Hash) {
    throw 'The selected package does not match the verified Release build.'
}

$version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $root 'ClaudeVsix\bin\Release\net472\ClaudeWorkbench.dll')).Version.ToString(3)
$item = "$($manifest.publisher).$($manifest.identity.internalName)"
Write-Host "Marketplace item $item, version $version"
if ($ValidateOnly) { return }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$publisher = & $vswhere -products '*' -find 'VSSDK\VisualStudioIntegration\Tools\Bin\VsixPublisher.exe' | Select-Object -First 1
if (!$publisher) { throw 'Install the Visual Studio extension development workload to use VsixPublisher.exe.' }

if ($PSCmdlet.ShouldProcess($item, "Publish $version to the Visual Studio Marketplace")) {
    Push-Location $marketplace
    try {
        & $publisher publish -payload $package -publishManifest $manifestPath
        if ($LASTEXITCODE -ne 0) { throw "VsixPublisher exited with code $LASTEXITCODE." }
    }
    finally { Pop-Location }
}
