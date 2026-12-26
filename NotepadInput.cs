using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

static class NotepadInput
{
    private const uint ReplaceSelection = 0x00C2;
    private const uint AbortIfHung = 0x0002;
    private const int WindowStyle = -16;
    private const int ReadOnlyStyle = 0x0800;
    private const string FocusMessage = "Open one Notepad window or click the document you want to type in, then try again.";

    public static string? Insert(string? text)
    {
        if (text is null or { Length: 0 or > 600 } || text.Contains('\0'))
            return "Enter up to 600 characters of text.";

        var editor = FindEditor();
        if (editor == 0) return FocusMessage;
        if ((GetWindowLongW(editor, WindowStyle) & ReadOnlyStyle) != 0)
            return "This Notepad document is read-only.";

        var normalized = text.ReplaceLineEndings("\r\n");
        return SendMessageTimeoutW(editor, ReplaceSelection, 1, normalized, AbortIfHung, 1500, out _) != 0
            ? null
            : "Windows could not insert the text. Check the Notepad document before trying again.";
    }

    private static nint FindEditor()
    {
        var foreground = GetForegroundWindow();
        if (IsNotepadWindow(foreground, out var thread))
        {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (GetGUIThreadInfo(thread, ref info) && IsChild(foreground, info.Focus) && IsDocument(foreground, info.Focus))
                return info.Focus;
            return FindVisibleEditor(foreground);
        }

        var windows = new List<nint>();
        EnumWindows((window, parameter) =>
        {
            if (IsWindowVisible(window) && IsNotepadWindow(window, out _)) windows.Add(window);
            return windows.Count < 2;
        }, 0);
        return windows.Count == 1 ? FindVisibleEditor(windows[0]) : 0;
    }

    private static nint FindVisibleEditor(nint window)
    {
        var editors = new List<nint>();
        EnumChildWindows(window, (child, _) =>
        {
            if (IsWindowVisible(child) && IsDocument(window, child)) editors.Add(child);
            return editors.Count < 2;
        }, 0);
        return editors.Count == 1 ? editors[0] : 0;
    }

    private static bool IsNotepadWindow(nint window, out uint thread)
    {
        thread = 0;
        if (window == 0 || ClassName(window) != "Notepad") return false;
        thread = GetWindowThreadProcessId(window, out var processId);
        if (thread == 0) return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool IsDocument(nint window, nint focus)
    {
        var editorClass = ClassName(focus);
        return editorClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
            (editorClass == "Edit" && GetParent(focus) == window);
    }

    private static string ClassName(nint window)
    {
        var name = new StringBuilder(128);
        GetClassNameW(window, name, name.Capacity);
        return name.ToString();
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindow(nint window, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindow callback, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint parent, EnumWindow callback, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetParent(nint window);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder className, int capacity);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, string text,
        uint flags, uint timeout, out nuint result);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }
}
