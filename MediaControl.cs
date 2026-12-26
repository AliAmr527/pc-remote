using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

sealed class MediaControl
{
    private readonly SemaphoreSlim gate = new(1);
    private GlobalSystemMediaTransportControlsSessionManager? manager;

    public async Task<MediaOverview> GetStateAsync(string? player)
    {
        await gate.WaitAsync();
        try
        {
            var sources = await GetSourcesAsync();
            var session = PickSession(sources, player, fallBack: true);
            var selected = sources.Any(source => source.Id == player) ? player : null;
            var choices = sources.Select(source => new MediaPlayerChoice(source.Id, source.Label)).ToArray();
            var playback = session?.GetPlaybackInfo();
            if (session is null || playback is null) return new MediaOverview(null, choices, selected);

            var track = await session.TryGetMediaPropertiesAsync();
            return new MediaOverview(new MediaState(track?.Title, track?.Artist, session.SourceAppUserModelId,
                playback.PlaybackStatus.ToString(), SupportedActions(session, playback), Progress(session, playback)),
                choices, selected);
        }
        finally { gate.Release(); }
    }

    public async Task<string?> ApplyAsync(string action, string? player = null, double? position = null, int skipSeconds = 10)
    {
        await gate.WaitAsync();
        try
        {
            var session = string.IsNullOrEmpty(player) ? (await GetManagerAsync()).GetCurrentSession() :
                PickSession(await GetSourcesAsync(), player, fallBack: false);
            var playback = session?.GetPlaybackInfo();
            if (session is null || playback is null)
                return "Start playing something on your PC first.";
            var progress = Progress(session, playback);
            if (action == "seek")
            {
                if (progress is not { CanSeek: true } || position is not { } requested || !double.IsFinite(requested))
                    return "This player does not support seeking.";
                return await SeekAsync(session, progress, requested) ? null : "The player did not accept the seek.";
            }
            if (!SupportedActions(session, playback).Contains(action))
                return "The current player does not support this action.";

            var applied = action switch
            {
                "play" => playback.PlaybackStatus == PlaybackStatus.Playing ||
                    (playback.Controls.IsPlayEnabled ? await session.TryPlayAsync() : await session.TryTogglePlayPauseAsync()),
                "pause" => playback.PlaybackStatus == PlaybackStatus.Paused ||
                    (playback.Controls.IsPauseEnabled ? await session.TryPauseAsync() : await session.TryTogglePlayPauseAsync()),
                "stop" => await session.TryStopAsync(),
                "previous" => await session.TrySkipPreviousAsync(),
                "next" => await session.TrySkipNextAsync(),
                "rewind" when progress is { CanSeek: true } => await SeekAsync(session, progress, progress.Position - skipSeconds),
                "forward" when progress is { CanSeek: true } => await SeekAsync(session, progress, progress.Position + skipSeconds),
                _ => false
            };
            return applied ? null : "The player did not accept this action.";
        }
        finally { gate.Release(); }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager> GetManagerAsync() =>
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();

    private async Task<MediaSource[]> GetSourcesAsync() => (await GetManagerAsync()).GetSessions()
        .GroupBy(session => session.SourceAppUserModelId)
        .SelectMany(group => group.Select((session, index) => new MediaSource($"{group.Key}|{index}",
            PlayerLabel(group.Key, index), session))).ToArray();

    private Session? PickSession(MediaSource[] sources, string? player, bool fallBack) =>
        sources.FirstOrDefault(source => source.Id == player)?.Session ??
            (fallBack ? manager?.GetCurrentSession() : null);

    private static string PlayerLabel(string source, int index)
    {
        var name = source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? source[..^4] : source;
        var package = name.IndexOf('_');
        if (package > 0) name = name[..package];
        if (name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) name = name[10..];
        return index == 0 ? name : $"{name} ({index + 1})";
    }

    private static List<string> SupportedActions(Session session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playback)
    {
        var controls = playback.Controls;
        var actions = new List<string>();
        var playing = playback.PlaybackStatus == PlaybackStatus.Playing;
        if (controls.IsPlayEnabled || (!playing && controls.IsPlayPauseToggleEnabled)) actions.Add("play");
        if (controls.IsPauseEnabled || (playing && controls.IsPlayPauseToggleEnabled)) actions.Add("pause");
        if (controls.IsStopEnabled) actions.Add("stop");
        if (controls.IsPreviousEnabled) actions.Add("previous");
        if (controls.IsNextEnabled) actions.Add("next");
        if (controls.IsPlaybackPositionEnabled)
        {
            var timeline = session.GetTimelineProperties();
            if (timeline.MaxSeekTime > timeline.MinSeekTime || timeline.EndTime > timeline.StartTime)
                actions.AddRange(["rewind", "forward"]);
        }
        return actions;
    }

    private static MediaProgress? Progress(Session session, GlobalSystemMediaTransportControlsSessionPlaybackInfo playback)
    {
        var timeline = session.GetTimelineProperties();
        var position = timeline.Position.TotalSeconds;
        if (playback.PlaybackStatus == PlaybackStatus.Playing && timeline.LastUpdatedTime != default)
        {
            var elapsed = Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds);
            position += elapsed * (playback.PlaybackRate ?? 1);
        }

        var hasSeekRange = timeline.MaxSeekTime > timeline.MinSeekTime;
        var min = hasSeekRange ? timeline.MinSeekTime : timeline.StartTime;
        var max = hasSeekRange ? timeline.MaxSeekTime : timeline.EndTime;
        var start = timeline.EndTime > timeline.StartTime ? timeline.StartTime : min;
        var end = timeline.EndTime > timeline.StartTime ? timeline.EndTime : max;
        if (end <= start) return null;
        return new MediaProgress(Math.Clamp(position, start.TotalSeconds, end.TotalSeconds), start.TotalSeconds,
            end.TotalSeconds, min.TotalSeconds, max.TotalSeconds, playback.Controls.IsPlaybackPositionEnabled && max > min);
    }

    private static async Task<bool> SeekAsync(Session session, MediaProgress progress, double position) =>
        await session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(Math.Clamp(position, progress.Min, progress.Max)).Ticks);
}

record MediaSource(string Id, string Label, Session Session);
record MediaPlayerChoice(string Id, string Label);
record MediaOverview(MediaState? Playback, MediaPlayerChoice[] Players, string? Selected);
record MediaProgress(double Position, double Start, double End, double Min, double Max, bool CanSeek);
record MediaState(string? Title, string? Artist, string Source, string Status, List<string> Actions, MediaProgress? Progress);
record MediaSeek(double? Position);
