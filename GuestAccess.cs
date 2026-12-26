using System.Security.Cryptography;
using System.Text;

sealed class GuestAccess
{
    public const string Cookie = "PCRemoteGuest";
    private readonly object gate = new();
    private readonly Dictionary<string, DateTimeOffset> sessions = new(StringComparer.Ordinal);
    private Invitation? invitation;

    public object Status()
    {
        lock (gate)
        {
            Clean();
            return new { invitation, sessions = sessions.Count };
        }
    }

    public Invitation Create(int minutes)
    {
        lock (gate)
        {
            invitation = new Invitation(RandomNumberGenerator.GetInt32(100_000_000).ToString("D8"),
                DateTimeOffset.UtcNow.AddMinutes(5), Math.Clamp(minutes, 15, 720));
            return invitation;
        }
    }

    public (string Token, DateTimeOffset Expires)? Redeem(string? code)
    {
        lock (gate)
        {
            Clean();
            if (code is not { Length: 8 } || invitation is not { } pending || sessions.Count >= 20 ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(pending.Code))) return null;
            var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var expires = DateTimeOffset.UtcNow.AddMinutes(pending.Minutes);
            sessions.Add(key, expires);
            invitation = null;
            return (key, expires);
        }
    }

    public bool Active(string? token)
    {
        lock (gate) { Clean(); return token is { Length: 64 } && sessions.ContainsKey(token); }
    }

    public void End()
    {
        lock (gate) { sessions.Clear(); invitation = null; }
    }

    private void Clean()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in sessions.Where(entry => entry.Value <= now).ToArray()) sessions.Remove(entry.Key);
        if (invitation?.Expires <= now) invitation = null;
    }
}

record Invitation(string Code, DateTimeOffset Expires, int Minutes);
record GuestDraft(int Minutes);
