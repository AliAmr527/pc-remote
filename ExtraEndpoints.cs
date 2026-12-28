using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

static class ExtraEndpoints
{
    public static void MapExtra(this RouteGroupBuilder routes, bool pcOnly)
    {
        var more = routes.MapGroup("/extra");
        more.MapGet("/desktop", (PersonalIndex index, PcActions pc) => Results.Ok(new
        {
            desktop = DesktopTools.State(index, pc),
            layouts = index.Layouts().Select(layout => new { layout.Id, layout.Label, windows = layout.Windows.Length })
        }));
        more.MapPost("/desktop/peek/{monitor:int}", (int monitor) => DesktopTools.Peek(monitor)).RequireRateLimiting("peek");
        more.MapPost("/desktop/focus/{id}", (string id) => Outcome(DesktopTools.Focus(id)));
        more.MapPost("/desktop/context", (ContextRequest request, PersonalIndex index, PcActions pc) => Outcome(DesktopTools.ContextAction(request, index, pc)));
        more.MapPost("/layouts/{id:guid}/restore", (Guid id, PersonalIndex index, PcActions pc) => DesktopTools.Restore(id, index, pc));
        more.MapGet("/mixer", (AudioMixer mixer) => Results.Ok(mixer.Read()));
        more.MapPost("/mixer/channel", (ChannelDraft draft, AudioMixer mixer) => Outcome(mixer.SetChannel(draft)));
        more.MapPost("/mixer/output", (OutputDraft draft, AudioMixer mixer) => Outcome(mixer.SetOutput(draft.Id)));
        more.MapGet("/timers", (RemoteTimers timers) => Results.Ok(timers.Status()));
        more.MapPost("/timers/{kind}", (string kind, TimerDraft draft, RemoteTimers timers) => Outcome(timers.Set(kind, draft.Minutes)));

        var personal = more.MapGroup("/personal");
        personal.MapGet("/notes", (string? q, int? page, PersonalIndex index) => Results.Ok(Page(index.Notes(Limit(q), PageNumber(page)))));
        personal.MapGet("/notes/{id:guid}", (Guid id, PersonalIndex index) => index.Note(id) is { } note ? Results.Ok(note) : Results.NotFound());
        personal.MapPost("/notes", (NoteDraft draft, PersonalIndex index) => SaveNote(null, draft, index))
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
        personal.MapPost("/notes/{id:guid}", (Guid id, NoteDraft draft, PersonalIndex index) => SaveNote(id, draft, index))
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
        personal.MapPost("/notes/{id:guid}/remove", (Guid id, NoteDraft draft, PersonalIndex index) => index.DeleteNote(id, draft.Revision)
            ? Results.NoContent() : PersonalFiles.Problem("This note changed on another device. Reload it first.", 409));

        personal.MapGet("/files", (string? q, int? page, PersonalIndex index, PersonalFiles files) => Results.Ok(new
        { available = files.Available, location = pcOnly ? files.StoragePath : null, files = Page(index.Files(Limit(q), PageNumber(page))) }));
        personal.MapPost("/files", (HttpContext context, string? name, PersonalFiles files) => files.Upload(context, name))
            .WithMetadata(new RequestSizeLimitAttribute(PersonalFiles.MaxFile))
            .RequireRateLimiting("file-uploads");
        string Owner(HttpContext context) => pcOnly ? "pc" : context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        personal.MapPost("/uploads/{id:guid}", (Guid id, ResumeDraft draft, HttpContext context, PersonalFiles files) =>
            files.BeginUpload(id, Owner(context), draft, context.RequestAborted))
            .WithMetadata(new RequestSizeLimitAttribute(8192));
        personal.MapPost("/uploads/{id:guid}/chunk", (Guid id, long offset, HttpContext context, PersonalFiles files) =>
            files.AppendUpload(context, id, Owner(context), offset))
            .WithMetadata(new RequestSizeLimitAttribute(PersonalFiles.ChunkSize)).RequireRateLimiting("file-uploads");
        personal.MapPost("/uploads/{id:guid}/cancel", (Guid id, HttpContext context, PersonalFiles files) =>
            files.CancelUpload(id, Owner(context))).WithMetadata(new RequestSizeLimitAttribute(8192));
        personal.MapGet("/files/{id:guid}", (Guid id, bool? preview, PersonalFiles files) => files.Read(id, preview == true));
        personal.MapPost("/files/{id:guid}/open", (Guid id, PersonalFiles files) => files.Open(id));
        personal.MapPost("/files/{id:guid}/remove", (Guid id, PersonalFiles files) => files.Remove(id));

        personal.MapGet("/shelf", (PersonalIndex index) => Results.Ok(pcOnly ? index.Folders().Select(folder => new { folder.Id, folder.Label, path = (string?)folder.Path }) :
            index.Folders().Select(folder => new { folder.Id, folder.Label, path = (string?)null })));
        personal.MapGet("/shelf/{id:guid}", (Guid id, string? path, int? page, PersonalFiles files) => files.Browse(id, path, PageNumber(page)));
        personal.MapGet("/shelf/{id:guid}/file", (Guid id, string? path, bool? preview, PersonalFiles files) => files.ReadShelf(id, path, preview == true, open: false));
        personal.MapPost("/shelf/{id:guid}/open", (Guid id, ShelfTarget request, PersonalFiles files) => files.ReadShelf(id, request.Path, preview: false, open: true));

        if (!pcOnly) return;
        more.MapGet("/app-controls", (PersonalIndex index) => Results.Ok(index.AppControls()));
        more.MapPost("/app-controls", (AppControlProfile draft, PersonalIndex index, PcActions pc) =>
        {
            if (draft.App is not { Length: > 0 and <= 80 } || draft.App.Any(char.IsControl) ||
                draft.Commands is not { Length: <= 12 }) return Outcome("Choose an app and up to 12 commands.");
            var (commands, _) = pc.ReadCommands();
            if (draft.Commands.Any(id => !commands.Any(command => command.Id == id))) return Outcome("One of those commands is no longer available.");
            index.SaveAppControls(draft.App, draft.Commands.Distinct().ToArray());
            return Results.NoContent();
        });
        more.MapGet("/commands", (PcActions pc) => Results.Ok(pc.ReadCommands().Commands.Select(command => new { command.Id, command.Label })));
        more.MapPost("/layouts", (LayoutDraft draft, PersonalIndex index, PcActions pc) => Outcome(DesktopTools.Capture(draft, index, pc)))
            .WithMetadata(new RequestSizeLimitAttribute(32 * 1024));
        more.MapPost("/layouts/{id:guid}/remove", (Guid id, PersonalIndex index) => { index.RemoveLayout(id); return Results.NoContent(); });
        personal.MapPost("/shelf", (FolderDraft draft, PersonalFiles files) => files.ApproveFolder(draft));
        personal.MapPost("/shelf/{id:guid}/remove", (Guid id, PersonalIndex index) => { index.RemoveFolder(id); return Results.NoContent(); });
        more.MapGet("/guest", (GuestAccess guests) => Results.Ok(guests.Status()));
        more.MapPost("/guest", (GuestDraft draft, GuestAccess guests) => Results.Ok(guests.Create(draft.Minutes)));
        more.MapPost("/guest/end", (GuestAccess guests) => { guests.End(); return Results.NoContent(); });
    }

