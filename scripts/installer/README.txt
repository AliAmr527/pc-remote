PC Remote for Windows
=====================

Choose your download
--------------------
On the laptop, open Settings > System > About and look at System type:

  x64-based processor (Intel or AMD): use PC-Remote-Windows-x64.zip.
  ARM-based processor (Windows on ARM, such as Snapdragon):
    use PC-Remote-Windows-ARM64.zip.

These builds target Windows 11 (64-bit). They include the .NET runtime.
You do not need to install .NET, a developer SDK, or an iPhone app.

Install
-------
1. Copy the matching ZIP to the laptop. Right-click it, choose
   Extract All, and open the extracted PC Remote Setup folder.
2. Double-click Install PC Remote.cmd. Setup installs for the current
   Windows user under %LOCALAPPDATA%\Programs\PC Remote.
3. Choose whether PC Remote should start when you sign in to Windows.
4. On your own home network, optionally let Setup add the private
   Wi-Fi rule. Windows may ask for administrator approval. You can
   do this later from Start > PC Remote > Allow Home Wi-Fi.
5. Choose to start PC Remote and open its dashboard. Later, open
   Start > PC Remote > PC Remote Dashboard. It starts the background app
   if needed. You can close the dashboard without stopping PC Remote.
   If you enabled startup, PC Remote starts quietly at Windows sign-in.

Connect an iPhone
-----------------
1. Join the same main home network as the laptop. The laptop can also
   use Ethernet to that router.
2. On the laptop dashboard, find Connect your iPhone. In Safari on the
   phone, open the full home Wi-Fi link shown there, including http://
   and :8787. The localhost dashboard address is for the laptop.
3. Enter the eight-digit pairing code shown in the same dashboard card.
   Keep Remember this device checked.
4. Optional: in Safari choose Share > Add to Home Screen. If the
   shortcut asks you to pair once more, enter the current code there.

If Safari cannot connect
-----------------------
- Keep the laptop awake, signed in, and running PC Remote.
- Check the home Wi-Fi link on the dashboard. If the laptop changed
  networks, end PC Remote in Windows Task Manager and open its dashboard
  again to start it on the new network.
- In Windows Settings > Network & internet, set your own home network
  profile to Private. Run Allow Home Wi-Fi from the Start menu. The helper
  permits incoming TCP 8787 for PC Remote on Private networks from the
  local subnet. Leave Public networks unchecked if Windows asks.
- Avoid guest Wi-Fi, which can isolate the laptop and phone. Keep router
  port forwarding off. PC Remote is intended for a trusted home network.
- If startup reports that port 8787 is in use, close the other copy of
  PC Remote or the app listening on that port and launch it again.
  If opening the dashboard cannot start the app, check
  %LOCALAPPDATA%\PC Remote\startup-error.log.

Data, updates, and uninstall
----------------------------
This is a fresh installation. Pair each device with the new laptop.
Notes, saved pairings, chats, photos, and settings live under
%LOCALAPPDATA%\PC Remote. Files uploaded in Personal > Files go into
its Files subfolder. This package works on a laptop without an R: drive.
Use Start > PC Remote > Edit Commands to add laptop-specific commands.

To update later, extract the newer package and run the same installer.
Setup replaces the app and keeps your commands and PC Remote data.
To uninstall, use Start > PC Remote > Uninstall PC Remote. You can
also remove the firewall rule during uninstall. Your saved data stays
in %LOCALAPPDATA%\PC Remote.

Windows support and firewall documentation:
https://learn.microsoft.com/dotnet/core/install/windows
https://learn.microsoft.com/windows/security/operating-system-security/network-security/windows-firewall/configure-with-command-line
