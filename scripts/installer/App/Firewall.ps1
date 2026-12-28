[CmdletBinding()]
param([switch]$Remove, [string]$OwnerSid)

$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (!$OwnerSid) { $OwnerSid = $identity.User.Value }
if ($OwnerSid -notmatch '^S-1-\d+(?:-\d+)+$') { throw 'Invalid installer account identifier.' }
$exe = Join-Path $PSScriptRoot 'PCRemote.exe'
$marker = Join-Path $PSScriptRoot '.home-wifi-enabled'
if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $PSScriptRoot '.pc-remote-installed') -PathType Leaf)) {
    throw 'Run this helper from an installed copy of PC Remote.'
}

$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $mode = if ($Remove) { '-Remove' } else { '' }
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -OwnerSid {1} {2}' -f $PSCommandPath, $OwnerSid, $mode
    try {
        $powerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $window = Start-Process -FilePath $powerShell -Verb RunAs -ArgumentList $arguments -PassThru -Wait
        if ($window.ExitCode -ne 0) { Write-Warning 'Windows did not complete the firewall change.' }
    } catch {
        Write-Warning 'Windows did not authorize the firewall change. You can run the helper again when ready.'
    }
    return
}

$rule = @{
    Name = "PCRemote.HomeWiFi.$OwnerSid"
    PolicyStore = 'PersistentStore'
}
try {
    $existing = Get-NetFirewallRule @rule -ErrorAction SilentlyContinue
    if ($Remove) {
        if ($existing) { $existing | Remove-NetFirewallRule }
        if (Test-Path -LiteralPath $marker) { Remove-Item -LiteralPath $marker }
        Write-Host 'The PC Remote home Wi-Fi rule was removed.'
        return
    }
    if (!$existing) {
        $filters = @{
            DisplayName = 'PC Remote - private home network'
            Direction = 'Inbound'
            Action = 'Allow'
            Profile = 'Private'
            Program = $exe
            Protocol = 'TCP'
            LocalPort = 8787
            RemoteAddress = 'LocalSubnet'
            EdgeTraversalPolicy = 'Block'
        }
        New-NetFirewallRule @rule @filters | Out-Null
    } else {
        Set-NetFirewallRule @rule -Enabled True | Out-Null
    }
    Set-Content -LiteralPath $marker -Value $rule.Name
    Write-Host 'PC Remote is allowed on its private local subnet.'
} catch {
    Write-Error -ErrorAction Continue "Could not update the firewall: $($_.Exception.Message)"
    exit 1
}
