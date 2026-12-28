[CmdletBinding()]
param([switch]$Uninstall, [switch]$Quiet)

$ErrorActionPreference = 'Stop'
$programs = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs'))
$installDir = Join-Path $programs 'PC Remote'
$appExe = Join-Path $installDir 'PCRemote.exe'
$menu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\PC Remote'
$startupLink = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup\PC Remote.lnk'
$markerName = '.pc-remote-installed'
$links = @{
    'Start PC Remote.lnk' = 'PCRemote.exe'
    'PC Remote Dashboard.lnk' = 'PCRemote.exe'
    'Edit Commands.lnk' = 'Edit Commands.cmd'
    'Allow Home Wi-Fi.lnk' = 'Allow Home Wi-Fi.cmd'
    'Uninstall PC Remote.lnk' = 'Uninstall.cmd'
}

function Ask-Yes([string]$question, [bool]$default) {
    $prompt = if ($default) { '[Y/n]' } else { '[y/N]' }
    while ($true) {
        $choice = (Read-Host "$question $prompt").Trim()
        if (!$choice) { return $default }
        if ($choice -in 'y','yes') { return $true }
        if ($choice -in 'n','no') { return $false }
        Write-Host 'Enter Y or N.'
    }
}

function Assert-OrdinaryDirectory([string]$directory) {
    $item = Get-Item -LiteralPath $directory -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected an ordinary folder at $directory."
    }
}

function Remove-ProgramDirectory([string]$directory) {
    $absolute = [IO.Path]::GetFullPath($directory)
    if ((Split-Path -Parent $absolute) -ne $programs -or
        (Split-Path -Leaf $absolute) -notmatch '^PC Remote(?: (?:setup|backup)-[a-f0-9]{32})?$') {
        throw "Unexpected removal path $absolute."
    }
    Assert-OrdinaryDirectory $absolute
    Remove-Item -LiteralPath $absolute -Recurse -Force
}

function Stop-Program {
    Get-Process -Name PCRemote -ErrorAction SilentlyContinue | Where-Object Path -EQ $appExe | ForEach-Object {
        Stop-Process -Id $_.Id
        if (!$_.WaitForExit(10000)) { throw 'Close PC Remote and run Setup again.' }
    }
}

function Write-Shortcut([string]$path, [string]$relativeTarget, [string]$arguments = '') {
    $shortcut = $shell.CreateShortcut($path)
    $shortcut.WorkingDirectory = $installDir
    if ($relativeTarget -like '*.cmd') {
        $shortcut.TargetPath = $env:ComSpec
        $shortcut.Arguments = '/d /c ""' + (Join-Path $installDir $relativeTarget) + '""'
    } else {
        $shortcut.TargetPath = Join-Path $installDir $relativeTarget
        $shortcut.Arguments = $arguments
    }
    $shortcut.Save()
}

function Get-StartupTarget {
    if (Test-Path -LiteralPath $startupLink -PathType Leaf) {
        return $shell.CreateShortcut($startupLink).TargetPath
    }
    return $null
}

$shell = New-Object -ComObject WScript.Shell
if ($Uninstall) {
    if (!(Test-Path -LiteralPath (Join-Path $installDir $markerName) -PathType Leaf)) {
        throw 'This installer could not find its PC Remote installation.'
    }
    Assert-OrdinaryDirectory $programs
    Assert-OrdinaryDirectory $installDir
    if (!$Quiet -and !(Ask-Yes 'Uninstall PC Remote and keep its data?' $false)) { return }
    Stop-Program
    $firewallMarker = Join-Path $installDir '.home-wifi-enabled'
    if (!$Quiet -and (Test-Path -LiteralPath $firewallMarker) -and (Ask-Yes 'Remove the PC Remote home Wi-Fi firewall rule too?' $true)) {
        & (Join-Path $installDir 'Firewall.ps1') -Remove
    }
    if ((Get-StartupTarget) -eq $appExe) { Remove-Item -LiteralPath $startupLink }
    foreach ($name in @($links.Keys) + 'PC Remote Dashboard.url') {
        $shortcutPath = Join-Path $menu $name
        if (Test-Path -LiteralPath $shortcutPath -PathType Leaf) { Remove-Item -LiteralPath $shortcutPath }
    }
    if ((Test-Path -LiteralPath $menu) -and !(Get-ChildItem -LiteralPath $menu -Force | Select-Object -First 1)) {
        Remove-Item -LiteralPath $menu
    }
    Remove-ProgramDirectory $installDir
    Write-Host 'PC Remote was uninstalled. Your notes, pairings, chat and files remain under %LOCALAPPDATA%\PC Remote.'
    return
}

