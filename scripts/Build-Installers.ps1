#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent $PSScriptRoot
$output = Join-Path $repo "artifacts/v$Version"
$temp = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "PCRemote-release-$([guid]::NewGuid().ToString('N'))")).FullName

try {
    # Only committed files go into the build. Local settings and generated files stay out.
    $source = Join-Path $temp 'source'
    $snapshot = Join-Path $temp 'source.zip'
    git -C $repo archive --format=zip "--output=$snapshot" HEAD
    [IO.Compression.ZipFile]::ExtractToDirectory($snapshot, $source)
    $project = Join-Path $source 'PCRemote.csproj'
    $kit = Join-Path $source 'scripts/installer'
    $checksums = foreach ($architecture in 'x64', 'arm64') {
        $rid = "win-$architecture"
        $packageFolder = Join-Path $temp $architecture
        $setup = Join-Path $packageFolder 'PC Remote Setup'
        New-Item -ItemType Directory -Path $packageFolder | Out-Null
        Copy-Item -LiteralPath $kit -Destination $setup -Recurse
        $app = Join-Path $setup 'App'
        # Ship without application debug symbols, whose lookup path can include build-machine folders.
        dotnet publish $project -c Release -r $rid --self-contained true "-p:Version=$Version" -p:DebugType=none -p:DebugSymbols=false -p:NuGetAudit=true '-p:WarningsAsErrors=NU1901%3BNU1902%3BNU1903%3BNU1904' -o $app | Out-Host

        $exe = Join-Path $app 'PCRemote.exe'
        $expectedMachine = if ($architecture -eq 'x64') { 0x8664 } else { 0xaa64 }
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($exe))
        try {
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadInt32()
            if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expectedMachine) {
                throw "PCRemote.exe has the wrong architecture for $rid."
            }
            $reader.BaseStream.Position += 18 + 68
            if ($reader.ReadUInt16() -ne 2) { throw 'PCRemote.exe must launch without a console window.' }
        } finally {
            $reader.Dispose()
        }

        $assets = Get-Content (Join-Path $source 'obj/project.assets.json') -Raw | ConvertFrom-Json
        $runtime = (Get-Content (Join-Path $app 'PCRemote.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
        foreach ($framework in $runtime) {
            $packageName = "$($framework.name).Runtime.$rid".ToLowerInvariant()
            $runtimePath = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
                Join-Path $_ "$packageName/$($framework.version)"
            } | Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
            if (!$runtimePath) { throw "Could not find license for $packageName." }
            $licenseFolder = New-Item -ItemType Directory -Path (Join-Path $app "Licenses/$($framework.name)")
            Get-ChildItem -LiteralPath $runtimePath -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)(\.TXT)?$' |
                Copy-Item -Destination $licenseFolder.FullName
            if (!(Get-ChildItem -LiteralPath $licenseFolder.FullName -Filter 'LICENSE*')) {
                throw "Could not find license for $packageName."
            }
        }

        $privateFileNames = '^(appsettings.*\.json|commands\.json|chats\.json|routines\.json|\.env(?:\..*)?|.+\.(?:sqlite\d*|db|key|pem|pfx)(?:-wal|-shm)?)$'
        $privateFiles = Get-ChildItem -LiteralPath $app -File -Recurse -Force | Where-Object Name -Match $privateFileNames
        if ($privateFiles) { throw 'Personal settings, user data, or key files were found in the installer payload.' }
        Copy-Item -LiteralPath (Join-Path $source 'LICENSE'),(Join-Path $source 'THIRD_PARTY_NOTICES.md') -Destination $app
        Set-Content -LiteralPath (Join-Path $app 'commands.example.json') -Value '[]'
        @{ name = 'PC Remote'; version = $Version; architecture = $architecture; runtime = $rid } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $app 'package.json')
        $guide = Join-Path $setup 'README.txt'
        $guideText = Get-Content -LiteralPath $guide -Raw
        Set-Content -LiteralPath $guide -Value "PC Remote v$Version for $($architecture.ToUpperInvariant())$([Environment]::NewLine)$([Environment]::NewLine)$guideText" -NoNewline

        if ($architecture -eq 'x64' -and $env:PROCESSOR_ARCHITECTURE -eq 'AMD64') {
            $profile = New-Item -ItemType Directory -Path (Join-Path $temp 'test-profile')
            $local = Join-Path $profile.FullName 'Local'
            $roaming = Join-Path $profile.FullName 'Roaming'
            $testEnvironment = @{ LOCALAPPDATA = $local; APPDATA = $roaming }
            $setupScript = Join-Path $setup 'Setup.ps1'
            $windowsPowerShell = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
            $arguments = "-NoProfile -ExecutionPolicy Bypass -File ""$setupScript"" -Quiet"
            $install = Start-Process $windowsPowerShell -ArgumentList $arguments -Environment $testEnvironment -WindowStyle Hidden -Wait -PassThru
            if ($install.ExitCode) { throw 'The x64 installer failed.' }
            $installedExe = Join-Path $local 'Programs/PC Remote/PCRemote.exe'
            try {
                & (Join-Path $source 'scripts/smoke-test.ps1') -ProgramPath $installedExe | Out-Host
            } finally {
                $uninstall = Start-Process $windowsPowerShell -ArgumentList "$arguments -Uninstall" -Environment $testEnvironment -WindowStyle Hidden -Wait -PassThru
                if ($uninstall.ExitCode -or (Test-Path -LiteralPath $installedExe)) { throw 'The x64 uninstall failed.' }
            }
        }

        $label = if ($architecture -eq 'x64') { 'x64' } else { 'ARM64' }
        $zip = Join-Path $temp "PC-Remote-Windows-$label.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($packageFolder, $zip)
        "$((Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant())  $(Split-Path -Leaf $zip)"
    }

    New-Item -ItemType Directory -Path $output -Force | Out-Null
    Copy-Item -Path (Join-Path $temp 'PC-Remote-Windows-*.zip') -Destination $output -Force
    Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Value $checksums
    Write-Host "Installers and SHA-256 checksums are in $output."
} finally {
    if ([IO.Path]::GetDirectoryName($temp) -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and
        [IO.Path]::GetFileName($temp) -match '^PCRemote-release-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
