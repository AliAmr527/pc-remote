using System.Runtime.InteropServices;

sealed class DisplayState : IDisposable
{
    private static readonly Guid SessionDisplay = new("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
    private readonly NotificationCallback callback;
    private nint registration;
    private int state = -1;

    public DisplayState()
    {
        callback = OnChange;
        var recipient = new Recipient { Callback = Marshal.GetFunctionPointerForDelegate(callback) };
        if (PowerSettingRegisterNotification(SessionDisplay, 2, in recipient, out registration) != 0)
            registration = 0;
    }

    public string? Read() => Volatile.Read(ref state) switch { 0 => "off", 1 => "on", 2 => "dimmed", _ => null };

    private uint OnChange(nint _, uint type, nint setting)
    {
        if (type == 0x8013 && setting != 0 && Marshal.ReadInt32(setting, 16) >= 4)
            Volatile.Write(ref state, Marshal.ReadInt32(setting, 20));
        return 0;
    }

    public void Dispose()
    {
        if (registration != 0) PowerSettingUnregisterNotification(registration);
        GC.KeepAlive(callback);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Recipient { public nint Callback; public nint Context; }

    private delegate uint NotificationCallback(nint context, uint type, nint setting);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerSettingRegisterNotification(in Guid setting, uint flags, in Recipient recipient, out nint handle);

    [DllImport("PowrProf.dll", ExactSpelling = true)]
    private static extern uint PowerSettingUnregisterNotification(nint handle);
}
