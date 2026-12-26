using System.ComponentModel;
using System.Diagnostics;

static class SharedLinks
{
    public static bool TryParse(string? text, out Uri? link) => Uri.TryCreate(text, UriKind.Absolute, out link) &&
        link.Scheme is "http" or "https" && link.IsWellFormedOriginalString() &&
        string.IsNullOrEmpty(link.UserInfo) && !string.IsNullOrEmpty(link.Host);

    public static string? Open(string? address)
    {
        if (address is not { Length: > 0 and <= 600 } || !TryParse(address, out var link))
            return "Enter a complete HTTP or HTTPS address.";
        try
        {
            using var process = Process.Start(new ProcessStartInfo(link!.AbsoluteUri) { UseShellExecute = true });
            return null;
        }
        catch (Win32Exception) { return "Windows could not open the link in the default browser."; }
    }
}

record SharedLink(string? Address);
