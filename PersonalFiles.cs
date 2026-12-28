using System.ComponentModel;
using System.Diagnostics;

sealed class PersonalFiles(string root, string dataDirectory, PersonalIndex index, ILogger<PersonalFiles> logger)
{
    public const long MaxFile = 10_000_000_000;
    private const string TooLarge = "Choose a file up to 10 GB.";
    private readonly SemaphoreSlim writes = new(1);

    public bool Available => Directory.Exists(root) && SafeExistingPath(root);
    public string StoragePath => root;

    public async Task<IResult> Upload(HttpContext context, string? supplied)
    {
        if (!Available) return Problem("The PC Remote storage folder is unavailable.", 503);
        if (context.Request.ContentLength is > MaxFile) return Problem(TooLarge, 413);
        if (context.Request.ContentLength == 0) return Problem("Choose a file with content.", 400);
        var name = CleanName(supplied);
        if (name.Length == 0) return Problem("Choose a file with a name.", 400);
        var extension = Extension(name);
        var id = Guid.NewGuid();
        var path = Path.Combine(root, id.ToString("N") + extension);
        var temporary = path + ".upload";
        try
        {
            long size = 0;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
                {
                    size += read;
                    if (size > MaxFile) return Problem(TooLarge, 413);
                    await output.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
                }
            }
            if (size == 0) return Problem("Choose a file with content.", 400);
            await writes.WaitAsync(context.RequestAborted);
            try
            {
                context.RequestAborted.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                var file = new StoredFile(id, name, extension, size, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                try { index.AddFile(file); }
                catch { TryDelete(path); throw; }
                return Results.Ok(file);
            }
            finally { writes.Release(); }
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413) { return Problem(TooLarge, 413); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not store a personal file");
            return Problem("Could not save the file on the PC.", 503);
        }
        finally { TryDelete(temporary); }
    }

    public IResult Read(Guid id, bool preview)
    {
        var file = index.File(id);
        var path = file is null ? null : ManagedPath(file);
        return path is null ? Results.NotFound() : Serve(path, file!.Name, preview);
    }

    public IResult Open(Guid id)
    {
        var file = index.File(id);
        var path = file is null ? null : ManagedPath(file);
        return path is null ? Results.NotFound() : OpenDocument(path, file!.Name);
    }

    public async Task<IResult> Remove(Guid id)
    {
        await writes.WaitAsync();
        try
        {
            var file = index.File(id);
            var path = file is null ? null : ManagedPath(file);
            if (path is null) return Results.NotFound();
            var temporary = path + ".removed";
            try
            {
                File.Move(path, temporary);
                try { index.DeleteFile(id); }
                catch { File.Move(temporary, path); throw; }
                TryDelete(temporary);
                return Results.NoContent();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Could not remove personal file");
                return Problem("The PC could not remove the file.", 503);
            }
        }
        finally { writes.Release(); }
    }

    private string? ManagedPath(StoredFile file)
    {
        if (!Available || file.Extension != Extension(file.Name)) return null;
        var path = Path.Combine(root, file.Id.ToString("N") + file.Extension);
        return File.Exists(path) && SafeExistingPath(path) ? path : null;
    }

