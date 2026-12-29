sealed class RemoteSettings(Func<PersonalIndex> database, ILogger<RemoteSettings> logger)
{
    private readonly object gate = new();
    private SettingsSnapshot? snapshot;

    public SettingsSnapshot Read()
    {
        lock (gate)
        {
            try { return snapshot ??= database().ReadSettings(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                logger.LogDebug(error, "Could not read PC Remote preferences");
                return new SettingsSnapshot(0, RemotePreferences.Default);
            }
        }
    }

    public IResult Save(SettingsUpdate update)
    {
        var preferences = update.Preferences;
        if (update.Revision < 0 || preferences is null || !preferences.IsValid())
            return PersonalFiles.Problem("One or more settings are outside their supported range.", 400);

        lock (gate)
        {
            try
            {
                if (database().SaveSettings(update.Revision, preferences) is not { } saved)
                {
                    snapshot = null;
                    return PersonalFiles.Problem("Settings changed on another device. Reload them before saving.", 409);
                }
                snapshot = saved;
                return Results.Ok(saved);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                logger.LogWarning(error, "Could not save PC Remote preferences");
                return PersonalFiles.Problem("Could not save settings on the PC.", 503);
            }
        }
    }
}

sealed record RemotePreferences(string Theme, string Motion, string Density, string TextSize, int VolumeStep,
    int SeekSeconds, int PointerSpeed, string StartView, bool ConfirmDisplayOff, bool ShowTimeline, bool ShowRoutines)
{
    public static RemotePreferences Default { get; } = new("studio", "system", "comfortable", "standard", 5, 10, 100,
        "controls", false, true, true);

    public bool IsValid() => Theme is "studio" or "undercity" or "candy-skies" or "berk" && Motion is "system" or "reduced" &&
        Density is "comfortable" or "compact" && TextSize is "standard" or "large" &&
        VolumeStep is >= 1 and <= 20 && SeekSeconds is >= 5 and <= 120 && PointerSpeed is >= 50 and <= 230 &&
        StartView is "controls" or "keyboard" or "chat";
}

sealed record SettingsSnapshot(long Revision, RemotePreferences Preferences);
sealed record SettingsUpdate(long Revision, RemotePreferences? Preferences);
