# Security

## Where to run PC Remote

Use a trusted home network with Windows Firewall enabled. The phone interface uses HTTP and its traffic, including pairing and session cookies, is visible to anyone who can observe the LAN traffic. Keep the service off the public internet and avoid forwarding its port or exposing the localhost dashboard through a proxy.

The dashboard is restricted to loopback and displays a short-lived pairing code. Full-access paired devices can control your PC, take desktop snapshots, and use approved commands and file shelves. Use guest access when someone only needs playback and volume. Revoke a device from the dashboard if it is lost or no longer trusted.

Use a dedicated folder for shared files and approve only shelf folders you intend to share. Pairing protection keys are protected by Windows DPAPI. The Windows account owns the local files, notes, and chat history.

## Report a vulnerability

Use [GitHub private vulnerability reporting](https://github.com/AliAmr527/pc-remote/security/advisories/new). Include the commit or release, the affected feature, and enough context for the maintainer to investigate. Replace pairing codes, cookies, tokens, machine names, and personal file paths with placeholders. Keep the report private while a fix is prepared.
