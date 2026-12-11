# PS7ISE host bootstrap.
# Runs inside pwsh.exe and talks to the ISE window over a private named pipe (in) and stdout (out).
#
# pwsh's console is a pseudo console owned by the window, and it is also pwsh's stdin. Programs
# a script starts use it too, so their questions (ssh/pscp host keys, passwords, "set /p")
# appear in the window and the answers typed there reach them.
#
# Window -> pwsh (named pipe $env:PS7ISE_PIPE, one message per line):
#   R <width> <base64 code>   run code in the global scope
#   I <base64 text>           answer to a Read-Host prompt
#   X                         Read-Host prompt was cancelled
#   S                         stop the running script
#   T <id> <caret> <base64 text>   suggest completions (only sent when idle)
#   E <id> <base64 text>           check for syntax errors (any time; has its own thread)
#
# pwsh -> window (stdout, lines prefixed with char 0x1F + a kind letter):
#   O output   E error   W warning   V verbose   G debug
#   H<color>|<nonewline 0/1>|<text>   Write-Host
#   P<mask 0/1><base64 prompt>        Read-Host request
#   C clear console   Y<version>|<location> ready   D<location> run finished
#   T<id>|<base64> completions   X<id>|<base64> syntax errors
# Lines without the prefix are shown as plain output.

$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
if ($PSStyle) { $PSStyle.OutputRendering = 'PlainText' }

$global:__ISE = [hashtable]::Synchronized(@{
    Queue    = [System.Collections.Concurrent.BlockingCollection[string]]::new()
    Check    = [System.Collections.Concurrent.BlockingCollection[string]]::new()
    Current  = $null
    Stopping = $false
    Width    = 120
    Fmt      = $null
})

function global:__ISE_Send([string]$Kind, [string]$Text) {
    $m = [char]0x1F
    foreach ($l in ($Text -split '\r?\n')) { [Console]::Out.WriteLine("$m$Kind$l") }
}

function global:__ISE_Flush {
    $f = $global:__ISE.Fmt
    if ($f) {
        $global:__ISE.Fmt = $null
        foreach ($l in $f.End()) { __ISE_Send 'O' $l }
    }
}

function global:__ISE_FormatError($Record) {
    (($Record | Out-String -Width $global:__ISE.Width) -replace '^(\r?\n)+', '').TrimEnd()
}

# Receives every object and record from the user's script (all streams merged) and
# formats it the way the console would.
function global:__ISE_Emit {
    [CmdletBinding()]
    param([Parameter(ValueFromPipeline)] $InputObject)
    process {
        $o = $InputObject
        if ($o -is [System.Management.Automation.ErrorRecord]) {
            __ISE_Flush; __ISE_Send 'E' (__ISE_FormatError $o)
        }
        elseif ($o -is [System.Management.Automation.WarningRecord]) {
            __ISE_Flush; __ISE_Send 'W' "WARNING: $($o.Message)"
        }
        elseif ($o -is [System.Management.Automation.VerboseRecord]) {
            __ISE_Flush; __ISE_Send 'V' "VERBOSE: $($o.Message)"
        }
        elseif ($o -is [System.Management.Automation.DebugRecord]) {
            __ISE_Flush; __ISE_Send 'G' "DEBUG: $($o.Message)"
        }
        elseif ($o -is [System.Management.Automation.InformationRecord]) {
            __ISE_Flush
            $d = $o.MessageData
            if ($d -is [System.Management.Automation.HostInformationMessage]) {
                $c = if ($null -ne $d.ForegroundColor) { [string]$d.ForegroundColor } else { '' }
                $lines = ([string]$d.Message) -split '\r?\n'
                for ($i = 0; $i -lt $lines.Count; $i++) {
                    $n = if ($i -lt $lines.Count - 1 -or -not $d.NoNewLine) { '0' } else { '1' }
                    [Console]::Out.WriteLine("$([char]0x1F)H$c|$n|$($lines[$i])")
                }
            }
            else { __ISE_Send 'O' ([string]$d) }
        }
        else {
            if (-not $global:__ISE.Fmt) {
                $w = $global:__ISE.Width
                $sp = { Out-String -Stream -Width $w }.GetNewClosure().GetSteppablePipeline()
                $sp.Begin($true)
                $global:__ISE.Fmt = $sp
            }
            foreach ($l in $global:__ISE.Fmt.Process($o)) { __ISE_Send 'O' $l }
        }
    }
}

