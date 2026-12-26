using Microsoft.AspNetCore.Http.HttpResults;

sealed class PhotoTransfer(string directory, ChatStore chats, ILogger<PhotoTransfer> logger)
{
    public const long MaxPhoto = 12 * 1024 * 1024;
    private const long MaxStorage = 512 * 1024 * 1024;
    private readonly SemaphoreSlim uploads = new(1);

    public async Task<IResult> UploadAsync(HttpContext context, Guid device, bool fromPc)
    {
        if (!context.Request.HasFormContentType) return Problem("Choose a photo first.", 400);
        try
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var photo = form.Files.GetFile("photo");
            if (form.Files.Count != 1 || photo is null || photo.Length is <= 0 or > MaxPhoto ||
                !Guid.TryParseExact(form["id"], "N", out var messageId))
                return Problem("Choose one photo up to 12 MB.", 400);

            await using var input = photo.OpenReadStream();
            var header = new byte[16];
            var count = await input.ReadAtLeastAsync(header, header.Length, false, context.RequestAborted);
            var format = PhotoFormat(header.AsSpan(0, count));
            if (format is null) return Problem("Choose a JPEG, PNG, WebP, GIF, HEIC or AVIF photo.", 400);
            input.Position = 0;

            var name = Path.GetFileNameWithoutExtension(photo.FileName);
            name = new string(name.Where(character => !char.IsControl(character)).Take(75).ToArray()).Trim();
            name = (name.Length > 0 ? name : "Photo") + format.Value.Extension;

            await uploads.WaitAsync(context.RequestAborted);
            try
            {
                if (chats.GetMessages(device)?.FirstOrDefault(message => message.Id == messageId) is { } existing)
                    return existing.FromPc == fromPc && existing.Photo is not null ? Results.NoContent() :
                        Problem("Choose the photo again before retrying.", 409);
                Directory.CreateDirectory(directory);
                RemoveOrphanedPhotos();
                var used = new DirectoryInfo(directory).EnumerateFiles().Sum(file => file.Length);
                if (used + photo.Length > MaxStorage)
                    return Problem("The PC Remote photo folder is full.", 507);

                var attachment = new PhotoAttachment(Guid.NewGuid(), format.Value.Type, format.Value.Extension);
                var path = FilePath(attachment);
                var saved = false;
                try
                {
                    await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                        await input.CopyToAsync(output, context.RequestAborted);
                    var result = chats.Append(device, new ChatMessage(messageId, name, fromPc, DateTimeOffset.UtcNow, attachment));
                    saved = result is NoContent;
                    return result;
                }
                finally
                {
                    if (!saved) File.Delete(path);
                }
            }
            finally { uploads.Release(); }
        }
        catch (InvalidDataException) { return Problem("The photo upload could not be read.", 400); }
        catch (BadHttpRequestException error) when (error.StatusCode == 413) { return Problem("Choose a photo up to 12 MB.", 413); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not save shared photo");
            return Problem("The PC could not save the photo.", 503);
        }
    }

    public async Task<IResult> DeleteAsync(Guid? device, Guid? message, CancellationToken cancellationToken)
    {
        await uploads.WaitAsync(cancellationToken);
        try
        {
            var result = chats.DeleteMessages(device, message);
            if (result is not NoContent) return result;
            return Results.Ok(new { cleanupPending = !RemoveOrphanedPhotos() });
        }
        finally { uploads.Release(); }
    }

    private bool RemoveOrphanedPhotos()
    {
        var referenced = chats.ReferencedPhotos();
        if (referenced is null) return false;
        var cleaned = true;
        try
        {
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
            {
                if (file.Extension is not (".jpg" or ".png" or ".gif" or ".webp" or ".avif" or ".heic") ||
                    !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var stored) ||
                    referenced.Contains(stored)) continue;
                try { file.Delete(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(error, "Could not remove an unused chat photo");
                    cleaned = false;
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(error, "Could not check the chat photo folder");
            return false;
        }
        return cleaned;
    }

    public IResult Download(Guid device, Guid id, bool download)
    {
        var message = chats.GetMessages(device)?.FirstOrDefault(entry => entry.Id == id);
        if (message?.Photo is not { } photo) return Results.NotFound();
        try
        {
            var stream = new FileStream(FilePath(photo), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Results.File(stream, photo.Type, fileDownloadName: download ? message.Text : null);
        }
        catch (FileNotFoundException) { return Results.NotFound(); }
        catch (DirectoryNotFoundException) { return Results.NotFound(); }
    }

    private string FilePath(PhotoAttachment photo) => Path.Combine(directory, photo.Id.ToString("N") + photo.Extension);

    private static IResult Problem(string message, int status) => Results.Json(new { message }, statusCode: status);

    private static (string Type, string Extension)? PhotoFormat(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return ("image/jpeg", ".jpg");
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })) return ("image/png", ".png");
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return ("image/gif", ".gif");
        if (bytes.Length < 12) return null;
        if (bytes.StartsWith("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8)) return ("image/webp", ".webp");
        if (!bytes[4..8].SequenceEqual("ftyp"u8)) return null;
        var brand = bytes[8..12];
        if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8)) return ("image/avif", ".avif");
        if (brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8) || brand.SequenceEqual("mif1"u8))
            return ("image/heic", ".heic");
        return null;
    }
}
