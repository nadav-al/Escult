<#
.SYNOPSIS
    Ensure a Unity Editor is open and pipeline-ready for a project, then RETURN.

.DESCRIPTION
    `unity open` launches the editor and stays attached for the editor's whole
    lifetime — it never exits, so any caller that waits on it hangs forever.
    This script instead launches Unity.exe detached and polls
    `unity status --json` until the pipeline server reports state=ready,
    then returns immediately.

    Idempotent: if an editor is already ready for the project, it returns at
    once without launching anything.

    Exit codes: 0 ready | 1 timed out | 2 setup error (no version / no editor).

.EXAMPLE
    powershell -NoProfile -File unity-up.ps1
    powershell -NoProfile -File unity-up.ps1 -TimeoutSec 900
    powershell -NoProfile -File unity-up.ps1 -ProjectPath C:\Users\User\Projects\Escult
#>
param(
  [string]$ProjectPath = $PSScriptRoot,
  [int]$TimeoutSec = 600,
  [int]$PollSec = 5,
  # -automated suppresses modal popups that would otherwise block CLI commands.
  [string]$ExtraArgs = '-automated'
)

function Norm([string]$p) {
  if (-not $p) { return '' }
  return ([IO.Path]::GetFullPath($p)).TrimEnd('\').ToLowerInvariant()
}

function Get-Instance([string]$want) {
  $raw = & unity status --json 2>$null
  if (-not $raw) { return $null }
  try { $j = $raw | ConvertFrom-Json } catch { return $null }
  if (-not $j.success) { return $null }
  foreach ($i in $j.data.instances) {
    if ((Norm $i.project) -eq $want) { return $i }
  }
  return $null
}

$target = Norm $ProjectPath
if (-not (Test-Path (Join-Path $ProjectPath 'ProjectSettings/ProjectVersion.txt'))) {
  Write-Error "not a Unity project (no ProjectSettings/ProjectVersion.txt): $ProjectPath"
  exit 2
}

# Already up? Then we are done.
$inst = Get-Instance $target
if ($inst -and $inst.state -eq 'ready') {
  Write-Output ("ready (already running)  pid={0} port={1} version={2}" -f $inst.pid, $inst.port, $inst.version)
  exit 0
}

if (-not $inst) {
  # Launch the version the project actually pins — never let the Hub pick.
  $verLine = Select-String -Path (Join-Path $ProjectPath 'ProjectSettings/ProjectVersion.txt') `
                           -Pattern '^m_EditorVersion:\s*(.+)$' | Select-Object -First 1
  if (-not $verLine) { Write-Error 'could not read m_EditorVersion'; exit 2 }
  $version = $verLine.Matches[0].Groups[1].Value.Trim()

  $exe = "C:\Program Files\Unity\Hub\Editor\$version\Editor\Unity.exe"
  if (-not (Test-Path $exe)) { Write-Error "editor $version not installed at $exe"; exit 2 }

  $argList = @('-projectPath', $ProjectPath)
  if ($ExtraArgs) { $argList += $ExtraArgs.Split(' ', [StringSplitOptions]::RemoveEmptyEntries) }

  Write-Output "launching $version (detached) ..."
  Start-Process -FilePath $exe -ArgumentList $argList | Out-Null
}
else {
  Write-Output ("editor present but state='{0}' - waiting ..." -f $inst.state)
}

$deadline = (Get-Date).AddSeconds($TimeoutSec)
$last = ''
while ((Get-Date) -lt $deadline) {
  Start-Sleep -Seconds $PollSec
  $inst = Get-Instance $target
  if ($inst) {
    if ($inst.state -ne $last) { Write-Output ("  state={0}" -f $inst.state); $last = $inst.state }
    if ($inst.state -eq 'ready') {
      Write-Output ("ready  pid={0} port={1} version={2}" -f $inst.pid, $inst.port, $inst.version)
      exit 0
    }
  }
}

Write-Error ("timed out after {0}s (last state: '{1}')" -f $TimeoutSec, $(if ($last) { $last } else { 'not detected' }))
exit 1
