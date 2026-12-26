using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

sealed class PcActions(string root)
{
    private const string InvalidConfig = "Check commands.json on your PC for missing or invalid fields.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private long restartAvailableAt;

    public (Command[] Commands, string? Error) ReadCommands()
    {
        try
        {
            var commands = JsonSerializer.Deserialize<Command[]>(
                File.ReadAllText(Path.Combine(root, "commands.json")), JsonOptions);
            if (commands is null || commands.Any(command => !IsValid(command)) ||
                commands.Select(command => command.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != commands.Length)
                return ([], InvalidConfig);
            return (commands, null);
        }
        catch (FileNotFoundException) { return ([], null); }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return ([], InvalidConfig);
        }
    }

    public string? Run(string id)
    {
        var (commands, error) = ReadCommands();
        if (error is not null) return error;
        var command = commands.FirstOrDefault(command => command.Id == id);
        if (command is null) return "That command is no longer configured.";

        try
        {
            var executable = command.Executable.Replace("%SystemRoot%", Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                StringComparison.OrdinalIgnoreCase);
            executable = Path.GetFullPath(executable, root);
            if (!File.Exists(executable)) return "The command’s executable could not be found on your PC.";

            using var process = Start(executable, command.Arguments ?? [], Path.GetDirectoryName(executable)!);
            return process is null ? "Windows could not start that command." : null;
        }
        catch (Exception failure) when (failure is Win32Exception or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return "Windows could not start that command. Check its settings on the PC.";
        }
    }

    public async Task<string?> RestartAsync()
    {
        var now = Environment.TickCount64;
        var availableAt = Interlocked.Read(ref restartAvailableAt);
        if (now < availableAt || Interlocked.CompareExchange(ref restartAvailableAt, now + 15_000, availableAt) != availableAt)
            return "A restart was just requested. Check your PC before retrying.";

        try
        {
            var system = Environment.SystemDirectory;
            using var process = Start(Path.Combine(system, "shutdown.exe"), ["/r", "/t", "0"], system);
            if (process is not null)
            {
                await process.WaitForExitAsync();
                if (process.ExitCode == 0) return null;
            }
        }
        catch (Win32Exception) { }

        Interlocked.Exchange(ref restartAvailableAt, 0);
        return "Windows could not restart. Check the PC for a prompt or a permissions error.";
    }

    private static bool IsValid(Command? command) => command is not null &&
        command.Id is { Length: > 0 and <= 64 } &&
        command.Id.All(character => char.IsAsciiLetterOrDigit(character) || character == '-') &&
        command.Label is { Length: > 0 and <= 80 } && !string.IsNullOrWhiteSpace(command.Label) &&
        command.Executable is { Length: > 0 } && command.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        (command.Arguments is null || command.Arguments.All(argument => argument is not null));

    private static Process? Start(string executable, string[] arguments, string workingDirectory)
    {
        var settings = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) settings.ArgumentList.Add(argument);
        return Process.Start(settings);
    }
}

sealed record Command(string Id, string Label, string Executable, string[]? Arguments)
{
    public bool OpensNotepad => Path.GetFileName(Executable).Equals("notepad.exe", StringComparison.OrdinalIgnoreCase);
}
