using System.Text.Json;

sealed class RoutineStore(string file, PcActions pc, VolumeControl volume, MediaControl media, AudioMixer mixer, ILogger<RoutineStore> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object gate = new();
    private readonly SemaphoreSlim runner = new(1);

    public Routine[] List()
    {
        lock (gate) return Read() ?? [];
    }

    public string? Save(Guid? id, RoutineDraft draft)
    {
        var label = draft.Label?.Trim();
        if (label is null or { Length: 0 or > 60 } || draft.Steps is not { Length: > 0 and <= 8 } steps)
            return "Give the routine a name and add one to eight steps.";
        var (commands, _) = pc.ReadCommands();
        if (steps.Any(step => !ValidStep(step, commands))) return "Check each routine step and its settings.";
        lock (gate)
        {
            if (Read() is not { } list) return "Could not read the saved routines.";
            if (id.HasValue && !list.Any(routine => routine.Id == id)) return "That routine is no longer saved.";
            if (!id.HasValue && list.Length >= 30) return "Remove a routine before creating another.";
            var routine = new Routine(id ?? Guid.NewGuid(), label, steps);
            return Write(id.HasValue ? list.Select(item => item.Id == id ? routine : item).ToArray() : [.. list, routine]);
        }
    }

    public string? Remove(Guid id)
    {
        lock (gate)
        {
            if (Read() is not { } list) return "Could not read the saved routines.";
            if (!list.Any(routine => routine.Id == id)) return "That routine is no longer saved.";
            return Write(list.Where(routine => routine.Id != id).ToArray());
        }
    }

    public async Task<string?> RunAsync(Guid id)
    {
        if (!await runner.WaitAsync(0)) return "A routine is already running.";
        try
        {
            var routine = List().FirstOrDefault(item => item.Id == id);
            if (routine is null) return "That routine is no longer saved.";
            for (var index = 0; index < routine.Steps.Length; index++)
            {
                var step = routine.Steps[index];
                var error = step.Action switch
                {
                    "command" => pc.Run(step.Value!),
                    "volume" => volume.Apply("set", int.Parse(step.Value!)),
                    "output" => mixer.SetOutput(step.Value),
                    "mic-mute" => volume.SetMicrophoneMuted(true),
                    "mic-unmute" => volume.SetMicrophoneMuted(false),
                    "play" or "pause" or "next" or "previous" or "stop" => await media.ApplyAsync(step.Action),
                    "wait" => await WaitAsync(int.Parse(step.Value!)),
                    _ => "Unknown step."
                };
                if (error is not null) return $"Step {index + 1} stopped the routine. {error}";
            }
            return null;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "A PC Remote routine could not finish");
            return "The routine could not finish. Earlier steps may already have run.";
        }
        finally { runner.Release(); }
    }

    private static async Task<string?> WaitAsync(int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        return null;
    }

    private static bool ValidStep(RoutineStep? step, Command[] commands) => step?.Action switch
    {
        "command" => commands.Any(command => command.Id == step.Value),
        "volume" => int.TryParse(step.Value, out var level) && level is >= 0 and <= 100,
        "output" => step.Value is { Length: > 0 and <= 500 },
        "wait" => int.TryParse(step.Value, out var seconds) && seconds is >= 1 and <= 5,
        "play" or "pause" or "next" or "previous" or "stop" or "mic-mute" or "mic-unmute" => true,
        _ => false
    };

    private Routine[]? Read()
    {
        try { return JsonSerializer.Deserialize<Routine[]>(File.ReadAllText(file), Json); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "Could not read PC Remote routines");
            return null;
        }
    }

    private string? Write(Routine[] routines)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(routines, Json));
            File.Move(temporary, file, overwrite: true);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not save PC Remote routines");
            return "Could not save routines on the PC.";
        }
    }
}

record Routine(Guid Id, string Label, RoutineStep[] Steps);
record RoutineStep(string Action, string? Value);
record RoutineDraft(string? Label, RoutineStep[]? Steps);
