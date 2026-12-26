using System.Runtime.InteropServices;

static class DesktopInput
{
    private static readonly IReadOnlyDictionary<string, ushort> Keys = new Dictionary<string, ushort>
    {
        ["backspace"] = 0x08, ["tab"] = 0x09, ["enter"] = 0x0D, ["escape"] = 0x1B,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28, ["delete"] = 0x2E
    };

    public static string? Apply(DesktopInputRequest request)
    {
        Input[] events;
        switch (request.Action)
        {
            case "move" when request.X is >= -512 and <= 512 && request.Y is >= -512 and <= 512:
                events = [Mouse(0x0001, request.X, request.Y)];
                break;
            case "scroll" when request.Y is >= -720 and <= 720:
                events = [Mouse(0x0800, data: request.Y)];
                break;
            case "click" or "double" or "right-click":
                var down = request.Action == "right-click" ? 0x0008u : 0x0002u;
                events = request.Action == "double"
                    ? [Mouse(down), Mouse(down << 1), Mouse(down), Mouse(down << 1)]
                    : [Mouse(down), Mouse(down << 1)];
                break;
            case "key" when request.Key is { } key && Keys.TryGetValue(key, out var virtualKey):
                events = [Key(virtualKey), Key(virtualKey, release: true)];
                break;
            case "text" when request.Text is { Length: > 0 and <= 600 } text &&
                !text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')):
                events = text.ReplaceLineEndings("\n").SelectMany(character => character switch
                {
                    '\n' => new[] { Key(0x0D), Key(0x0D, release: true) },
                    '\t' => new[] { Key(0x09), Key(0x09, release: true) },
                    _ => [Key(0, character), Key(0, character, release: true)]
                }).ToArray();
                break;
            default:
                return "That keyboard or trackpad action is unavailable.";
        }

        return Send(events);
    }

    public static string? Shortcut(params ushort[] keys) => Send([
        .. keys.Select(value => Key(value)), .. keys.Reverse().Select(value => Key(value, release: true))]);

    private static string? Send(Input[] events) => SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length
        ? null : "Windows did not accept input. Unlock the PC and use a normal desktop window.";

    private static Input Mouse(uint flags, int x = 0, int y = 0, int data = 0) => new()
    {
        Data = new InputData { Mouse = new MouseInput { X = x, Y = y, Flags = flags, Data = data } }
    };

    private static Input Key(ushort virtualKey, ushort character = 0, bool release = false) => new()
    {
        Type = 1,
        Data = new InputData { Keyboard = new KeyboardInput
        {
            VirtualKey = virtualKey, Scan = character,
            Flags = (virtualKey == 0 ? 0x0004u : virtualKey is >= 0x25 and <= 0x28 or 0x2E ? 0x0001u : 0u) |
                (release ? 0x0002u : 0u)
        } }
    };

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint SendInput(uint count, [In] Input[] input, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputData Data; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y, Data; public uint Flags, Time; public nuint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Extra; }
}

record DesktopInputRequest(string? Action, int X, int Y, string? Key, string? Text);
