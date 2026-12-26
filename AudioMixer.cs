using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

sealed class AudioMixer(ILogger<AudioMixer> logger)
{
    private readonly object gate = new();

    public MixerState Read()
    {
        lock (gate)
        {
            try
            {
                using var devices = new MMDeviceEnumerator();
                var outputs = new List<MixerOutput>();
                foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    using (device) outputs.Add(new MixerOutput(device.ID, device.FriendlyName));
                if (outputs.Count == 0) return new MixerState([], [], null);
                using var current = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var channels = new List<MixerChannel>();
                var sessions = current.AudioSessionManager.Sessions;
                for (var count = 0; count < sessions.Count; count++)
                {
                    using var session = sessions[count];
                    if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired) continue;
                    var volume = session.SimpleAudioVolume;
                    channels.Add(new MixerChannel(session.GetSessionInstanceIdentifier, SessionName(session),
                        (int)Math.Round(volume.Volume * 100), volume.Mute));
                }
                return new MixerState(outputs, channels.OrderBy(channel => channel.Label).ToArray(), current.ID);
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                logger.LogDebug(error, "Windows mixer unavailable");
                return new MixerState([], [], null);
            }
        }
    }

    public string? SetChannel(ChannelDraft draft)
    {
        if (draft.Id is not { Length: > 0 and <= 800 } || draft.Level is < 0 or > 100 || (draft.Level is null && draft.Muted is null))
            return "Choose a volume or mute setting.";
        lock (gate)
        {
            try
            {
                using var devices = new MMDeviceEnumerator();
                using var current = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = current.AudioSessionManager.Sessions;
                for (var count = 0; count < sessions.Count; count++)
                {
                    using var session = sessions[count];
                    if (session.GetSessionInstanceIdentifier != draft.Id) continue;
                    var volume = session.SimpleAudioVolume;
                    if (draft.Level.HasValue) volume.Volume = draft.Level.Value / 100f;
                    if (draft.Muted.HasValue) volume.Mute = draft.Muted.Value;
                    return null;
                }
                return "That audio session is no longer active.";
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                logger.LogWarning(error, "Could not update Windows audio channel");
                return "Windows could not update that audio session.";
            }
        }
    }

    public string? SetOutput(string? id)
    {
        if (id is not { Length: > 0 and <= 500 }) return "Choose an output device.";
        lock (gate)
        {
            object? instance = null;
            try
            {
                if (!Read().Outputs.Any(output => output.Id == id)) return "That audio output is no longer available.";
                var type = Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"), throwOnError: true)!;
                instance = Activator.CreateInstance(type);
                if (instance is not IPolicyConfig policy) return "This Windows version does not support switching audio outputs here.";
                policy.SetDefaultEndpoint(id, Role.Console);
                policy.SetDefaultEndpoint(id, Role.Multimedia);
                return null;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                logger.LogWarning(error, "Could not switch Windows audio output");
                return "Windows could not switch to that audio output.";
            }
            finally { if (instance is not null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance); }
        }
    }

    private static string SessionName(AudioSessionControl session)
    {
        if (session.IsSystemSoundsSession) return "System sounds";
        if (!string.IsNullOrWhiteSpace(session.DisplayName) && !session.DisplayName.StartsWith('@')) return session.DisplayName;
        try
        {
            using var process = Process.GetProcessById((int)session.GetProcessID);
            return process.ProcessName switch { "msedge" => "Microsoft Edge", "chrome" => "Chrome", "Spotify" => "Spotify", var name => name };
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return "Windows audio"; }
    }

    // The preceding methods reserve their documented-in-practice COM vtable slots.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat();
        void GetDeviceFormat();
        void ResetDeviceFormat();
        void SetDeviceFormat();
        void GetProcessingPeriod();
        void SetProcessingPeriod();
        void GetShareMode();
        void SetShareMode();
        void GetPropertyValue();
        void SetPropertyValue();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string device, Role role);
    }
}

record MixerState(List<MixerOutput> Outputs, MixerChannel[] Channels, string? Output);
record MixerOutput(string Id, string Label);
record MixerChannel(string Id, string Label, int Level, bool Muted);
record ChannelDraft(string? Id, int? Level, bool? Muted);
record OutputDraft(string? Id);
