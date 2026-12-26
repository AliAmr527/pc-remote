using System.Text.Json;

sealed class ChatStore
{
    private static readonly TimeSpan OnlineWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object gate = new();
    private readonly string file;
    private readonly ILogger<ChatStore> logger;
    private readonly Dictionary<Guid, ChatDevice> devices = [];
    private readonly HashSet<Guid> activeDevices = [];
    private readonly bool loadFailed;
    private DateTimeOffset saveAttempt = DateTimeOffset.MinValue;

    public ChatStore(string file, ILogger<ChatStore> logger)
    {
        this.file = file;
        this.logger = logger;
        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<Guid, ChatDevice>>(File.ReadAllText(file), Json);
            devices = saved ?? throw new JsonException("Missing conversations.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogError(error, "Could not load PC Remote conversations");
            loadFailed = true;
        }
    }

    public Guid? Observe(Guid id, string address, string userAgent)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            var known = devices.TryGetValue(id, out var device);
            device ??= new ChatDevice(DeviceLabel(userAgent), address, now, []);
            if (device.Revoked) return null;
            devices[id] = device with { Address = address, LastSeen = now };
            activeDevices.Add(id);
            if (!known || now - saveAttempt >= SaveInterval) Save();
            return device.Messages.LastOrDefault(message => message.FromPc)?.Id;
        }
    }

    public IReadOnlyList<DeviceStatus> ListDevices()
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            return devices.Where(entry => !entry.Value.Revoked).Select(entry => new DeviceStatus(entry.Key, entry.Value.Label, entry.Value.Address,
                    entry.Value.LastSeen, activeDevices.Contains(entry.Key) && now - entry.Value.LastSeen < OnlineWindow))
                .OrderByDescending(device => device.Online).ThenBy(device => device.Label)
                .ThenBy(device => device.Address).ThenBy(device => device.Id).ToArray();
        }
    }

    public ChatMessage[]? GetMessages(Guid deviceId)
    {
        lock (gate) return devices.TryGetValue(deviceId, out var device) && !device.Revoked ? device.Messages : null;
    }

    public bool IsRevoked(Guid deviceId)
    {
        lock (gate) return devices.TryGetValue(deviceId, out var device) && device.Revoked;
    }

    public HashSet<Guid>? ReferencedPhotos()
    {
        lock (gate) return loadFailed ? null : devices.Values.SelectMany(device => device.Messages)
            .Where(message => message.Photo is not null).Select(message => message.Photo!.Id).ToHashSet();
    }

    public bool Rename(Guid deviceId, string label) => ChangeDevice(deviceId, device => device with { Label = label });

    public bool Revoke(Guid deviceId) => ChangeDevice(deviceId, device => device with { Revoked = true });

    private bool ChangeDevice(Guid deviceId, Func<ChatDevice, ChatDevice> change)
    {
        lock (gate)
        {
            if (!devices.TryGetValue(deviceId, out var device) || device.Revoked) return false;
            devices[deviceId] = change(device);
            if (Save()) return true;
            devices[deviceId] = device;
            return false;
        }
    }

    public IResult Send(Guid deviceId, ChatDraft draft, bool fromPc)
    {
        var text = draft.Text?.Trim();
        if (!Guid.TryParseExact(draft.Id, "N", out var messageId) || text is null or { Length: 0 or > 600 })
            return Results.BadRequest(new { message = "Enter a message of 1 to 600 characters." });

        return Append(deviceId, new ChatMessage(messageId, text, fromPc, DateTimeOffset.UtcNow));
    }

    public IResult Append(Guid deviceId, ChatMessage message)
    {
        lock (gate)
        {
            if (!devices.TryGetValue(deviceId, out var device) || device.Revoked)
                return Results.NotFound(new { message = "Open PC Remote on that device first." });
            var existing = device.Messages.FirstOrDefault(item => item.Id == message.Id);
            if (existing is not null)
            {
                return existing.FromPc == message.FromPc && existing.Text == message.Text &&
                    (existing.Photo is null) == (message.Photo is null)
                    ? Results.NoContent()
                    : Results.Conflict(new { message = "Edit the message and try again." });
            }

            devices[deviceId] = device with { Messages = [.. device.Messages.TakeLast(299), message] };
            if (Save()) return Results.NoContent();

            devices[deviceId] = device;
            return Results.Json(new { message = "The PC could not save the message. Try again in a moment." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    public IResult DeleteMessages(Guid? deviceId, Guid? messageId)
    {
        lock (gate)
        {
            if (loadFailed)
                return Results.Json(new { message = "The PC could not read the chat history." }, statusCode: 503);

            Guid[] targets;
            if (deviceId is Guid id)
            {
                if (!devices.TryGetValue(id, out var device) || device.Revoked) return Results.NotFound();
                targets = [id];
            }
            else
            {
                targets = [.. devices.Keys];
            }

            var originals = new Dictionary<Guid, ChatDevice>();
            foreach (var target in targets)
            {
                var device = devices[target];
                ChatMessage[] remaining = messageId.HasValue
                    ? [.. device.Messages.Where(message => message.Id != messageId)]
                    : [];
                if (remaining.Length == device.Messages.Length) continue;
                originals.Add(target, device);
                devices[target] = device with { Messages = remaining };
            }

            if (originals.Count == 0 || Save()) return Results.NoContent();

            foreach (var (target, device) in originals) devices[target] = device;
            return Results.Json(new { message = "The PC could not delete the messages. Try again in a moment." }, statusCode: 503);
        }
    }

    private bool Save()
    {
        if (loadFailed) return false;
        saveAttempt = DateTimeOffset.UtcNow;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(devices, Json));
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not save PC Remote conversations");
            return false;
        }
    }

    private static string DeviceLabel(string userAgent)
    {
        if (userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase)) return "Android";
        if (userAgent.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "Windows browser";
        if (userAgent.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)) return "Mac or iPad";
        return "Web browser";
    }
}

sealed record ChatDevice(string Label, string Address, DateTimeOffset LastSeen, ChatMessage[] Messages, bool Revoked = false);
sealed record ChatMessage(Guid Id, string Text, bool FromPc, DateTimeOffset SentAt, PhotoAttachment? Photo = null);
sealed record PhotoAttachment(Guid Id, string Type, string Extension);
sealed record ChatDraft(string? Id, string? Text);
sealed record DeviceStatus(Guid Id, string Label, string Address, DateTimeOffset LastSeen, bool Online);
