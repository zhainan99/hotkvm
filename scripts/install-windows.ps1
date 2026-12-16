[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('server', 'client')]
    [string]$Role,
    [string]$ServerHost = '',
    [ValidateRange(1, 65535)]
    [int]$Port = 24810,
    [string]$BindAddress = '',
    [ValidateSet('laptop', 'e5')]
    [string]$ClientName = 'laptop',
    [string]$SourceExe = (Join-Path $PSScriptRoot '..\HotKvm.exe'),
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$taskName = if ($Role -eq 'server') { 'HotKvmServer' } else { 'HotKvmClient' }
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\HotKvm'
$installedExe = Join-Path $installDir 'HotKvm.exe'

if ($Uninstall) {
    try { Stop-ScheduledTask -TaskName $taskName -ErrorAction Stop } catch { }
    try { Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop } catch { }
    Write-Host "Removed scheduled task $taskName. The executable and settings were left in place."
    exit 0
}

if ($Role -eq 'client' -and [string]::IsNullOrWhiteSpace($ServerHost)) {
    throw '-ServerHost is required for -Role client (for example 100.64.0.1).'
}
if (-not (Test-Path -LiteralPath $SourceExe)) {
    throw "HotKvm.exe not found at $SourceExe. Run build.ps1 first or pass -SourceExe."
}

# Installing replaces the binary, so stop the existing task/process first.
try { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue } catch { }
Get-Process HotKvm -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
Start-Sleep -Milliseconds 500
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -LiteralPath $SourceExe -Destination $installedExe -Force

if ($Role -eq 'server') {
    $arguments = "server $Port"
    if (-not [string]::IsNullOrWhiteSpace($BindAddress)) { $arguments += " $BindAddress" }
} else {
    $arguments = "client $ClientName $ServerHost $Port"
}

$action = New-ScheduledTaskAction -Execute $installedExe -Argument $arguments -WorkingDirectory $installDir
$user = "$env:USERDOMAIN\$env:USERNAME"
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
Write-Host "Installed $installedExe"
Write-Host "Task $taskName runs at logon: HotKvm.exe $arguments"
Write-Host 'Right-click the HotKvm tray icon for targets and clipboard sync. Logs are under %LOCALAPPDATA%\HotKvm\logs.'