    public IResult ApproveFolder(FolderDraft draft)
    {
        try
        {
            var name = draft.Label?.Trim();
            var given = draft.Path?.Trim();
            if (name is null or { Length: 0 or > 60 } || given is null or { Length: 0 or > 500 } ||
                given.Length < 4 || !char.IsAsciiLetter(given[0]) || given[1] != ':' || given[2] != '\\')
                return Problem("Enter a name and an absolute local folder path.", 400);
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(given));
            var volume = Path.GetPathRoot(path)!;
            if (path == volume || new DriveInfo(volume).DriveType != DriveType.Fixed ||
                IsSensitiveFolder(path) || !Directory.Exists(path) || !SafeExistingPath(path))
                return Problem("Choose a specific regular folder on a local drive.", 400);
            index.AddFolder(name, path);
            return Results.NoContent();
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not approve a shelf folder");
            return Problem("Could not add that folder.", 400);
        }
    }

    public IResult Browse(Guid id, string? relative, int page)
    {
        var path = ShelfPath(id, relative);
        if (path is null || !Directory.Exists(path)) return Results.NotFound();
        try
        {
            var entries = new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions
                { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true })
                .Select(item => new ShelfEntry(item.Name, item is DirectoryInfo, item is FileInfo file ? file.Length : null,
                    PreviewType(item.Name) is not null)).OrderByDescending(item => item.Directory)
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Skip(page * PersonalIndex.PageSize).Take(PersonalIndex.PageSize + 1).ToArray();
            return Results.Ok(new { entries = entries.Take(PersonalIndex.PageSize), more = entries.Length > PersonalIndex.PageSize });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Results.NotFound(); }
    }

    public IResult ReadShelf(Guid id, string? relative, bool preview, bool open)
    {
        var path = ShelfPath(id, relative);
        if (path is null || !File.Exists(path)) return Results.NotFound();
        return open ? OpenDocument(path, Path.GetFileName(path)) : Serve(path, Path.GetFileName(path), preview);
    }

    private string? ShelfPath(Guid id, string? relative)
    {
        var folder = index.Folders().FirstOrDefault(item => item.Id == id);
        if (folder is null || IsSensitiveFolder(folder.Path) || !SafeExistingPath(folder.Path)) return null;
        if (string.IsNullOrEmpty(relative)) return folder.Path;
        if (relative.Length > 900) return null;
        var names = relative.Split('/');
        if (names.Any(name => name.Length is 0 or > 255 || name is "." or ".." ||
            name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
        var path = Path.GetFullPath(Path.Combine(folder.Path, Path.Combine(names)));
        return path.StartsWith(folder.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            !IsSensitiveFolder(path) && SafeExistingPath(path) && ShelfVisible(folder.Path, names) ? path : null;
    }

    private static bool ShelfVisible(string root, string[] names)
    {
        var current = root;
        try
        {
            foreach (var name in names)
            {
                current = Path.Combine(current, name);
                if ((File.GetAttributes(current) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool IsSensitiveFolder(string path)
    {
        var sensitive = new[] { Path.TrimEndingDirectorySeparator(dataDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh") };
        return sensitive.Any(folder => folder.Length > 0 && (path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool SafeExistingPath(string path)
    {
        try
        {
            var current = Path.TrimEndingDirectorySeparator(path);
            while (true)
            {
                var flags = File.GetAttributes(current);
                if ((flags & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0) return false;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent)) return true;
                current = parent;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { logger.LogWarning(error, "Could not clear an incomplete personal file"); }
    }

    private static string CleanName(string? supplied) => new string((supplied ?? "")
        .Where(character => !char.IsControl(character) && !Path.GetInvalidFileNameChars().Contains(character)).Take(160).ToArray()).Trim(' ', '.');

    private static string Extension(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension.Length is >= 2 and <= 12 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : ".bin";
    }

    private static string? PreviewType(string name) => Extension(name) switch
    {
        ".pdf" => "application/pdf", ".png" => "image/png", ".jpeg" or ".jpg" => "image/jpeg", ".gif" => "image/gif",
        ".webp" => "image/webp", ".avif" => "image/avif", ".txt" or ".log" or ".csv" or ".md" or ".json" => "text/plain; charset=utf-8",
        ".mp4" => "video/mp4", ".mp3" => "audio/mpeg", _ => null
    };

    private static IResult Serve(string path, string name, bool preview)
    {
        var type = preview ? PreviewType(name) : null;
        return Results.File(path, type ?? "application/octet-stream", fileDownloadName: type is null ? name : null, enableRangeProcessing: true);
    }

    private static IResult OpenDocument(string path, string name)
    {
        if (PreviewType(name) is null) return Problem("Download this file to choose how to open it.", 400);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
            return Results.NoContent();
        }
        catch (Win32Exception) { return Problem("Windows could not open the file.", 409); }
    }

    public static IResult Problem(string message, int status) => Results.Json(new { message }, statusCode: status);
}

record FolderDraft(string? Label, string? Path);
record ShelfEntry(string Name, bool Directory, long? Bytes, bool Preview);
record ShelfTarget(string? Path);
