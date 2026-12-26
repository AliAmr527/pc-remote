using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

sealed class RemoteTimers(MediaControl media, ILogger<RemoteTimers> logger) : BackgroundService
{
    private readonly object gate = new();
    private DateTimeOffset? pauseAt;
    private DateTimeOffset? awakeUntil;
    private SafeFileHandle? awakeRequest;
    private string? lastPause;

    public object Status()
    {
        lock (gate) return new { pauseAt, awakeUntil, lastPause };
    }

    public string? Set(string kind, int minutes)
    {
        if (minutes is < 0 or > 720) return "Choose zero to 720 minutes.";
        lock (gate)
        {
            var end = minutes == 0 ? (DateTimeOffset?)null : DateTimeOffset.UtcNow.AddMinutes(minutes);
            if (kind == "pause") { pauseAt = end; lastPause = null; return null; }
            if (kind != "awake") return "Choose a timer.";
            if (end is null) { ClearAwake(); return null; }
            if (awakeRequest is null)
            {
                var reason = new Reason { Flags = 1, Text = "PC Remote keep-awake timer" };
                var request = PowerCreateRequest(ref reason);
                if (request.IsInvalid || !PowerSetRequest(request, 1))
                {
                    request.Dispose();
                    return "Windows could not keep this computer awake.";
                }
                awakeRequest = request;
            }
            awakeUntil = end;
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                bool pause;
                lock (gate)
                {
                    var now = DateTimeOffset.UtcNow;
                    if (awakeUntil <= now) ClearAwake();
                    pause = pauseAt <= now;
                    if (pause) pauseAt = null;
                }
                if (!pause) continue;
                string? error;
                try { error = await media.ApplyAsync("pause"); }
                catch (Exception failure)
                {
                    logger.LogWarning(failure, "The pause timer could not pause the Windows media session");
                    error = "Windows could not pause the current player.";
                }
                lock (gate) { if (pauseAt is null) lastPause = error ?? "Playback paused."; }
            }
        }
        finally { lock (gate) ClearAwake(); }
    }

    private void ClearAwake()
    {
        if (awakeRequest is not null)
        {
            PowerClearRequest(awakeRequest, 1);
            awakeRequest.Dispose();
            awakeRequest = null;
        }
        awakeUntil = null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Reason
    {
        public uint Version, Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Text;
        // Reserve the remainder of the native union, which also supports detailed reasons.
        public nint ReservedCount, ReservedStrings;
    }
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern SafeFileHandle PowerCreateRequest(ref Reason reason);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool PowerSetRequest(SafeFileHandle request, int type);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool PowerClearRequest(SafeFileHandle request, int type);
}

record TimerDraft(int Minutes);
