# PS7ISE host bootstrap.
# Runs inside pwsh.exe and talks to the ISE window over a private named pipe (in) and stdout (out).
#
# pwsh's own stdin is an empty, closed pipe. Programs started by a script inherit it, so a
# program that asks a question (ssh/pscp host-key or password prompts, "set /p", etc.) reads
# end-of-input straight away and fails with a message, instead of hanging forever.
#
# Window -> pwsh (named pipe $env:PS7ISE_PIPE, one message per line):
#   R <width> <base64 code>   run code in the global scope
#   I <base64 text>           answer to a Read-Host prompt
#   X                         Read-Host prompt was cancelled
#   S                         stop the running script
#
# pwsh -> window (stdout, lines prefixed with char 0x1F + a kind letter):
#   O output   E error   W warning   V verbose   G debug
#   H<color>|<nonewline 0/1>|<text>   Write-Host
#   P<mask 0/1><base64 prompt>        Read-Host request
#   C clear console   Y<version>|<location> ready   D<location> run finished
# Lines without the prefix are shown as plain output.

$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
if ($PSStyle) { $PSStyle.OutputRendering = 'PlainText' }

$global:__ISE = [hashtable]::Synchronized(@{
    Queue    = [System.Collections.Concurrent.BlockingCollection[string]]::new()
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
        $state.Queue.Add($line)
    }
}).AddArgument($global:__ISE).AddArgument($__isePipeReader)
$null = $__iseReader.BeginInvoke()

[Console]::Out.WriteLine("$([char]0x1F)Y$($PSVersionTable.PSVersion)|$((Get-Location).Path)")

while ($true) {
    try { $__iseLine = $global:__ISE.Queue.Take() } catch { break }
    if (-not $__iseLine.StartsWith('R ')) { continue }
    $__iseParts = $__iseLine.Split(' ', 3)
    $global:__ISE.Width = [Math]::Max(40, [int]$__iseParts[1])
    $global:__ISE.Stopping = $false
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
