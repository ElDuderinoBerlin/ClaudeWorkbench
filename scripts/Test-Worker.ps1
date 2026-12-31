#Requires -Version 7.4
# Run a Release build of the solution first.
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
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":4,"method":"account/read","params":{},"settings":{"claude-executable":"missing.exe"}}')
    $account = Read-Reply $server | ConvertFrom-Json
    if ($account.id -ne 4 -or !$account.error.message) { throw 'Missing CLI was accepted as an authenticated account' }
    $server.StandardInput.WriteLine('{"jsonrpc":"2.0","id":3,"method":"thread/read","params":{"threadId":"unknown"}}')
    $errorReply = Read-Reply $server | ConvertFrom-Json
    if ($errorReply.id -ne 3 -or !$errorReply.error.message) { throw 'Missing JSON-RPC error' }
}
finally { Stop-Worker $server }

$inline = Start-Worker 'inline-edit' $root
try {
    $inline.StandardInput.WriteLine('{"settings":{"claude-executable":"missing.exe"},"context":{"selection":"int a = 1;"}}')
    $reply = Read-Reply $inline | ConvertFrom-Json
    if (!$reply.error -or !$inline.WaitForExit(5000) -or $inline.ExitCode -ne 1) { throw 'Inline error was not forwarded' }
}
finally { $inline.Dispose() }