$payload = Join-Path $PSScriptRoot 'App'
$manifestPath = Join-Path $payload 'package.json'
if (!(Test-Path -LiteralPath (Join-Path $payload 'PCRemote.exe') -PathType Leaf) -or
    !(Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    throw 'Extract the entire ZIP first, then open Install PC Remote.cmd in the extracted folder.'
}
$release = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($release.architecture -notin 'x64','arm64' -or ![Environment]::Is64BitOperatingSystem) {
    throw 'This setup requires 64-bit Windows. Open the guide to choose the appropriate package.'
}
$osArchitecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
if ($release.architecture -eq 'arm64' -and $osArchitecture -ne 'ARM64') {
    throw 'Download the x64 PC Remote installer for this laptop.'
}

New-Item -ItemType Directory -Path $programs -Force | Out-Null
Assert-OrdinaryDirectory $programs
$existing = Test-Path -LiteralPath $installDir
if ($existing) {
    Assert-OrdinaryDirectory $installDir
    if (!(Test-Path -LiteralPath (Join-Path $installDir $markerName) -PathType Leaf)) {
        throw "Setup found an existing folder at $installDir. It only updates installations created by this installer."
    }
}
$oldStartup = Get-StartupTarget
$enableStartup = if ($Quiet) { $oldStartup -eq $appExe } else {
    Ask-Yes 'Start PC Remote when you sign in to Windows?' (!$existing -or $oldStartup -eq $appExe)
}
$tag = [guid]::NewGuid().ToString('N')
$pending = Join-Path $programs "PC Remote setup-$tag"
$backup = Join-Path $programs "PC Remote backup-$tag"
$displaced = $false
$installed = $false
try {
    [IO.Directory]::CreateDirectory($pending) | Out-Null
    Get-ChildItem -LiteralPath $payload -Force | Copy-Item -Destination $pending -Recurse -Force
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $pending 'Setup.ps1')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt') -Destination $pending
    if ($existing) {
        foreach ($name in 'commands.json','.home-wifi-enabled') {
            $oldFile = Join-Path $installDir $name
            if (Test-Path -LiteralPath $oldFile -PathType Leaf) { Copy-Item -LiteralPath $oldFile -Destination $pending -Force }
        }
    }
    Set-Content -LiteralPath (Join-Path $pending $markerName) -Value $release.version
    Stop-Program
    if ($existing) {
        [IO.Directory]::Move($installDir, $backup)
        $displaced = $true
    }
    [IO.Directory]::Move($pending, $installDir)
    $installed = $true
} catch {
    if ($displaced -and !$installed) { [IO.Directory]::Move($backup, $installDir) }
    throw
} finally {
    if (Test-Path -LiteralPath $pending) { Remove-ProgramDirectory $pending }
}

New-Item -ItemType Directory -Path $menu -Force | Out-Null
foreach ($item in $links.GetEnumerator()) {
    $arguments = if ($item.Key -eq 'PC Remote Dashboard.lnk') { '--open-dashboard' } else { '' }
    Write-Shortcut (Join-Path $menu $item.Key) $item.Value $arguments
}
$legacyDashboard = Join-Path $menu 'PC Remote Dashboard.url'
if ($existing -and (Test-Path -LiteralPath $legacyDashboard -PathType Leaf) -and
    (Select-String -LiteralPath $legacyDashboard -SimpleMatch 'URL=http://127.0.0.1:8787/portal/' -Quiet)) {
    Remove-Item -LiteralPath $legacyDashboard
}
if ($enableStartup -and (!$oldStartup -or $oldStartup -eq $appExe)) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $startupLink) -Force | Out-Null
    Write-Shortcut $startupLink 'PCRemote.exe'
} elseif (!$enableStartup -and $oldStartup -eq $appExe) {
    Remove-Item -LiteralPath $startupLink
} elseif ($enableStartup) {
    Write-Warning 'A different PC Remote shortcut already exists in Startup. Setup left it in place.'
}
if ($displaced) { Remove-ProgramDirectory $backup }

Write-Host "PC Remote is installed at $installDir"
if (!$Quiet -and (Ask-Yes 'Allow incoming connections on private home Wi-Fi now? Windows may ask for administrator approval.' $false)) {
    & (Join-Path $installDir 'Firewall.ps1')
}
if (!$Quiet -and (Ask-Yes 'Start PC Remote and open its dashboard now?' $true)) {
    Start-Process -FilePath $appExe -WorkingDirectory $installDir -ArgumentList '--open-dashboard'
}
