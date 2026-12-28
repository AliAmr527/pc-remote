# Contributing

1. Fork the repository and create a branch for your change.
2. Build on Windows with `dotnet build -c Release`. For local-only testing, set `$env:PcRemote__LoopbackOnly = 'true'` and `$env:PcRemote__Port = '18787'` in the PowerShell session that launches the executable. Set `$env:PcRemote__DataDirectory` to a disposable directory to keep test data separate.
3. Run `./scripts/smoke-test.ps1` with PowerShell 7.4 or newer to check the isolated server, pairing, revocation, and local file storage. Check the changed workflow from the PC dashboard and a narrow browser viewport if the change affects the UI.
4. Open a pull request describing the behavior, verification, and any settings or data changes.

Keep local settings, commands, device data, and build outputs out of commits. Use synthetic sample data in examples and screenshots.

## Windows releases

From a clean, signed-in Git checkout on main, run this in PowerShell 7.4 or later with the next unused version:

```powershell
./scripts/Start-Release.ps1 -Tag v1.4.0
```

The command pushes main and the version tag together. GitHub Actions builds x64 and ARM64 ZIPs from the tagged commit, runs an x64 install and smoke test, and publishes the release after verifying both uploaded checksums. Check the Publish Windows installers workflow for progress or rerun a failed workflow there.

To build a test package without pushing, commit your changes and run `./scripts/Build-Installers.ps1 -Version 0.0.0` on Windows with the .NET 10 SDK. Find both ZIPs and their checksums under `artifacts/v0.0.0`. You can also run the workflow manually from the Actions tab to build test artifacts without publishing a release.
