[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$worker = Join-Path $root "ClaudeVsix\bin\$Configuration\net472\claude-worker\ClaudeWorker.exe"

function Start-Worker([string]$mode, [string]$directory) {
    $start = [Diagnostics.ProcessStartInfo]::new($worker, $mode)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $directory
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    return [Diagnostics.Process]::Start($start)
}

function Read-Reply($process) {
    return $process.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
}

function Stop-Worker($process) {
    $process.StandardInput.Close()
    if (!$process.WaitForExit(10000)) {
        $process.Kill($true)
        throw 'Worker failed to exit after stdin closed'
    }
    if ($process.ExitCode -ne 0) { throw "Unexpected worker exit: $($process.ExitCode)" }
    $process.Dispose()
}

$server = Start-Worker 'app-server' $root
try {
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"model/list","params":{},"settings":{"claude-model":"haiku"}}')
    $models = Read-Reply $server | ConvertFrom-Json
    if ($models.method -eq "runtime/ready") { $models = Read-Reply $server | ConvertFrom-Json }
    if ($models.id -ne 1 -or ($models.result.data | Where-Object isDefault).model -ne 'haiku') { throw 'Model list failed' }
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":2,"method":"config/read","params":{}}')
    $config = Read-Reply $server | ConvertFrom-Json
    if ($config.result.config.sandbox_mode -ne 'read-only') { throw 'Expected read-only default' }
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":3,"method":"thread/read","params":{"threadId":"unknown"}}')
    $errorReply = Read-Reply $server | ConvertFrom-Json
    if ($errorReply.id -ne 3 -or !$errorReply.error.message) { throw 'Missing JSON-RPC error' }
}
finally { Stop-Worker $server }

$folder = [IO.Directory]::CreateTempSubdirectory('ClaudeWorkbench-test-')
try {
    git -C $folder.FullName init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Git init failed' }
    $file = Join-Path $folder.FullName 'sample.txt'
    [IO.File]::WriteAllText($file, "before`n")
    git -C $folder.FullName add -- sample.txt
    if ($LASTEXITCODE -ne 0) { throw 'Git add failed' }
    $index = Join-Path $folder.FullName '.git\index'
    $before = (Get-FileHash $index).Hash
    $snapshot = Start-Worker '' $folder.FullName
    try {
        if ((Read-Reply $snapshot) -ne 'ready') { throw 'Snapshot failed' }
        [IO.File]::WriteAllText($file, "after`n")
        $snapshot.StandardInput.WriteLine('compare')
        $patch = Read-Reply $snapshot | ConvertFrom-Json
        if (!$patch.Contains('-before') -or !$patch.Contains('+after')) { throw 'Incorrect snapshot diff' }
        if ((Get-FileHash $index).Hash -ne $before) { throw 'Git index changed' }
    }
    finally { Stop-Worker $snapshot }
}
finally {
    if ($folder.FullName.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase) -and $folder.Name.StartsWith('ClaudeWorkbench-test-')) {
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}
Write-Output 'Worker checks passed'
