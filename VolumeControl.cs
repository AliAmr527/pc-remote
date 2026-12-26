using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

sealed class VolumeControl(ILogger<VolumeControl> logger)
{
    private const string Unavailable = "Windows audio output is unavailable.";
    private readonly object gate = new();

    public bool? MicrophoneMuted() => MicrophoneMute();

    public string? SetMicrophoneMuted(bool muted) => MicrophoneMute(muted) == muted ? null :
        "Windows could not confirm that microphone setting. Check the default input device.";

    private bool? MicrophoneMute(bool? muted = null)
    {
        lock (gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                var volume = device.AudioEndpointVolume;
                if (muted.HasValue) volume.Mute = muted.Value;
                return volume.Mute;
            }
            catch (COMException error)
            {
                if (muted.HasValue) logger.LogWarning(error, "Could not change Windows microphone mute state");
                else logger.LogDebug(error, "Could not read Windows microphone mute state");
                return null;
            }
        }
    }

    public VolumeState? GetState()
    {
        lock (gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var volume = device.AudioEndpointVolume;
                return new VolumeState((int)Math.Round(volume.MasterVolumeLevelScalar * 100), volume.Mute);
            }
            catch (COMException error)
            {
                logger.LogDebug(error, "Could not read Windows output volume");
                return null;
            }
        }
    }

    public string? Apply(string action, int? level = null, int stepPercent = 5)
    {
        lock (gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var volume = device.AudioEndpointVolume;
                switch (action)
                {
                    case "up":
                        volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar + stepPercent / 100f, 0, 1);
                        break;
                    case "down":
                        volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar - stepPercent / 100f, 0, 1);
                        break;
                    case "mute":
                        volume.Mute = !volume.Mute;
                        break;
                    case "set" when level is >= 0 and <= 100:
                        volume.MasterVolumeLevelScalar = level.Value / 100f;
                        break;
                    default:
                        return "Unknown volume action.";
                }
                return null;
            }
            catch (COMException error)
            {
                logger.LogWarning(error, "Could not change Windows output volume");
                return Unavailable;
            }
        }
    }
}

record VolumeState(int Level, bool Muted);
