#Requires -Version 7.4
param([string]$ProgramPath)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$program = if ($ProgramPath) { $ProgramPath } else { Join-Path $root 'bin/Release/net10.0-windows10.0.22000.0/PCRemote.exe' }
if (!(Test-Path -LiteralPath $program -PathType Leaf)) { throw 'Build PC Remote in Release mode before running this test.' }

function Assert-Status($response, [int]$expected) {
    if ($response.StatusCode -ne $expected) { throw "Expected HTTP $expected, received $($response.StatusCode)." }
}

$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try { $port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port }
finally { $listener.Stop() }

$temp = [IO.Path]::GetTempPath()
$name = 'PCRemote-smoke-' + [Guid]::NewGuid().ToString('N')
$data = [IO.Path]::GetFullPath((Join-Path $temp $name))
New-Item -ItemType Directory -Path $data | Out-Null
$hostEnvironment = @{
    PcRemote__LoopbackOnly = 'true'
    PcRemote__Port = [string]$port
    PcRemote__DataDirectory = $data
    PcRemote__FilesDirectory = (Join-Path $data 'Files')
}
$base = "http://127.0.0.1:$port"
$writeHeaders = @{ 'X-PC-Remote' = '1'; Origin = $base }
$process = $null
try {
    $process = Start-Process -FilePath $program -WorkingDirectory $root -Environment $hostEnvironment -WindowStyle Hidden -PassThru
    $status = $null
    for ($attempt = 0; $attempt -lt 45; $attempt++) {
        if ($process.HasExited) { throw 'The isolated server exited during startup.' }
        try { $status = Invoke-RestMethod "$base/api/portal/status" -TimeoutSec 1; break }
        catch { Start-Sleep -Milliseconds 200 }
    }
    if ($status.pairingCode -notmatch '^\d{8}$' -or $status.addresses.Count) { throw 'Expected a pairing code and loopback-only server.' }

    Assert-Status (Invoke-WebRequest "$base/api/status" -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$base/api/guest/status" -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$base/api/portal/settings" -Method Post -SkipHttpErrorCheck) 403
    $foreign = @{ 'X-PC-Remote' = '1'; Origin = 'https://example.invalid'; 'Sec-Fetch-Site' = 'cross-site' }
    Assert-Status (Invoke-WebRequest "$base/api/portal/settings" -Method Post -Headers $foreign -SkipHttpErrorCheck) 403
    $appearance = Invoke-RestMethod "$base/api/appearance"
    if ($appearance.PSObject.Properties['pairingCode']) { throw 'Pairing details must stay on the dashboard.' }

    $pairBody = @{ code = $status.pairingCode; remember = $true } | ConvertTo-Json -Compress
    $pair = Invoke-WebRequest "$base/api/pair" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body $pairBody -SessionVariable paired
    Assert-Status $pair 204
    $phone = Invoke-RestMethod "$base/api/status" -WebSession $paired
    if ($phone.PSObject.Properties['pairingCode']) { throw 'Pairing details must stay on the dashboard.' }
    $file = Invoke-RestMethod "$base/api/extra/personal/files?name=smoke.txt" -Method Post -Headers $writeHeaders -WebSession $paired -ContentType 'application/octet-stream' -Body 'PC Remote fixture'
    if ($file.name -ne 'smoke.txt' -or !(Test-Path -LiteralPath (Join-Path $data 'Files'))) { throw 'The private storage test failed.' }

    $devices = (Invoke-RestMethod "$base/api/portal/status").devices
    if ($devices.Count -ne 1) { throw 'The isolated server should know exactly one paired device.' }
    Assert-Status (Invoke-WebRequest "$base/api/portal/devices/$($devices[0].id)/revoke" -Method Post -Headers $writeHeaders) 204
    Assert-Status (Invoke-WebRequest "$base/api/status" -WebSession $paired -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$base/api/pair" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body $pairBody -SkipHttpErrorCheck) 401
    Write-Output 'PC Remote passed the loopback, pairing, revocation, request-origin, and file storage checks.'
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
    $item = Get-Item -LiteralPath $data -Force
    if ($item.FullName -ne $data -or $item.Name -ne $name -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected test data path.'
    }
    Remove-Item -LiteralPath $data -Recurse -Force
}
