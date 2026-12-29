# PC Remote

Control your Windows PC from your phone over your home Wi-Fi or a private Tailscale network. PC Remote runs in the background on Windows and serves a browser remote you can open in Safari or save to your iPhone’s Home Screen.

## Download for Windows 11

| Laptop or PC | Installer |
| --- | --- |
| Intel or AMD 64-bit processor | [Download x64](https://github.com/AliAmr527/pc-remote/releases/latest/download/PC-Remote-Windows-x64.zip) |
| Windows on ARM, such as Snapdragon | [Download ARM64](https://github.com/AliAmr527/pc-remote/releases/latest/download/PC-Remote-Windows-ARM64.zip) |

Extract the ZIP and double-click **Install PC Remote.cmd**. Both installers bundle .NET and include a setup guide. After setup, open **PC Remote Dashboard** from the Start menu to get your Wi-Fi link and pairing code.

[Release notes and checksums](https://github.com/AliAmr527/pc-remote/releases/latest) · [Installation and security](#installation-and-security)

## Screenshots

**Phone remote in Undercity and Candy Skies**

<p>
  <img src="docs/screenshots/remote-undercity.png" width="280" alt="Undercity phone remote showing playback, volume, and PC commands">
  <img src="docs/screenshots/remote-candy-skies.png" width="280" alt="Candy Skies phone remote showing the same controls in its brighter theme">
</p>

**Windows dashboard**

![Windows dashboard showing the iPhone pairing card, paired devices, and chat](docs/screenshots/dashboard.png)

The screenshots use demo devices, addresses, and messages.

## What you can do

| Screen | Features |
| --- | --- |
| Remote | Playback and seeking, PC volume, microphone mute, display power, and custom commands |
| Keys | Trackpad, typing into the active window, and common keys |
| Chat | Send text, links, and photos between the PC and paired devices |
| Desktop | Screen snapshots, window switching, audio mixer, timers, and layouts |
| Personal | Synced notes, file transfers up to 10 GB per file, and approved read-only folders |
| Settings | Themes, type size, reduced motion, control increments, and the starting tab |

Media controls depend on what the active Windows player supports.

## Build from source

You’ll need Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and a trusted home network. The PC can use Ethernet to the same router as the phone.

[Fork this repository](https://github.com/AliAmr527/pc-remote/fork) if you want to make your own changes, or clone it directly to try it.

```powershell
git clone https://github.com/AliAmr527/pc-remote.git
cd pc-remote
dotnet build -c Release
& '.\Start PC Remote.cmd'
```

## Connect your phone

1. Open the [PC dashboard](http://127.0.0.1:8787/portal/) on the PC. Under **Connect your iPhone**, find the home network address and the eight-digit pairing code.
2. Open that network address in Safari on your iPhone and enter the code. Keep **Remember this device** checked if you want it to survive app restarts.
3. To add a Home Screen shortcut, tap **Share → Add to Home Screen** in Safari.

If the phone cannot connect, check the PC’s network profile and the iPhone’s Wi-Fi network. When setting up Windows Firewall, use a private-profile inbound TCP rule for the PC Remote executable, port **8787**, and the local subnet. Guest Wi-Fi can isolate devices. [Windows Firewall guidance](https://learn.microsoft.com/windows/security/operating-system-security/network-security/windows-firewall/configure-with-command-line)

## Connect from anywhere with Tailscale

This setup uses [Tailscale Serve](https://tailscale.com/docs/features/tailscale-serve). Use a PC Remote build with the Tailscale listener. If you downloaded v1.4.0 or older, follow [Build from source](#build-from-source) first.

1. Install [Tailscale](https://tailscale.com/download) on the PC and iPhone and connect them to the same tailnet. In the Tailscale admin console, enable [MagicDNS and HTTPS certificates](https://tailscale.com/docs/how-to/set-up-https-certificates). Tailscale publishes the hostname in a public certificate log. The service itself stays private.
2. On the PC, create or edit `appsettings.json` in the source folder, or beside `PCRemote.exe` for a packaged installation. Merge these fields into the existing `PcRemote` section. Replace the example hostname with the PC’s full Tailscale DNS name, without the final dot. Replace the example addresses with the Tailscale IPv4 and IPv6 addresses of the phone or other devices you want to allow. Find these values on the [Machines page](https://login.tailscale.com/admin/machines). Keep this file local.

   ```json
   {
     "PcRemote": {
       "TunnelPort": 8788,
       "TunnelHttpsHost": "your-pc.your-tailnet.ts.net",
       "TunnelHttpsPeers": ["192.0.2.10", "2001:db8::10"]
     }
   }
   ```

3. Restart PC Remote. On the PC, open PowerShell as administrator and run:

   ```powershell
   tailscale serve --bg --https=443 http://127.0.0.1:8788
   tailscale serve status
   ```

4. With Tailscale connected on the iPhone, open the HTTPS URL printed by Serve and pair using the code on the PC dashboard. For an off-network test, turn off Wi-Fi on the iPhone and reopen the link over cellular.

The proxy targets a dedicated loopback listener. PC Remote still requires pairing and keeps the desktop dashboard on the PC. Use Serve for private access and leave router port forwarding off. Keep the PC awake and PC Remote running. To turn off the dedicated HTTPS rule, run `tailscale serve --https=443 off` in an administrator PowerShell.

## Configure the host

- **Background operation.** Closing the dashboard leaves the server running. To start PC Remote at Windows sign-in, add a shortcut to the built executable in the current user’s Startup folder and set its **Start in** folder to the repository root. Add `--open-dashboard` to a manual shortcut if you want it to open the dashboard after launch.
- **Custom commands.** Copy `commands.example.json` to `commands.json` and edit it on the PC. Use a unique ID, a label, an executable path, and an array of arguments. Commands run as the Windows user who runs PC Remote. Remember that full-access paired devices can use them.
- **Local storage.** Settings, notes, pairing keys, chat, and photos are stored under `%LOCALAPPDATA%\PC Remote`. Uploads default to its `Files` folder. In **Personal → Files**, use **Add files** and **Add photos & videos** to build a single upload queue across picker visits. The app uploads two files at a time, with a 10 GB limit per file. Keep Safari open until the queue finishes.
- **Local configuration.** An untracked `appsettings.json` can contain a `PcRemote` section with `Port`, `LoopbackOnly`, `DataDirectory`, and `FilesDirectory`. Keep storage outside `wwwroot`. Use `LoopbackOnly` when developing without a phone.

## Build a distributable app

Use `win-x64` for Intel and AMD Windows PCs or `win-arm64` for Windows on ARM. This creates a self-contained publish folder with the executable, .NET runtime, and web assets.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -o ../pc-remote-win-x64
& '..\pc-remote-win-x64\PCRemote.exe' --open-dashboard
```

## Project layout

- `Program.cs` and `ExtraEndpoints.cs` define the ASP.NET Core routes.
- `wwwroot/` contains the browser remote and dashboard in HTML, CSS, and JavaScript.
- `MediaControl.cs`, `AudioMixer.cs`, `DesktopInput.cs`, and `PowerControl.cs` integrate with Windows.
- `PersonalIndex.cs` and `LocalSqlite.cs` manage the local SQLite index using Windows’ SQLite library.

## Installation and security

PC Remote runs on your Windows PC and supports direct home-network access and private remote access through Tailscale Serve. The published app contains no intentional backdoor or cloud relay. The source is public, and the installer ZIP includes the PowerShell setup scripts for inspection.

- **Installation is per user.** Setup asks before enabling automatic startup. The optional firewall step requires administrator approval and allows PC Remote only on private networks from the local subnet.
- **Remote control requires pairing.** The dashboard and pairing code are available only on the host PC. Codes expire after ten minutes, attempts are rate-limited, and you can revoke a paired device from the dashboard.
- **Your files stay on the host.** PC Remote stores chat, notes, and uploaded files locally. Windows DPAPI protects the keys used for remembered pairing.
- **Official downloads are verifiable.** Each GitHub release lists SHA-256 checksums. Run `Get-FileHash .\PC-Remote-Windows-x64.zip` in PowerShell and compare the result with the published checksum for your download.

The initial public release passed a source secret scan, a dependency advisory check, and tests for pairing, revocation, and dashboard permissions. These checks reduce risk. Use the direct HTTP link on **trusted local networks** and the private HTTPS link for remote access. Pair only devices you trust. [Security policy and private reporting](SECURITY.md)

## Contributing

Fork the project, open a branch, and send a pull request. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to build and test a change.

PC Remote source is available under the [MIT License](LICENSE). Bundled fonts use their own [licenses](THIRD_PARTY_NOTICES.md). Theme names and visual references are fan-made tributes.
