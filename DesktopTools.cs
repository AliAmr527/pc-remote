using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class DesktopTools
{
    private static readonly ContextButton[] Slides = [new("Previous", "previous"), new("Next", "next"),
        new("Start show", "start"), new("Black screen", "black"), new("End show", "escape")];
    private static readonly ContextButton[] Browser = [new("Back", "back"), new("Forward", "forward"),
        new("Address bar", "address"), new("Full screen", "fullscreen")];
    private static readonly ContextButton[] Player = [new("Play / pause", "toggle"), new("Full screen", "fullscreen")];

    public static object State(PersonalIndex index, PcActions pc)
    {
        var windows = List();
        var active = windows.FirstOrDefault(window => window.Handle == GetForegroundWindow());
        return new
        {
            windows = windows.Select(window => new { window.Id, window.App, window.Title }),
            monitors = Screen.AllScreens.Select((screen, index) => new { index, name = $"Display {index + 1}" + (screen.Primary ? " · Main" : "") }),
            context = active is null ? null : new { active.Id, active.App, active.Title, buttons = Buttons(active.App, index, pc) }
        };
    }

    public static IResult Peek(int monitor)
    {
        var screens = Screen.AllScreens;
        if (monitor < 0 || monitor >= screens.Length) return Results.NotFound();
        if (!Environment.UserInteractive || GetForegroundWindow() == 0) return PersonalFiles.Problem("Unlock the PC to view the desktop.", 409);
        try
        {
            var bounds = screens[monitor].Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > 40_000_000)
                return PersonalFiles.Problem("This display cannot be captured.", 409);
            using var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(image)) graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            var scale = Math.Min(1, 1280d / Math.Max(bounds.Width, bounds.Height));
            using var scaled = new Bitmap(image, Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)));
            using var stream = new MemoryStream();
            scaled.Save(stream, ImageFormat.Jpeg);
            return Results.File(stream.ToArray(), "image/jpeg");
        }
        catch (Exception error) when (error is ExternalException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return PersonalFiles.Problem("Windows could not capture this display.", 409); }
    }

    public static string? Focus(string id)
    {
        var window = List().FirstOrDefault(item => item.Id == id);
        if (window is null) return "That window is no longer open.";
        var handle = window.Handle;
        if (IsIconic(handle)) ShowWindowAsync(handle, 9);
        if (SetForegroundWindow(handle) || handle == GetForegroundWindow()) return null;

        var caller = GetCurrentThreadId();
        var foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        PeekMessageW(out _, 0, 0, 0, 0);
        if (foreground != 0 && foreground != caller && AttachThreadInput(caller, foreground, true))
        {
            try
            {
                BringWindowToTop(handle);
                if (SetForegroundWindow(handle) || handle == GetForegroundWindow()) return null;
            }
            finally { AttachThreadInput(caller, foreground, false); }
        }
        return "Windows did not bring that window forward. Check the desktop and try again.";
    }

    public static string? ContextAction(ContextRequest request, PersonalIndex index, PcActions pc)
    {
        var current = List().FirstOrDefault(item => item.Handle == GetForegroundWindow() && item.Id == request.Id);
        if (current is null || !Buttons(current.App, index, pc).Any(button => button.Action == request.Action))
            return "The active app changed. Check the controls and try again.";
        if (request.Action is { } action && action.StartsWith("command:", StringComparison.Ordinal)) return pc.Run(action[8..]);
        return request.Action switch
        {
            "previous" => DesktopInput.Shortcut(0x21), "next" => DesktopInput.Shortcut(0x22),
            "start" => DesktopInput.Shortcut(0x74), "black" => DesktopInput.Shortcut(0x42),
            "escape" => DesktopInput.Shortcut(0x1B), "back" => DesktopInput.Shortcut(0x12, 0x25),
            "forward" => DesktopInput.Shortcut(0x12, 0x27), "address" => DesktopInput.Shortcut(0x11, 0x4C),
            "toggle" => DesktopInput.Shortcut(0x20),
            "fullscreen" when current.App.Equals("vlc", StringComparison.OrdinalIgnoreCase) => DesktopInput.Shortcut(0x46),
            "fullscreen" => DesktopInput.Shortcut(0x7A), _ => "That control is unavailable."
        };
    }

    private static ContextButton[] Buttons(string app, PersonalIndex index, PcActions pc)
    {
        ContextButton[] builtIn = app.ToLowerInvariant() switch
        {
            "powerpnt" => Slides,
            "chrome" or "msedge" or "firefox" or "brave" or "opera" => Browser,
            "vlc" => Player,
            _ => []
        };
        var ids = index.AppCommands(app);
        if (ids.Length == 0) return builtIn;
        var (commands, _) = pc.ReadCommands();
        return [.. builtIn, .. commands.Where(command => ids.Contains(command.Id))
            .Select(command => new ContextButton(command.Label, $"command:{command.Id}"))];
    }

    public static string? Capture(LayoutDraft draft, PersonalIndex index, PcActions pc)
    {
        var label = draft.Label?.Trim();
        if (label is null or { Length: 0 or > 65 } || draft.Windows is not { Length: > 0 and <= 24 })
            return "Give the layout a name and choose one to 24 windows.";
        var picked = draft.Windows.Where(item => item?.Id is { Length: > 0 and <= 80 })
            .GroupBy(item => item.Id).Select(group => group.First()).ToArray();
        var live = List().ToDictionary(window => window.Id);
        var windows = new List<LayoutWindow>();
        var (commands, _) = pc.ReadCommands();
        foreach (var choice in picked)
        {
            if (choice.Id is null || !live.TryGetValue(choice.Id, out var window) || !GetWindowRect(window.Handle, out var box)) continue;
            var command = commands.Any(item => item.Id == choice.Command) ? choice.Command : null;
            windows.Add(new LayoutWindow(window.App, window.Title, box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top,
                IsZoomed(window.Handle), command));
        }
        if (windows.Count == 0) return "The selected windows are no longer available.";
        index.AddLayout(label, windows.ToArray());
        return null;
    }

    public static async Task<IResult> Restore(Guid id, PersonalIndex index, PcActions pc)
    {
        var layout = index.Layouts().FirstOrDefault(item => item.Id == id);
        if (layout is null) return Results.NotFound();
        var used = new HashSet<nint>();
        var started = new HashSet<string>();
        var missing = new List<string>();
        var moved = 0;
        foreach (var entry in layout.Windows)
        {
            var current = FindMatch(entry, used);
            if (current is null && entry.Command is { } command && started.Add(command) && pc.Run(command) is null)
            {
                for (var attempt = 0; attempt < 8 && current is null; attempt++)
                {
                    await Task.Delay(400);
                    current = FindMatch(entry, used);
                }
            }
            if (current is null) { missing.Add(entry.App); continue; }

            used.Add(current.Handle);
            if (IsIconic(current.Handle) || IsZoomed(current.Handle)) ShowWindowAsync(current.Handle, 9);
            var requested = new Rectangle(entry.X, entry.Y, Math.Max(80, entry.Width), Math.Max(60, entry.Height));
            var working = Screen.FromRectangle(requested).WorkingArea;
            var width = Math.Min(working.Width, requested.Width);
            var height = Math.Min(working.Height, requested.Height);
            var x = Math.Clamp(requested.X, working.Left, working.Right - width);
            var y = Math.Clamp(requested.Y, working.Top, working.Bottom - height);
            if (!SetWindowPos(current.Handle, 0, x, y, width, height, 0x0004 | 0x0010 | 0x4000))
            { missing.Add(entry.App); continue; }
            if (entry.Maximized) ShowWindowAsync(current.Handle, 3);
            moved++;
        }
        return Results.Ok(new { moved, missing = missing.Distinct() });
    }

    private static DesktopWindow? FindMatch(LayoutWindow saved, HashSet<nint> used) => List()
        .Where(window => window.App.Equals(saved.App, StringComparison.OrdinalIgnoreCase) && !used.Contains(window.Handle))
        .OrderByDescending(window => window.Title.Equals(saved.Title, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

    private static List<DesktopWindow> List()
    {
        var windows = new List<DesktopWindow>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || GetWindow(handle, 4) != 0 ||
                (DwmGetWindowAttribute(handle, 14, out var cloaked, sizeof(uint)) == 0 && cloaked != 0)) return true;
            var length = GetWindowTextLengthW(handle);
            if (length == 0) return true;
            var title = new StringBuilder(Math.Min(length + 1, 241));
            GetWindowTextW(handle, title, title.Capacity);
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == 0 || pid == Environment.ProcessId) return true;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.ProcessName is "LockApp" or "LogonUI" or "SearchHost" || title.ToString() is "Program Manager") return true;
                windows.Add(new DesktopWindow($"{pid:X}-{handle.ToInt64():X}", handle, process.ProcessName, title.ToString()));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return true;
        }, 0);
        return windows;
    }

    [return: MarshalAs(UnmanagedType.Bool)] private delegate bool EnumWindow(nint window, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool EnumWindows(EnumWindow callback, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool BringWindowToTop(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool AttachThreadInput(uint thread, uint target, bool attach);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool PeekMessageW(out MessageData message, nint window, uint first, uint last, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int length);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll", ExactSpelling = true)] private static extern int DwmGetWindowAttribute(nint window, uint attribute, out uint result, int size);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MessageData { public nint Window; public uint Message; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
}

record DesktopWindow(string Id, nint Handle, string App, string Title);
record ContextButton(string Label, string Action);
record ContextRequest(string? Id, string? Action);
record DesktopLayout(Guid Id, string Label, LayoutWindow[] Windows);
record LayoutWindow(string App, string Title, int X, int Y, int Width, int Height, bool Maximized, string? Command);
record LayoutDraft(string? Label, LayoutChoice[]? Windows);
record LayoutChoice(string? Id, string? Command);
