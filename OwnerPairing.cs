using System.Security.Cryptography;
using System.Text;

sealed class OwnerPairing
{
    private readonly object gate = new();
    private string code = "";
    private DateTimeOffset expires;

    public string Current()
    {
        lock (gate)
        {
            if (expires <= DateTimeOffset.UtcNow) Renew();
            return code;
        }
    }

    public bool Accepts(string? supplied)
    {
        if (supplied is not { Length: 8 } || !supplied.All(char.IsAsciiDigit)) return false;
        lock (gate)
            return expires > DateTimeOffset.UtcNow &&
                CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(supplied), Encoding.ASCII.GetBytes(code));
    }

    public void Rotate()
    {
        lock (gate) Renew();
    }

    private void Renew()
    {
        string next;
        do { next = RandomNumberGenerator.GetInt32(100_000_000).ToString("D8"); }
        while (next == code);
        code = next;
        expires = DateTimeOffset.UtcNow.AddMinutes(10);
    }
}
