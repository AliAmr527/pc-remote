using System.Security.Cryptography;
using System.Text.Json;
using Windows.Media.Control;
using Windows.Storage.Streams;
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
            var trackKey = TrackKey(session, track);
            return new MediaOverview(new MediaState(track?.Title, track?.Artist, session.SourceAppUserModelId,
                playback.PlaybackStatus.ToString(), SupportedActions(session, playback), Progress(session, playback),
                track?.AlbumTitle, trackKey, track?.Thumbnail is not null,
                sources.FirstOrDefault(source => source.Session == session)?.Label ?? PlayerLabel(session.SourceAppUserModelId, 0)),
                choices, selected);
        }
        finally { gate.Release(); }
    }

    public async Task<(byte[] Bytes, string ContentType)?> GetArtworkAsync(string? player, string key, CancellationToken cancellation)
    {
        IRandomAccessStreamReference? thumbnail;
        await gate.WaitAsync(cancellation);
        try
        {
            var session = PickSession(await GetSourcesAsync(), player, fallBack: string.IsNullOrEmpty(player));
            if (session is null) return null;
            var track = await session.TryGetMediaPropertiesAsync().AsTask(cancellation);
            thumbnail = TrackKey(session, track) == key ? track?.Thumbnail : null;
        }
        finally { gate.Release(); }

        if (thumbnail is null) return null;
        using var image = await thumbnail.OpenReadAsync().AsTask(cancellation);
        if (image.Size is 0 or > 2 * 1024 * 1024) return null;
        using var stream = image.AsStreamForRead();
        var bytes = new byte[(int)image.Size];
        await stream.ReadExactlyAsync(bytes, cancellation);
        var contentType = ArtworkType(bytes);
        return contentType is null ? null : (bytes, contentType);
    }

    private static string? ArtworkType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "image/jpeg";
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })) return "image/png";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }

    private static string TrackKey(Session session, GlobalSystemMediaTransportControlsSessionMediaProperties? track) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            session.SourceAppUserModelId, Title = track?.Title, Artist = track?.Artist,
            Album = track?.AlbumTitle, Number = track?.TrackNumber
        })));

    public async Task<string?> ApplyAsync(string action, string? player = null, double? position = null,
        int skipSeconds = 10, string? trackKey = null)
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
                if (trackKey is not null && trackKey != TrackKey(session, await session.TryGetMediaPropertiesAsync()))
                    return "The track changed. Choose a position on the new track.";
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
        var rate = playback.PlaybackStatus == PlaybackStatus.Playing ? playback.PlaybackRate ?? 1 : 0;
        if (!double.IsFinite(rate)) rate = 0;
        if (rate != 0 && timeline.LastUpdatedTime != default)
        {
            var elapsed = Math.Max(0, (DateTimeOffset.UtcNow - timeline.LastUpdatedTime).TotalSeconds);
            position += elapsed * rate;
        }

        var hasSeekRange = timeline.MaxSeekTime > timeline.MinSeekTime;
        var min = hasSeekRange ? timeline.MinSeekTime : timeline.StartTime;
        var max = hasSeekRange ? timeline.MaxSeekTime : timeline.EndTime;
        var start = timeline.EndTime > timeline.StartTime ? timeline.StartTime : min;
        var end = timeline.EndTime > timeline.StartTime ? timeline.EndTime : max;
        if (end <= start) return null;
        return new MediaProgress(Math.Clamp(position, start.TotalSeconds, end.TotalSeconds), start.TotalSeconds,
            end.TotalSeconds, min.TotalSeconds, max.TotalSeconds, playback.Controls.IsPlaybackPositionEnabled && max > min, rate);
    }

    private static async Task<bool> SeekAsync(Session session, MediaProgress progress, double position) =>
        await session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(Math.Clamp(position, progress.Min, progress.Max)).Ticks);
}

record MediaSource(string Id, string Label, Session Session);
record MediaPlayerChoice(string Id, string Label);
record MediaOverview(MediaState? Playback, MediaPlayerChoice[] Players, string? Selected);
record MediaProgress(double Position, double Start, double End, double Min, double Max, bool CanSeek, double Rate);
record MediaState(string? Title, string? Artist, string Source, string Status, List<string> Actions, MediaProgress? Progress,
    string? Album, string TrackKey, bool HasArtwork, string PlayerLabel);
record MediaSeek(double? Position, string? TrackKey);
