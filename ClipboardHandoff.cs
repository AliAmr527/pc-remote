sealed class ClipboardHandoff
{
    private readonly object gate = new();
    private readonly Dictionary<(Guid Device, bool FromPc), ClipboardItem> items = [];

    public ClipboardItem? Read(Guid device, bool fromPc)
    {
        lock (gate)
        {
            RemoveExpired();
            return items.GetValueOrDefault((device, fromPc));
        }
    }

    public string? Send(Guid device, bool fromPc, string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 20_000 || text.Contains('\0'))
            return "Paste text up to 20,000 characters.";
        lock (gate)
        {
            RemoveExpired();
            if (items.Count >= 100 && !items.ContainsKey((device, fromPc)))
                return "The clipboard is busy. Try again when older items expire.";
            items[(device, fromPc)] = new ClipboardItem(text, DateTimeOffset.UtcNow.AddMinutes(15));
        }
        return null;
    }

    public void Revoke(Guid device)
    {
        lock (gate)
        {
            items.Remove((device, false));
            items.Remove((device, true));
        }
    }

    private void RemoveExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in items.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToArray())
            items.Remove(key);
    }
}

record ClipboardItem(string Text, DateTimeOffset ExpiresAt);
record ClipboardDraft(string? Text);
