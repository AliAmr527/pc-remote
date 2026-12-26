using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

static class PowerControl
{
    public static bool CanSleep() => IsPwrSuspendAllowed();

    public static string? Lock() => LockWorkStation() ? null : "Windows could not lock this session.";

    public static string? DisplayOff() => RequestDisplayPower(2) ? null : "Windows could not turn off the displays.";

    public static string? DisplayOn()
    {
        const uint displayRequired = 0x00000002;
        if (!Environment.UserInteractive) return "Windows could not turn on the displays.";
        // Reset the display idle timer once so the normal screen timeout still applies.
        var timerReset = SetThreadExecutionState(displayRequired) != 0;
        var requested = RequestDisplayPower(-1);
        return timerReset || requested ? null : "Windows could not turn on the displays.";
    }

    private static bool RequestDisplayPower(nint state)
    {
        const int broadcast = 0xFFFF;
        const uint systemCommand = 0x0112;
        const uint monitorPower = 0xF170;
        return Environment.UserInteractive && PostMessageW(broadcast, systemCommand, monitorPower, state);
    }

    public static string? Sleep()
    {
        const string unavailable = "Windows could not enter sleep. Check the PC’s power settings.";
        if (!CanSleep() || !OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out var token)) return unavailable;
        using (token)
        {
            if (!LookupPrivilegeValueW(null, "SeShutdownPrivilege", out var privilege)) return unavailable;
            var enable = new TokenPrivileges { Count = 1, Privilege = privilege, Attributes = 2 };
            if (!AdjustTokenPrivileges(token, false, ref enable, Marshal.SizeOf<TokenPrivileges>(), out var previous, out _) ||
                Marshal.GetLastPInvokeError() != 0) return unavailable;
            try { return SetSuspendState(false, false, false) ? null : unavailable; }
            finally { AdjustTokenPrivileges(token, false, ref previous, Marshal.SizeOf<TokenPrivileges>(), out _, out _); }
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool IsPwrSuspendAllowed();

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvents);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? computer, string name, out Luid privilege);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TokenPrivileges state, int size, out TokenPrivileges previous, out int returned);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public Luid Privilege; public uint Attributes; }
}