# Waits for the next message from the window while staying stoppable.
function global:__ISE_ReadReply {
    $q = $global:__ISE.Queue
    $line = $null
    while (-not $q.TryTake([ref]$line, 200)) {
        if ($global:__ISE.Stopping) { throw [System.Management.Automation.PipelineStoppedException]::new() }
        if ($q.IsCompleted) { return $null }
    }
    $line
}

function global:Read-Host {
    [CmdletBinding()]
    param(
        [Parameter(Position = 0, ValueFromRemainingArguments)] $Prompt,
        [switch] $AsSecureString,
        [switch] $MaskInput
    )
    __ISE_Flush
    $p = if ($null -ne $Prompt) { ($Prompt | ForEach-Object { [string]$_ }) -join ' ' } else { '' }
    $mask = if ($AsSecureString -or $MaskInput) { '1' } else { '0' }
    [Console]::Out.WriteLine("$([char]0x1F)P$mask" + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($p)))
    $reply = __ISE_ReadReply
    if ($null -eq $reply -or -not $reply.StartsWith('I ')) {
        throw [System.OperationCanceledException]::new('Read-Host was cancelled.')
    }
    $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($reply.Substring(2)))
    if ($AsSecureString) { ConvertTo-SecureString -String $text -AsPlainText -Force } else { $text }
}

function global:Get-Credential {
    [CmdletBinding()]
    param(
        [Parameter(Position = 0)] $Credential,
        [string] $Message,
        [string] $Title,
        [string] $UserName
    )
    if ($Credential -is [pscredential]) { return $Credential }
    if (-not $UserName -and $Credential) { $UserName = [string]$Credential }
    if ($Message) { __ISE_Send 'O' $Message }
    if (-not $UserName) { $UserName = Read-Host 'User name' }
    $pw = Read-Host "Password for $UserName" -AsSecureString
    [pscredential]::new($UserName, $pw)
}

function global:Clear-Host {
    __ISE_Flush
    [Console]::Out.WriteLine("$([char]0x1F)C")
}

