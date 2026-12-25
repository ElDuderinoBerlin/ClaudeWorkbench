[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root "ClaudeWorker\bin\$Configuration\net11.0\win-x64"
[Reflection.Assembly]::LoadFrom((Join-Path $bin 'Newtonsoft.Json.dll')) | Out-Null
$worker = [Reflection.Assembly]::LoadFrom((Join-Path $bin 'ClaudeWorker.dll'))
$reader = $worker.GetType('ClaudeWorker.ClaudeClient').GetMethod('ReadEventsAsync', [Reflection.BindingFlags]'Static,NonPublic')

$events = @"
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","unifiedWindows":{"five_hour":{"utilization":0.92,"resetsAt":1900000000,"status":"allowed_warning"},"seven_day":{"utilization":0.36,"resetsAt":1900100000},"seven_day_opus":{"utilization":0.8}}}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"seven_day","utilization":0,"resetsAt":1900100000}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","utilization":-1,"resetsAt":"invalid"}}
{"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","status":"rejected","resetsAt":1900000000}}
{"type":"result","subtype":"success","session_id":"53d6720f-a0b8-48a0-964b-d900ccacf08d","is_error":false,"result":"OK"}
"@
$received = [Collections.Generic.List[Newtonsoft.Json.Linq.JObject]]::new()
$callback = [Delegate]::CreateDelegate([Action[Newtonsoft.Json.Linq.JObject]], $received, "Add")
$reply = $reader.Invoke($null, @([IO.StringReader]::new($events), [Progress[string]]::new(), $callback)).GetAwaiter().GetResult()
if ($reply.Text -ne 'OK' -or $received.Count -ne 3) { throw 'Unexpected result or event count' }
$combined = $received[0].ToString() | ConvertFrom-Json
if ($combined.five_hour.percent -ne 92 -or !$combined.five_hour.warning -or $combined.five_hour.resetsAt -ne 1900000000) {
    throw 'Five-hour quota was not parsed correctly'
}
if ($combined.seven_day.percent -ne 36 -or $combined.seven_day_opus) { throw 'Unexpected weekly quota' }
$partial = $received[1].ToString() | ConvertFrom-Json
if ($partial.seven_day.percent -ne 0 -or $partial.five_hour) { throw 'Partial quota should preserve zero' }
$denied = $received[2].ToString() | ConvertFrom-Json
if (!$denied.five_hour.warning -or $null -ne $denied.five_hour.percent) { throw 'Missing quota cannot be inferred' }
Write-Output 'Quota stream checks passed'
