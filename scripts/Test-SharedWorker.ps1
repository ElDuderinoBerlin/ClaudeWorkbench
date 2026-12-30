#Requires -Version 7.4
# Run in a new pwsh process after a solution build. Does not send a model prompt.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [string]$VisualStudioPath
)

$ErrorActionPreference = 'Stop'
if (!$VisualStudioPath) {
    $finder = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $VisualStudioPath = & $finder -latest -products '*' -property installationPath
}
$ide = Join-Path $VisualStudioPath 'Common7\IDE'
$repo = Split-Path -Parent $PSScriptRoot
$root = $repo
$bin = Join-Path $repo "ClaudeVsix\bin\$Configuration\net472"
[Reflection.Assembly]::LoadFrom("$ide\PublicAssemblies\Microsoft.VisualStudio.Shell.15.0.dll") | Out-Null
[Reflection.Assembly]::LoadFrom((Join-Path $bin 'Newtonsoft.Json.dll')) | Out-Null
[Reflection.Assembly]::LoadFrom("$ide\PrivateAssemblies\Microsoft.VisualStudio.Validation.dll") | Out-Null
$asm = [Reflection.Assembly]::LoadFrom((Join-Path $bin 'ClaudeWorkbench.dll'))
$type = $asm.GetType('ClaudeVsix.Services.WorkerClient', $true)
$ctor = $type.GetConstructors()[0]
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
function Get-WorkerPid($p) {
    $session = $type.GetField('_session', $flags).GetValue($p)
    $session.GetType().GetField('_pid', $flags).GetValue($session)
}

# The two clients issue requests before waiting. Both start with the same request ID.
foreach ($shared in $true, $false) {
    Write-Host "Shared worker enabled = $shared"
    $queue = [Collections.Concurrent.ConcurrentQueue[Newtonsoft.Json.Linq.JObject]]::new()
    $notify = [Delegate]::CreateDelegate([Action[Newtonsoft.Json.Linq.JObject]], $queue, 'Enqueue')
    $s1 = [Newtonsoft.Json.Linq.JObject]::Parse('{"language":"de-DE","claude-model":"sonnet"}')
    $s2 = [Newtonsoft.Json.Linq.JObject]::Parse('{"language":"en-US","claude-model":"opus"}')
    $s1['shared-worker-settings'] = $shared
    $s2['shared-worker-settings'] = $shared
    $p1 = $ctor.Invoke(@($notify, $s1))
    $p2 = $ctor.Invoke(@($notify, $s2))

    try {
        $a = $p1.RequestAsync('config/read', [Newtonsoft.Json.Linq.JObject]::new(), $root)
        $b = $p2.RequestAsync('config/read', [Newtonsoft.Json.Linq.JObject]::new(), $root)
        $r1 = $a.WaitAsync([TimeSpan]::FromSeconds(60)).GetAwaiter().GetResult()
        $r2 = $b.WaitAsync([TimeSpan]::FromSeconds(60)).GetAwaiter().GetResult()
        $pid1 = Get-WorkerPid $p1;$pid2 = Get-WorkerPid $p2
        "Worker PIDs $pid1 $pid2, model A $($r1.SelectToken('config.model').ToString()), model B $($r2.SelectToken('config.model').ToString())"
        if ($r1.SelectToken('config.model').ToString() -ne 'sonnet' -or $r2.SelectToken('config.model').ToString() -ne 'opus') { throw 'Model selection crossed connections' }
        if (!$pid1 -or !$pid2 -or (($pid1 -eq $pid2) -ne $shared)) { throw 'Unexpected process topology' }
        $p1.Dispose()
        $r3 = $p2.RequestAsync('config/read', [Newtonsoft.Json.Linq.JObject]::new(), $root).WaitAsync([TimeSpan]::FromSeconds(60)).GetAwaiter().GetResult()
        if (!$r3.ContainsKey('config')) { throw 'Disconnecting a client interrupted its peer' }
    } finally {
        $p1.Dispose()
        $p2.Dispose()
    }
}