# Load the all-hosts profiles plus an optional ISE-specific profile.
# Queued before the stdin reader starts so it always runs first.
$__iseDocs = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'PowerShell'
$__iseProfileCode = @"
foreach (`$__iseP in @('$((Join-Path $PSHOME 'profile.ps1') -replace "'", "''")', '$((Join-Path $__iseDocs 'profile.ps1') -replace "'", "''")', '$((Join-Path $__iseDocs 'PS7ISE_profile.ps1') -replace "'", "''")')) {
    if (Test-Path -LiteralPath `$__iseP) { . `$__iseP }
}
Remove-Variable __iseP -ErrorAction Ignore
"@
$global:__ISE.Queue.Add('R 120 ' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($__iseProfileCode)))

# Connect to the window's private pipe (only this Windows user can open it).
$__isePipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', $env:PS7ISE_PIPE,
    [System.IO.Pipes.PipeDirection]::In, [System.IO.Pipes.PipeOptions]::CurrentUserOnly)
$__isePipe.Connect(15000)
$__isePipeReader = [System.IO.StreamReader]::new($__isePipe, [System.Text.UTF8Encoding]::new($false))
Remove-Item Env:\PS7ISE_PIPE -ErrorAction Ignore

# Background reader: moves pipe messages into the queue so a stop request
# can arrive while a script is running.
$__iseReader = [powershell]::Create()
$null = $__iseReader.AddScript({
    param($state, $reader)
    while ($true) {
        $line = $reader.ReadLine()
        if ($null -eq $line) { $state.Queue.CompleteAdding(); break }
        if ($line -eq 'S') {
            $state.Stopping = $true
            $cur = $state.Current
            if ($cur) { try { $null = $cur.BeginStop($null, $null) } catch { } }
            continue
        }
        if ($line.StartsWith('E ')) { $state.Check.Add($line); continue }
        # Reset here, not when the run starts, so a Stop that arrives while the run is still queued counts.
        if ($line.StartsWith('R ')) { $state.Stopping = $false }
        $state.Queue.Add($line)
    }
}).AddArgument($global:__ISE).AddArgument($__isePipeReader)
$null = $__iseReader.BeginInvoke()

# Background syntax checker: parses scripts without running them, even while one is running.
$__iseChecker = [powershell]::Create()
$null = $__iseChecker.AddScript({
    param($state)
    while ($true) {
        try { $line = $state.Check.Take() } catch { break }
        $newer = $null
        while ($state.Check.TryTake([ref]$newer)) { $line = $newer }
        $p = $line.Split(' ', 3)
        $out = ''
        try {
            $text = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($p[2]))
            $tokens = $null; $errors = $null
            $null = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
            $f = [string][char]0x1F
            $items = foreach ($e in ($errors | Select-Object -First 50)) { "$($e.Extent.StartOffset)$f$($e.Extent.EndOffset)$f$($e.Message)" }
            $out = $items -join [char]0x1E
        }
        catch { }
        [Console]::Out.WriteLine("$([char]0x1F)X$($p[1])|" + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($out)))
    }
}).AddArgument($global:__ISE)
$null = $__iseChecker.BeginInvoke()

[Console]::Out.WriteLine("$([char]0x1F)Y$($PSVersionTable.PSVersion)|$((Get-Location).Path)")

while ($true) {
    try { $__iseLine = $global:__ISE.Queue.Take() } catch { break }
    if ($__iseLine.StartsWith('T ')) {
        # Not in a function, so its variables don't show up as suggestions (the __ise ones are filtered out).
        $__iseParts = $__iseLine.Split(' ', 4)
        $__iseErrors = $global:Error.Count
        $__iseOut = ''
        $__isePs = [powershell]::Create([System.Management.Automation.RunspaceMode]::CurrentRunspace)
        try {
            $global:__ISE.Current = $__isePs
            $__iseText = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($__iseParts[3]))
            $__iseR = [System.Management.Automation.CommandCompletion]::CompleteInput($__iseText, [int]$__iseParts[2], $null, $__isePs)
            $__iseF = [string][char]0x1F
            $__iseOut = @(
                "$($__iseR.ReplacementIndex)$__iseF$($__iseR.ReplacementLength)"
                $__iseR.CompletionMatches.Where({ $_.ListItemText -notlike '__ise*' }, 'First', 300).ForEach({
                    $__iseTip = [string]$_.ToolTip
                    if ($__iseTip.Length -gt 400) { $__iseTip = $__iseTip.Substring(0, 400) }
                    ($_.CompletionText, $_.ListItemText, [string]$_.ResultType, $__iseTip.Trim()) -join $__iseF
                })
            ) -join [char]0x1E
        }
        catch { }
        finally {
            $global:__ISE.Current = $null
            $__isePs.Dispose()
            # Completion can log errors of its own; keep them out of the user's $Error.
            while ($global:Error.Count -gt $__iseErrors) { $global:Error.RemoveAt(0) }
        }
        [Console]::Out.WriteLine("$([char]0x1F)T$($__iseParts[1])|" + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($__iseOut)))
        continue
    }
    if (-not $__iseLine.StartsWith('R ')) { continue }
    $__iseParts = $__iseLine.Split(' ', 3)
    $global:__ISE.Width = [Math]::Max(40, [int]$__iseParts[1])
    $__iseCode = [System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($__iseParts[2]))
    $__isePs = [powershell]::Create([System.Management.Automation.RunspaceMode]::CurrentRunspace)
    try {
        $null = $__isePs.AddScript($__iseCode, $false)
        $__isePs.Commands.Commands[0].MergeMyResults('All', 'Output')
        $null = $__isePs.AddCommand('__ISE_Emit')
        $global:__ISE.Current = $__isePs
        if (-not $global:__ISE.Stopping) { $null = $__isePs.Invoke() }
        if ($global:__ISE.Stopping -or $__isePs.InvocationStateInfo.State -eq 'Stopped') {
            __ISE_Flush
            __ISE_Send 'W' 'The script was stopped.'
        }
    }
    catch {
        __ISE_Flush
        $__iseEx = $_.Exception
        while ($__iseEx -is [System.Management.Automation.MethodInvocationException] -and $__iseEx.InnerException) {
            $__iseEx = $__iseEx.InnerException
        }
        if ($__iseEx -is [System.Management.Automation.PipelineStoppedException] -or $global:__ISE.Stopping) {
            __ISE_Send 'W' 'The script was stopped.'
        }
        elseif ($__iseEx -is [System.Management.Automation.IContainsErrorRecord] -and $__iseEx.ErrorRecord) {
            __ISE_Send 'E' (__ISE_FormatError $__iseEx.ErrorRecord)
        }
        else { __ISE_Send 'E' $__iseEx.Message }
    }
    finally {
        $global:__ISE.Current = $null
        try { __ISE_Flush } catch { }
        $__isePs.Dispose()
    }
    [Console]::Out.WriteLine("$([char]0x1F)D$((Get-Location).Path)")
}
