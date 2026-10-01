<#
.SYNOPSIS
    Register the "Workspace Restore" scheduled task from workspace-restore-task.xml.

.DESCRIPTION
    The registered task is rebuilt from workspace-restore-task.xml, which is gitignored and so
    local-only - keep a copy if this machine is rebuilt. Registering through
    this script keeps the live task and that definition in step.

    The logon trigger delay is the one value worth tuning. On 2026-09-23 the task
    fired 35 seconds into a cold boot and was terminated with 0xC000013A before it
    could do any work. A blanket delay was the obvious fix, but the runner now waits
    on GetShellWindow() instead, which yields as soon as Explorer is actually up
    rather than guessing a duration, so the default stays at PT5S. Raise it with
    -LogonDelay if a cold boot still loses the race.

.EXAMPLE
    ./register-workspace-restore-task.ps1
    Registers with the current default delay (PT5S).

.EXAMPLE
    ./register-workspace-restore-task.ps1 -LogonDelay PT90S
    Backs off past cold-boot contention if the shell probe proves not to be enough.

.EXAMPLE
    ./register-workspace-restore-task.ps1 -WhatIf
    Shows the resulting definition without registering it.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    # ISO-8601 duration. PT5S pairs with the runner's shell-readiness probe;
    # a larger value backs off further past cold-boot contention.
    [ValidatePattern('^PT\d+[SM]$')]
    [string]$LogonDelay = 'PT5S',

    [string]$TaskName = 'Workspace Restore',

    [string]$DefinitionPath = (Join-Path $PSScriptRoot 'workspace-restore-task.xml'),

    # Where to drop a copy of the currently-registered task before replacing it.
    [string]$BackupDir = (Join-Path $PSScriptRoot 'logs')
)

$ErrorActionPreference = 'Stop'

# The task is machine-global: registering from a linked worktree hands every
# future logon to that worktree's runner. Only the main checkout may register it.
$gitDir = git -C $PSScriptRoot rev-parse --path-format=absolute --git-dir 2>$null
$commonDir = git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir 2>$null
if ($gitDir -and $commonDir -and ((Resolve-Path $gitDir).Path -ne (Resolve-Path $commonDir).Path)) {
    throw "Run this from the main checkout ($(Split-Path (Resolve-Path $commonDir).Path -Parent)), not the linked worktree at $PSScriptRoot."
}

if (-not (Test-Path $DefinitionPath)) {
    throw "Task definition not found: $DefinitionPath"
}

$xml = [IO.File]::ReadAllText($DefinitionPath, [Text.Encoding]::Unicode)
if ($xml -notmatch '<Delay>[^<]+</Delay>') {
    throw "No <Delay> element in $DefinitionPath - refusing to register a definition I do not understand."
}
$xml = $xml -replace '<Delay>[^<]+</Delay>', "<Delay>$LogonDelay</Delay>"

# Keep the last registered definition recoverable, so a bad registration is undoable.
$existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($existing) {
    if (-not (Test-Path $BackupDir)) { New-Item -ItemType Directory -Path $BackupDir | Out-Null }
    $backup = Join-Path $BackupDir ("task-backup-{0:yyyyMMdd-HHmmss}.xml" -f (Get-Date))
    Export-ScheduledTask -TaskName $TaskName -TaskPath $existing.TaskPath |
        Set-Content -Path $backup -Encoding Unicode
    Write-Verbose "Backed up current registration to $backup"
}

if ($PSCmdlet.ShouldProcess($TaskName, "Register with logon delay $LogonDelay")) {
    Register-ScheduledTask -TaskName $TaskName -Xml $xml -Force | Out-Null
    $info = Get-ScheduledTaskInfo -TaskName $TaskName
    [PSCustomObject]@{
        TaskName     = $TaskName
        LogonDelay   = $LogonDelay
        State        = (Get-ScheduledTask -TaskName $TaskName).State
        LastRunTime  = $info.LastRunTime
        LastResult   = $info.LastTaskResult
    }
} else {
    $xml
}