function Test-Review([string]$directory, [string]$file, [string]$patch) {
    $bin = Join-Path $root "ClaudeVsix\bin\$Configuration\net472"
    [Reflection.Assembly]::LoadFrom((Join-Path $bin 'Newtonsoft.Json.dll')) | Out-Null
    $assembly = [Reflection.Assembly]::LoadFrom((Join-Path $bin 'ClaudeWorkbench.dll'))
    $diagnostics = $assembly.GetType('ClaudeVsix.Services.RuntimeDiagnostics', $true)
    $notice = $diagnostics.GetMethod('Notice', [Reflection.BindingFlags]'Static,NonPublic')
    $describe = $diagnostics.GetMethod('Describe', [Reflection.BindingFlags]'Static,NonPublic')
    $notice.Invoke($null, @('danger', 'Send command failed'))
    $notice.Invoke($null, @('info', 'Normal status'))
    if ($describe.Invoke($null, @()) -notmatch '\d+:\d+.*Send command failed') {
        throw 'The last chat error was lost after the notification expired'
    }
    $describeEnvironment = $assembly.GetType('ClaudeVsix.Services.SharedWorkerConnection', $true).GetMethod(
        'DescribeEnvironment', [Reflection.BindingFlags]'Static,NonPublic')
    foreach ($name in 'HTTPS_PROXY', 'ANTHROPIC_MODEL', 'CLAUDE_CODE_USE_BEDROCK', 'AWS_PROFILE') {
        $one = $describeEnvironment.Invoke($null, @(@{ PATH = 'x'; $name = 'one'; TEMP = 'a' }))
        if ($one -eq $describeEnvironment.Invoke($null, @(@{ PATH = 'x'; $name = 'two' })) -or
            $one -ne $describeEnvironment.Invoke($null, @(@{ PATH = 'x'; $name = 'one'; TEMP = 'b' }))) {
            throw "$name does not separate shared workers"
        }
    }
    $shells = [IO.Directory]::CreateDirectory([IO.Path]::Combine($directory, 'shells')).FullName
    foreach ($name in 'old.html', 'open.html', 'own.html') { [IO.File]::WriteAllText((Join-Path $shells $name), $name) }
    [IO.File]::SetLastWriteTimeUtc((Join-Path $shells 'old.html'), [DateTime]::UtcNow.AddDays(-8))
    $deleteShells = $assembly.GetType('ClaudeVsix.Services.ShellFiles', $true).GetMethod('Delete', [Reflection.BindingFlags]'Static,NonPublic')
    $deleteShells.Invoke($null, @($shells, '*.html', [TimeSpan]::FromDays(7)))
    $deleteShells.Invoke($null, @($shells, 'own.html', [TimeSpan]::Zero))
    if ((Get-ChildItem -LiteralPath $shells).Name -ne 'open.html') { throw 'Shell pages of closed windows remained, or an open page was deleted' }
    [IO.Directory]::Delete($shells, $true)
    # Reopen an isolated settings store after a selection from the active chat.
    $storeType = $assembly.GetType('ClaudeVsix.Services.WebViewStateStore', $true)
    $storeCtor = $storeType.GetConstructor([Reflection.BindingFlags]'Instance,NonPublic', $null, [type[]]@([string]), $null)
    [string]$settingsPath = Join-Path $directory 'settings.json'
    $store = $storeCtor.Invoke(@($settingsPath))
    $isEnabled = $storeType.GetMethod('IsEnabled', [Reflection.BindingFlags]'Static,NonPublic')
    $defaults = $store.GetSnapshotAsync().GetAwaiter().GetResult()
    $enter = $storeType.GetMethod('GetComposerEnterBehavior', [Reflection.BindingFlags]'Static,NonPublic')
    if ($enter.Invoke($null, (,$defaults)) -ne 'enter') { throw 'Enter should send by default' }
    foreach ($value in 'ctrlEnter', 'cmdIfMultiline', 'enter') {
        $store.SetAsync('composerEnterBehavior', [Newtonsoft.Json.Linq.JValue]::new($value)).GetAwaiter().GetResult() | Out-Null
        $saved = $storeCtor.Invoke(@($settingsPath)).GetSnapshotAsync().GetAwaiter().GetResult()
        $expected = if ($value -eq 'enter') { 'enter' } else { 'ctrlEnter' }
        if ($enter.Invoke($null, (,$saved)) -ne $expected) { throw "Enter action lost after restart for $value" }
    }
    if ($isEnabled.Invoke($null, @($defaults, 'diagnostic-settings'))) { throw 'Diagnostics must remain opt-in' }
    foreach ($key in 'follow-up-suggestions-settings', 'ai-follow-up-suggestions-settings', 'shared-worker-settings') {
        if (!$isEnabled.Invoke($null, @($defaults, $key))) { throw "$key must default to enabled" }
        $store.SetAsync($key, [Newtonsoft.Json.Linq.JValue]::new($false)).GetAwaiter().GetResult() | Out-Null
        $reopened = $storeCtor.Invoke(@($settingsPath)).GetSnapshotAsync().GetAwaiter().GetResult()
        if ($isEnabled.Invoke($null, @($reopened, $key))) { throw "$key did not preserve the opt-out" }
    }

    $queueType = $assembly.GetType('ClaudeVsix.Services.ClaudeQueuedFollowUpSendLocks', $true)
    $queueCtor = $queueType.GetConstructors([Reflection.BindingFlags]'Instance,NonPublic')[0]
    $lockDir = [IO.Path]::Combine($directory, 'locks')
    $first = $queueCtor.Invoke(@($lockDir))
    $second = $queueCtor.Invoke(@($lockDir))
    $owner = [guid]::NewGuid()
    $other = [guid]::NewGuid()
    try {
        if (!$first.Acquire($owner,'chat','first','one').Item1 -or $second.Acquire($other,'chat','second','two').Item1) { throw 'Duplicate simultaneous send' }
        if ($first.Release($other,'chat','first','one',$true)) { throw 'Foreign owner released a send' }
        if (!$first.Release($owner,'chat','first','one',$true) -or !$second.Acquire($other,'chat','first','two').Item2) { throw 'Sent message was not acknowledged' }
        if (!$second.Acquire($other,'chat','second','two').Item1 -or !$second.Release($other,'chat','second','two',$false)) { throw 'Queue did not advance' }
        if (!$first.Acquire($owner,'chat','second','retry').Item1) { throw 'Failed send cannot retry' }
        $first.ReleaseOwner($owner)
        if (!$second.Acquire($other,'chat','second','new').Item1) { throw 'Closed view retained its lock' }
    } finally { $first.Dispose(); $second.Dispose() }

    $saveQueue = $storeType.GetMethod('SetQueuedFollowUpsAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $another = $storeCtor.Invoke(@($settingsPath))
    $queue = [Newtonsoft.Json.Linq.JObject]::Parse('{"first":[{"id":"one"}],"second":[{"id":"two"}]}')
    $saveQueue.Invoke($store, @($queue, [string[]]@('first'))).GetAwaiter().GetResult() | Out-Null
    $saveQueue.Invoke($another, @($queue, [string[]]@('second'))).GetAwaiter().GetResult() | Out-Null
    $saveQueue.Invoke($store, @([Newtonsoft.Json.Linq.JObject]::new(), [string[]]@('first'))).GetAwaiter().GetResult() | Out-Null
    $queues = $storeType.GetMethod('GetSnapshotAsync').Invoke($another, @()).GetAwaiter().GetResult()['queued-follow-ups']
    if ($queues['first'] -or $queues['second'][0]['id'].ToString() -ne 'two') { throw 'Queue changes leaked across chats' }
    $state = [Newtonsoft.Json.Linq.JObject]::Parse('{}')
    $selectionType = $assembly.GetType('ClaudeVsix.Services.ClaudeModelSelection', $true)
    $catalog = [Newtonsoft.Json.Linq.JObject]::Parse('{"data":[{"model":"opus","supportedReasoningEfforts":[{"reasoningEffort":"high"},{"reasoningEffort":"max"}],"defaultReasoningEffort":"high"},{"model":"sonnet","supportedReasoningEfforts":[{"reasoningEffort":"medium"}],"defaultReasoningEffort":"medium"}]}')
    $fromResult = [Threading.Tasks.Task].GetMethod('FromResult').MakeGenericMethod([Newtonsoft.Json.Linq.JToken])
    $models = $fromResult.Invoke($null, @(, $catalog))
    $listModels = [Func[Threading.Tasks.Task[Newtonsoft.Json.Linq.JToken]]]{ $models }
    $selection = $selectionType.GetConstructors([Reflection.BindingFlags]'Instance,NonPublic')[0].Invoke(@($state, $store, $listModels))
    $save = $selectionType.GetMethod('SaveAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $save.Invoke($selection, @('sonnet', 'medium')).GetAwaiter().GetResult() | Out-Null
    $save.Invoke($selection, @('opus', 'high')).GetAwaiter().GetResult() | Out-Null
    $save.Invoke($selection, @($null, 'max')).GetAwaiter().GetResult() | Out-Null
    $restored = $storeCtor.Invoke(@($settingsPath))
    $saved = $storeType.GetMethod('GetSnapshotAsync').Invoke($restored, @()).GetAwaiter().GetResult()
    if ($saved['claude-model'].ToString() -ne 'opus' -or $saved['claude-effort'].ToString() -ne 'max') {
        throw 'Model and reasoning effort were not restored together'
    }
    $rejected = $false
    try { $save.Invoke($selection, @('sonnet', 'max')).GetAwaiter().GetResult() | Out-Null }
    catch { $rejected = $_.Exception.GetBaseException() -is [InvalidOperationException] }
    if (!$rejected -or $state['claude-model'].ToString() -ne 'opus') { throw 'Unsupported effort was saved' }
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $accessType = $assembly.GetType('ClaudeVsix.Services.ClaudeFullAccess', $true)
    [string]$grantFile = Join-Path $directory 'test-grants.json'
    $accessCtor = $accessType.GetConstructors([Reflection.BindingFlags]'Instance,NonPublic')[0]
    $access = $accessCtor.Invoke(@($storeCtor.Invoke(@($grantFile))))
    $authorize = $accessType.GetMethod('Authorize', [Reflection.BindingFlags]'Instance,NonPublic')
    $update = $accessType.GetMethod('UpdateMode', [Reflection.BindingFlags]'Instance,NonPublic')
    $revoke = $accessType.GetMethod('Revoke', [Reflection.BindingFlags]'Instance,NonPublic')
    $settings = [Newtonsoft.Json.Linq.JObject]::Parse('{}')
    $turn = [Newtonsoft.Json.Linq.JObject]::Parse('{"threadId":"first","sandboxPolicy":{"type":"dangerFullAccess"}}')
    $prompts = [Collections.Generic.List[string]]::new()
    $confirm = [Func[string,bool]]{ param($scope) $prompts.Add($scope); return $true }
    $deny = [Func[string,bool]]{ param($scope) return $false }
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $followUp = [Newtonsoft.Json.Linq.JObject]::Parse('{"threadId":"first"}')
    $authorize.Invoke($access, @($followUp, $settings, $deny))
    if (!$followUp['fullAccessConfirmed']) { throw 'Follow-up lost the selected access mode' }
    $update.Invoke($access, @([Newtonsoft.Json.Linq.JObject]::Parse('{"threadId":"first","sandboxPolicy":{"type":"readOnly"}}'), $settings))
    $followUp.Remove('sandboxPolicy') | Out-Null
    $authorize.Invoke($access, @($followUp, $settings, $deny))
    if ($followUp['fullAccessConfirmed']) { throw 'Chat retained access after an immediate mode change' }
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('second')
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $revoke.Invoke($access, @('second'))
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $settings['claude-full-access-scope'] = [Newtonsoft.Json.Linq.JValue]::new('request')
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $settings['claude-full-access-scope'] = [Newtonsoft.Json.Linq.JValue]::new('session')
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('third')
    $authorize.Invoke($access, @($turn, $settings, $deny))
    $turn['sandboxPolicy']['type'] = [Newtonsoft.Json.Linq.JValue]::new('readOnly')
    $authorize.Invoke($access, @($turn, $settings, $deny))
    if ($turn['fullAccessConfirmed']) { throw 'Read-only turn retained full access' }
    $turn['sandboxPolicy']['type'] = [Newtonsoft.Json.Linq.JValue]::new('dangerFullAccess')
    $turn['fullAccessConfirmed'] = [Newtonsoft.Json.Linq.JValue]::new($true)
    $declined = $false
    try { $authorize.Invoke($access, @($turn, $settings, $deny)) }
    catch { $declined = $_.Exception.GetBaseException() -is [OperationCanceledException] }
    if (!$declined -or $turn['fullAccessConfirmed'] -or ($prompts -join ',') -ne 'chat,chat,chat,request,request,session') {
        throw 'Incorrect full-access scope, revocation or rejection'
    }
    $settings = [Newtonsoft.Json.Linq.JObject]::Parse('{"agent-mode-by-host-id":{"local":"full-access"}}')
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $access = $accessCtor.Invoke(@($storeCtor.Invoke(@($grantFile))))
    $resumed = [Newtonsoft.Json.Linq.JObject]::Parse('{"threadId":"third"}')
    $authorize.Invoke($access, @($resumed, $settings, $deny))
    if (!$resumed['fullAccessConfirmed']) { throw 'Restored chat lost its confirmation' }
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('fourth')
    $declined = $false
    try { $authorize.Invoke($access, @($turn, $settings, $deny)) }
    catch { $declined = $_.Exception.GetBaseException() -is [OperationCanceledException] }
    if (!$declined -or $turn['fullAccessConfirmed']) { throw 'Chat approval leaked into a new chat' }
    $revoke.Invoke($access, @($null))
    $settings['claude-full-access-scope'] = [Newtonsoft.Json.Linq.JValue]::new('persistent')
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    $access = $accessCtor.Invoke(@($storeCtor.Invoke(@($grantFile))))
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('fifth')
    $authorize.Invoke($access, @($turn, $settings, $deny))
    if (!$turn['fullAccessConfirmed'] -or $prompts[-1] -ne 'persistent') { throw 'Persistent approval was lost' }
    $update.Invoke($access, @([Newtonsoft.Json.Linq.JObject]::Parse('{"threadId":"fifth","sandboxPolicy":{"type":"readOnly"}}'), $settings))
    $access = $accessCtor.Invoke(@($storeCtor.Invoke(@($grantFile))))
    $declined = $false
    try { $authorize.Invoke($access, @($turn, $settings, $deny)) }
    catch { $declined = $_.Exception.GetBaseException() -is [OperationCanceledException] }
    if (!$declined -or $turn['fullAccessConfirmed']) { throw 'Read-only mode failed to revoke persistent access' }
    $refreshSettings = $accessType.GetMethod('RefreshSettingsAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $forget = $accessType.GetMethod('ForgetChat', [Reflection.BindingFlags]'Instance,NonPublic')
    $set = $storeType.GetMethod('SetAsync')
    $set.Invoke($another, @('claude-full-access-scope', [Newtonsoft.Json.Linq.JValue]::new('session'))).GetAwaiter().GetResult() | Out-Null
    $refreshSettings.Invoke($access, @($store, $settings)).GetAwaiter().GetResult() | Out-Null
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    if ($prompts[-1] -ne 'session') { throw 'Another window did not see the session preference' }
    $forget.Invoke($access, @('fifth'))
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('sixth')
    $authorize.Invoke($access, @($turn, $settings, $deny))
    $set.Invoke($another, @('claude-full-access-scope', [Newtonsoft.Json.Linq.JValue]::new('persistent'))).GetAwaiter().GetResult() | Out-Null
    $refreshSettings.Invoke($access, @($store, $settings)).GetAwaiter().GetResult() | Out-Null
    $authorize.Invoke($access, @($turn, $settings, $confirm))
    if ($prompts[-1] -ne 'persistent') { throw 'Another window did not see the persistent preference' }
    $forget.Invoke($access, @('sixth'))
    $turn['threadId'] = [Newtonsoft.Json.Linq.JValue]::new('seventh')
    $authorize.Invoke($access, @($turn, $settings, $deny))
    $revoke.Invoke($access, @($null))
    $drop = $assembly.GetType('ClaudeVsix.UI.ClaudeFileDrop', $true)
    $files = $drop.GetMethod('ExistingFiles', $flags).Invoke($null, (, [string[]]@($file, $file, $directory)))
    if ($files.Count -ne 1 -or $files[0] -ne $file) { throw 'Duplicate or non-file drop' }
    $references = [Text.Encoding]::Unicode.GetBytes("one`0two`0`0")
    $payload = [byte[]]::new(20 + $references.Length)
    $payload[0] = 20
    $payload[16] = 1
    $references.CopyTo($payload, 20)
    $items = $drop.GetMethod('ReadProjectReferences', $flags).Invoke($null, (, $payload))
    if (($items -join ',') -ne 'one,two') { throw 'Solution Explorer reference parsing failed' }
    $pickerType = $assembly.GetType('ClaudeVsix.Services.ClaudeFilePicker', $true)
    $picker = [Activator]::CreateInstance($pickerType, $true)
    $picked = $pickerType.GetMethod('Attach', [Reflection.BindingFlags]'Instance,NonPublic').Invoke($picker, @($file))
    if ($picked.label.ToString() -ne 'sample.txt' -or $picked.fsPath.ToString() -ne $file -or $picked.path.ToString() -ne $file) {
        throw 'Incorrect file picker response'
    }
    [string]$pdf = Join-Path $directory 'report file.PDF'
    [IO.File]::WriteAllText($pdf, '%PDF-1.4')
    $attach = $pickerType.GetMethod('Attach', [Reflection.BindingFlags]'Instance,NonPublic')
    $prepare = $pickerType.GetMethod('PrepareAttachmentsAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $request = [Newtonsoft.Json.Linq.JObject]::Parse('{"input":[],"attachments":[]}')
    $request['attachments'].Add($attach.Invoke($picker, @($pdf)))
    $prepare.Invoke($picker, (, $request)).GetAwaiter().GetResult() | Out-Null
    if ($request['attachmentData'][0]['title'].ToString() -ne 'report file.PDF' -or
        $request['attachmentData'][0]['url'].ToString() -ne 'data:application/pdf;base64,JVBERi0xLjQ=' -or
        $request['input'].Count -ne 0) { throw 'PDF attachment was not prepared separately from chat history' }
    $diffType = $assembly.GetType('ClaudeVsix.Services.ClaudeDiffArtifactController', $true)
    $parse = $diffType.GetMethod('Parse', [Reflection.BindingFlags]'Static,NonPublic')
    $changes = @($parse.Invoke($null, @($patch)))
    if ($changes.Count -ne 1) { throw 'Unexpected number of changed files' }
    $gitType = $assembly.GetType('ClaudeVsix.Services.ClaudeGitService', $true)
    $git = [Activator]::CreateInstance($gitType, $true)
    $apply = $gitType.GetMethod('ApplyFileReviewAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    Add-Type -TypeDefinition @"
using System.Threading.Tasks;
public static class ReviewState {
    public static int QuotaCalls;
    public static Task RefreshQuota() { QuotaCalls++; return Task.CompletedTask; }
    public static Task<bool> Dirty(string path) => Task.FromResult(true);
    public static Task<bool> Saved(string path) => Task.FromResult(false);
}
"@
    $refreshQuota = $storeType.GetMethod('RefreshQuotaAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $refresh = [Delegate]::CreateDelegate([Func[Threading.Tasks.Task]], [ReviewState].GetMethod('RefreshQuota'))
    $cancel = [Threading.CancellationToken]::None
    $refreshQuota.Invoke($store, @($refresh, $cancel)).GetAwaiter().GetResult() | Out-Null
    $otherStore = $storeCtor.Invoke(@($settingsPath))
    $refreshQuota.Invoke($otherStore, @($refresh, $cancel)).GetAwaiter().GetResult() | Out-Null
    if ([ReviewState]::QuotaCalls -ne 1) { throw 'Duplicate quota lookup across windows' }
    [IO.File]::WriteAllBytes($settingsPath + '.quota', [BitConverter]::GetBytes([DateTime]::UtcNow.AddMinutes(-5).Ticks))
    $refreshQuota.Invoke($otherStore, @($refresh, $cancel)).GetAwaiter().GetResult() | Out-Null
    if ([ReviewState]::QuotaCalls -ne 2) { throw 'Quota was not refreshed after five minutes' }
    $callbackType = [Func[string,Threading.Tasks.Task[bool]]]
    $dirty = [Delegate]::CreateDelegate($callbackType, [ReviewState].GetMethod('Dirty'))
    $saved = [Delegate]::CreateDelegate($callbackType, [ReviewState].GetMethod('Saved'))
    $token = [Threading.CancellationToken]::None
    $refusal = $apply.Invoke($git, @($directory, $changes[0], $true, $dirty, $token)).GetAwaiter().GetResult()
    if (!$refusal -or [IO.File]::ReadAllText($file).Trim() -ne 'after') { throw 'Unsaved changes were overwritten' }
    foreach ($undo in $true, $false) {
        $errorText = $apply.Invoke($git, @($directory, $changes[0], $undo, $saved, $token)).GetAwaiter().GetResult()
        if ($errorText) { throw $errorText }
        $expected = if ($undo) { 'before' } else { 'after' }
        if ([IO.File]::ReadAllText($file).Trim() -ne $expected) { throw 'Undo or redo failed' }
    }
    [IO.File]::WriteAllText($file, "changed independently`n")
    $refusal = $apply.Invoke($git, @($directory, $changes[0], $true, $saved, $token)).GetAwaiter().GetResult()
    if (!$refusal -or [IO.File]::ReadAllText($file).Trim() -ne 'changed independently') { throw 'Stale patch was applied' }
    Write-Output 'Review checks passed'

    $diff = $gitType.GetMethod('GetCommandDiffAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $review = $diff.Invoke($git, @($directory, $false, $false, $token)).GetAwaiter().GetResult()
    if (!$review.Contains('+before') -or !$review.Contains('+changed independently')) { throw 'Review must include both Git diffs' }
    $commit = $diff.Invoke($git, @($directory, $false, $true, $token)).GetAwaiter().GetResult()
    if (!$commit.Contains('+before') -or $commit.Contains('changed independently')) { throw 'Commit must prefer staged changes' }
}

$folder = [IO.Directory]::CreateTempSubdirectory('ClaudeWorkbench-test-')
try {
    git -C $folder.FullName init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Git init failed' }
    $file = Join-Path $folder.FullName 'sample.txt'
    [IO.File]::WriteAllText($file, "before`n")
    git -C $folder.FullName config core.autocrlf false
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
        Test-Review $folder.FullName $file $patch
        if ((Get-FileHash $index).Hash -ne $before) { throw 'Git index changed' }
    }
    finally { Stop-Worker $snapshot }

    git -C $folder.FullName branch -M main
    git -C $folder.FullName -c user.name=Test -c user.email=test@example.invalid commit -qm base
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create test baseline' }
    git -C $folder.FullName checkout -qb feature
    git -C $folder.FullName -c user.name=Test -c user.email=test@example.invalid commit -qam feature
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create test branch' }
    $gitType = [Type]::GetType('ClaudeVsix.Services.ClaudeGitService, ClaudeWorkbench', $true)
    $git = [Activator]::CreateInstance($gitType, $true)
    $diff = $gitType.GetMethod('GetCommandDiffAsync', [Reflection.BindingFlags]'Instance,NonPublic')
    $pr = $diff.Invoke($git, @($folder.FullName, $true, $false, [Threading.CancellationToken]::None)).GetAwaiter().GetResult()
    $language = $gitType.Assembly.GetType('ClaudeWorkbench.ClaudeLanguage', $true)
    $translate = $language.GetMethod('T', [Reflection.BindingFlags]'Static,NonPublic')
    $label = $translate.Invoke($null, @('base', [object[]]@()))
    if (!$pr.StartsWith("$label main`n") -or !$pr.Contains('+changed independently')) { throw 'Missing pull request diff' }
}
finally {
    if ($folder.FullName.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase) -and $folder.Name.StartsWith('ClaudeWorkbench-test-')) {
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}
Write-Output 'Worker checks passed'