    public static void MapGuest(this WebApplication app)
    {
        app.MapPost("/api/guest/pair", (HttpContext context, Pairing request, GuestAccess guests) =>
        {
            if (guests.Redeem(request.Code) is not { } session) return PersonalFiles.Problem("This guest code is invalid, used, or expired.", 401);
            context.Response.Cookies.Append(GuestAccess.Cookie, session.Token, new CookieOptions
            { Path = "/api/guest", SameSite = SameSiteMode.Strict, HttpOnly = true, Expires = session.Expires });
            return Results.NoContent();
        }).RequireRateLimiting("guest-pairing");

        var guest = app.MapGroup("/api/guest");
        guest.AddEndpointFilter((context, next) => context.HttpContext.RequestServices.GetRequiredService<GuestAccess>()
            .Active(context.HttpContext.Request.Cookies[GuestAccess.Cookie]) ? next(context) : ValueTask.FromResult<object?>(Results.Unauthorized()));
        guest.MapGet("/status", (VolumeControl volume) => Results.Ok(volume.GetState()));
        guest.MapPost("/media/{action}", async (string action, MediaControl media) =>
        {
            if (action is not ("play" or "pause")) return Results.NotFound();
            try { return Outcome(await media.ApplyAsync(action)); }
            catch { return PersonalFiles.Problem("Windows media controls are unavailable.", 409); }
        });
        guest.MapPost("/volume/{action}", (string action, VolumeControl volume, RemoteSettings settings) => action is "up" or "down" or "mute" ?
            Outcome(volume.Apply(action, stepPercent: settings.Read().Preferences.VolumeStep)) : Results.NotFound());
    }

    private static IResult SaveNote(Guid? id, NoteDraft draft, PersonalIndex index)
    {
        var title = draft.Title?.Trim();
        var body = draft.Body ?? "";
        if (title is { Length: > 120 } || body.Length > 20_000 || title?.Contains('\0') == true || body.Contains('\0'))
            return PersonalFiles.Problem("Use a title up to 120 characters and note text up to 20,000 characters.", 400);
        if (draft.Photo is { } photo && index.File(photo)?.Extension is not (".png" or ".jpg" or ".jpeg" or ".heic" or ".heif" or ".webp" or ".avif" or ".gif"))
            return PersonalFiles.Problem("Choose a saved photo to attach.", 400);
        return index.SaveNote(id, string.IsNullOrEmpty(title) ? "Untitled" : title, body, draft.Revision, draft.Photo) is { } saved
            ? Results.Ok(saved) : PersonalFiles.Problem("This note changed on another device. Reload it or save your draft as a new note.", 409);
    }

    private static object Page<T>(List<T> items) => new { items = items.Take(PersonalIndex.PageSize), more = items.Count > PersonalIndex.PageSize };
    private static int PageNumber(int? page) => Math.Clamp(page ?? 0, 0, 10000);
    private static string? Limit(string? value) => value is { Length: > 120 } ? value[..120] : value;
    private static IResult Outcome(string? error) => error is null ? Results.NoContent() : PersonalFiles.Problem(error, 409);
}
