# Contributing

1. Fork the repository and create a branch for your change.
2. Build on Windows with `dotnet build -c Release`. For local-only testing, set `$env:PcRemote__LoopbackOnly = 'true'` and `$env:PcRemote__Port = '18787'` in the PowerShell session that launches the executable. Set `$env:PcRemote__DataDirectory` to a disposable directory to keep test data separate.
3. Run `./scripts/smoke-test.ps1` with PowerShell 7.4 or newer to check the isolated server, pairing, revocation, and local file storage. Check the changed workflow from the PC dashboard and a narrow browser viewport if the change affects the UI.
4. Open a pull request describing the behavior, verification, and any settings or data changes.

Keep local settings, commands, device data, and build outputs out of commits. Use synthetic sample data in examples and screenshots.
