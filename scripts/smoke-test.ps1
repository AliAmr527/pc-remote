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
$tunnelListener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try {
    $tunnelListener.Start()
    $port = ([Net.IPEndPoint]$listener.LocalEndpoint).Port
    $tunnelPort = ([Net.IPEndPoint]$tunnelListener.LocalEndpoint).Port
} finally {
    $listener.Stop()
    $tunnelListener.Stop()
}

$temp = [IO.Path]::GetTempPath()
$name = 'PCRemote-smoke-' + [Guid]::NewGuid().ToString('N')
$data = [IO.Path]::GetFullPath((Join-Path $temp $name))
New-Item -ItemType Directory -Path $data | Out-Null
$hostEnvironment = @{
    PcRemote__LoopbackOnly = 'true'
    PcRemote__Port = [string]$port
    PcRemote__TunnelPort = [string]$tunnelPort
    PcRemote__TunnelHttpsHost = 'test.example.ts.net'
    PcRemote__TunnelHttpsPeers__0 = '192.0.2.10'
    PcRemote__DataDirectory = $data
    PcRemote__FilesDirectory = (Join-Path $data 'Files')
}
$base = "http://127.0.0.1:$port"
$tunnel = "http://127.0.0.1:$tunnelPort"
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
    Assert-Status (Invoke-WebRequest "$base/api/portal/remote/status" -SkipHttpErrorCheck) 200
    Assert-Status (Invoke-WebRequest "$base/api/portal/remote/volume/level" -Method Post -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$base/api/portal/remote/volume/level" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body '{"level":101}' -SkipHttpErrorCheck) 400
    Assert-Status (Invoke-WebRequest "$tunnel/api/portal/remote/status" -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$tunnel/") 200
    Assert-Status (Invoke-WebRequest "$tunnel/api/status" -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$tunnel/portal/" -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$tunnel/api/portal/status" -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$tunnel/api/portal/status" -Headers @{ Host = "localhost:$port" } -SkipHttpErrorCheck) 403
    $serveHeaders = @{Host='test.example.ts.net'; 'X-Forwarded-Host'='test.example.ts.net'; 'X-Forwarded-Proto'='https';
        'X-Forwarded-For'='192.0.2.10'; 'X-PC-Remote'='1'; Origin='https://test.example.ts.net'}
    Assert-Status (Invoke-WebRequest "$tunnel/" -Headers $serveHeaders -SkipHttpErrorCheck) 200
    Assert-Status (Invoke-WebRequest "$tunnel/api/status" -Headers $serveHeaders -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$tunnel/api/portal/status" -Headers $serveHeaders -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$base/" -Headers $serveHeaders -SkipHttpErrorCheck) 403
    $otherPeer = $serveHeaders.Clone()
    $otherPeer['X-Forwarded-For'] = '192.0.2.11'
    Assert-Status (Invoke-WebRequest "$tunnel/" -Headers $otherPeer -SkipHttpErrorCheck) 403
    $publicRequest = $serveHeaders.Clone()
    $publicRequest['Tailscale-Funnel-Request'] = '?1'
    Assert-Status (Invoke-WebRequest "$tunnel/" -Headers $publicRequest -SkipHttpErrorCheck) 403
    Assert-Status (Invoke-WebRequest "$base/api/guest/status" -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$base/api/portal/settings" -Method Post -SkipHttpErrorCheck) 403
    $foreign = @{ 'X-PC-Remote' = '1'; Origin = 'https://example.invalid'; 'Sec-Fetch-Site' = 'cross-site' }
    Assert-Status (Invoke-WebRequest "$base/api/portal/settings" -Method Post -Headers $foreign -SkipHttpErrorCheck) 403
    $appearance = Invoke-RestMethod "$base/api/appearance"
    if ($appearance.PSObject.Properties['pairingCode']) { throw 'Pairing details must stay on the dashboard.' }

    $pairBody = @{ code = $status.pairingCode; remember = $true } | ConvertTo-Json -Compress
    $wrongOrigin = $serveHeaders.Clone()
    $wrongOrigin['Origin'] = 'http://test.example.ts.net'
    Assert-Status (Invoke-WebRequest "$tunnel/api/pair" -Method Post -Headers $wrongOrigin -ContentType 'application/json' -Body $pairBody -SkipHttpErrorCheck) 403
    $httpsPair = Invoke-WebRequest "$tunnel/api/pair" -Method Post -Headers $serveHeaders -ContentType 'application/json' -Body $pairBody -SkipHttpErrorCheck
    Assert-Status $httpsPair 204
    if (($httpsPair.Headers['Set-Cookie'] -join ';') -notmatch '\bsecure\b') { throw 'The HTTPS pairing cookie must be Secure.' }
    $pair = Invoke-WebRequest "$base/api/pair" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body $pairBody -SessionVariable paired
    Assert-Status $pair 204
    $phone = Invoke-RestMethod "$base/api/status" -WebSession $paired
    $tunnelPhone = Invoke-RestMethod "$tunnel/api/status" -WebSession $paired
    if ($tunnelPhone.PSObject.Properties['pairingCode']) { throw 'The tunnel must not expose desktop-only settings.' }
    if ($phone.PSObject.Properties['pairingCode']) { throw 'Pairing details must stay on the dashboard.' }
    $file = Invoke-RestMethod "$base/api/extra/personal/files?name=smoke.txt" -Method Post -Headers $writeHeaders -WebSession $paired -ContentType 'application/octet-stream' -Body 'PC Remote fixture'
    if ($file.name -ne 'smoke.txt' -or !(Test-Path -LiteralPath (Join-Path $data 'Files'))) { throw 'The private storage test failed.' }

    $devices = (Invoke-RestMethod "$base/api/portal/status").devices
    if ($devices.Count -ne 1) { throw 'The isolated server should know exactly one active paired device.' }
    Assert-Status (Invoke-WebRequest "$base/api/portal/devices/$($devices[0].id)/revoke" -Method Post -Headers $writeHeaders) 204
    Assert-Status (Invoke-WebRequest "$base/api/status" -WebSession $paired -SkipHttpErrorCheck) 401
    Assert-Status (Invoke-WebRequest "$base/api/pair" -Method Post -Headers $writeHeaders -ContentType 'application/json' -Body $pairBody -SkipHttpErrorCheck) 401
    Write-Output 'PC Remote passed the loopback, tunnel isolation, pairing, revocation, request-origin, and file storage checks.'
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id; $process.WaitForExit() }
    $item = Get-Item -LiteralPath $data -Force
    if ($item.FullName -ne $data -or $item.Name -ne $name -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected test data path.'
    }
    Remove-Item -LiteralPath $data -Recurse -Force
}
