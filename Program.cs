using System.Net;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);

var openDashboard = args.Contains("--open-dashboard", StringComparer.Ordinal);
var published = File.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [.. args.Where(arg => arg != "--open-dashboard")],
    ContentRootPath = published ? AppContext.BaseDirectory : Directory.GetCurrentDirectory()
});
var options = builder.Configuration.GetSection("PcRemote");
var port = options.GetValue("Port", 8787);
if (port is < 1024 or > 65535) throw new InvalidOperationException("PC Remote requires a port between 1024 and 65535.");
var tunnelPort = options.GetValue<int?>("TunnelPort");
if (tunnelPort is < 1024 or > 65535 || tunnelPort == port)
    throw new InvalidOperationException("The tunnel must use a different port between 1024 and 65535.");
var tunnelHttpsHost = options["TunnelHttpsHost"];
var tunnelHttpsPeers = options.GetSection("TunnelHttpsPeers").GetChildren()
    .Select(peer => IPAddress.TryParse(peer.Value, out var address)
        ? address : throw new InvalidOperationException("Tunnel HTTPS peers must be IP addresses.")).ToHashSet();
if (tunnelHttpsHost is not null &&
    (tunnelPort is null || Uri.CheckHostName(tunnelHttpsHost) != UriHostNameType.Dns ||
        !tunnelHttpsHost.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase) || tunnelHttpsPeers.Count == 0))
    throw new InvalidOperationException("Tunnel HTTPS requires a tunnel port, a Tailscale hostname, and peer addresses.");
var dashboard = $"http://127.0.0.1:{port}/portal/";
using var instance = new Mutex(true, $@"Local\PCRemote-{port}", out var firstInstance);
if (!firstInstance)
{
    if (openDashboard) OpenDashboard(dashboard);
    return;
}

var cookieName = options["SessionCookieName"] ?? "PCRemoteSession";
IReadOnlyList<HomeNetwork> networks = options.GetValue("LoopbackOnly", false) ? [] : HomeNetwork.Find();
var allowedHosts = networks.Select(network => network.Address.ToString())
    .Append("127.0.0.1").Append("localhost").ToHashSet(StringComparer.OrdinalIgnoreCase);
var pairingCode = new OwnerPairing();
var dataDirectory = Path.GetFullPath(options["DataDirectory"] ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PC Remote"));
var personalStorage = Path.GetFullPath(options["FilesDirectory"] ?? Path.Combine(dataDirectory, "Files"));
var webRoot = Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
if (InsideDirectory(dataDirectory, webRoot) || InsideDirectory(personalStorage, webRoot))
    throw new InvalidOperationException("PC Remote data and uploaded files must be outside wwwroot.");
var keyDirectory = new DirectoryInfo(Path.Combine(dataDirectory, "Keys"));

builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.WebHost.ConfigureKestrel(server =>
{
    server.AddServerHeader = false;
    server.Limits.MaxRequestBodySize = 4096;
    server.Listen(IPAddress.Loopback, port);
    if (tunnelPort is int localTunnel)
        server.Listen(IPAddress.Loopback, localTunnel);
    foreach (var network in networks)
        server.Listen(network.Address, port);
});
builder.Services.AddSingleton<MediaControl>();
builder.Services.AddSingleton<DisplayState>();
builder.Services.AddSingleton<ClipboardHandoff>();
builder.Services.AddSingleton<VolumeControl>();
builder.Services.AddSingleton<MachineStatus>();
builder.Services.AddSingleton<AudioMixer>();
builder.Services.AddSingleton<GuestAccess>();
builder.Services.AddSingleton<RemoteTimers>();
builder.Services.AddHostedService(services => services.GetRequiredService<RemoteTimers>());
builder.Services.AddSingleton(_ => new PersonalIndex(Path.Combine(dataDirectory, "personal.sqlite3")));
builder.Services.AddSingleton(services => new RemoteSettings(() => services.GetRequiredService<PersonalIndex>(),
    services.GetRequiredService<ILogger<RemoteSettings>>()));
builder.Services.AddSingleton(services => new PersonalFiles(personalStorage, dataDirectory, services.GetRequiredService<PersonalIndex>(),
    services.GetRequiredService<ILogger<PersonalFiles>>()));
builder.Services.AddSingleton(services => new ChatStore(Path.Combine(dataDirectory, "chats.json"),
    services.GetRequiredService<ILogger<ChatStore>>()));
builder.Services.AddSingleton(new PcActions(builder.Environment.ContentRootPath));
builder.Services.AddSingleton(services => new RoutineStore(Path.Combine(dataDirectory, "routines.json"),
    services.GetRequiredService<PcActions>(), services.GetRequiredService<VolumeControl>(),
    services.GetRequiredService<MediaControl>(), services.GetRequiredService<AudioMixer>(),
    services.GetRequiredService<ILogger<RoutineStore>>()));
builder.Services.AddSingleton(services => new PhotoTransfer(Path.Combine(dataDirectory, "Photos"),
    services.GetRequiredService<ChatStore>(), services.GetRequiredService<ILogger<PhotoTransfer>>()));
builder.Services.AddDataProtection()
    .SetApplicationName("PC Remote")
    .PersistKeysToFileSystem(keyDirectory)
    .ProtectKeysWithDpapi();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = cookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.ExpireTimeSpan = TimeSpan.FromDays(365);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = context =>
    {
        var identity = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParseExact(identity, "N", out var id) ||
            context.HttpContext.RequestServices.GetRequiredService<ChatStore>().IsRevoked(id)) context.RejectPrincipal();
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("pairing", limit =>
    {
        limit.PermitLimit = 10;
        limit.Window = TimeSpan.FromMinutes(1);
        limit.QueueLimit = 0;
    });
    options.AddFixedWindowLimiter("guest-pairing", limit =>
    {
        limit.PermitLimit = 10;
        limit.Window = TimeSpan.FromMinutes(1);
        limit.QueueLimit = 0;
    });
    options.AddConcurrencyLimiter("peek", limit => { limit.PermitLimit = 1; limit.QueueLimit = 0; });
    options.AddConcurrencyLimiter("file-uploads", limit => { limit.PermitLimit = 4; limit.QueueLimit = 0; });
});

var app = builder.Build();
try { Directory.CreateDirectory(personalStorage); }
catch (Exception error) when (error is IOException or UnauthorizedAccessException)
{
    app.Logger.LogWarning(error, "Could not create the file storage folder");
}
app.Use(async (context, next) =>
{
    var request = context.Request;
    var remote = context.Connection.RemoteIpAddress;
    var requestPort = context.Connection.LocalPort;
    var viaTunnel = requestPort == tunnelPort;
    var localHost = request.Host.Host is "127.0.0.1" or "localhost";
    // Tailscale Serve replaces these headers. Trust them only on the dedicated loopback listener.
    var viaHttps = viaTunnel && remote is not null && IPAddress.IsLoopback(remote) && tunnelHttpsHost is not null &&
        string.Equals(request.Host.Host, tunnelHttpsHost, StringComparison.OrdinalIgnoreCase) && (request.Host.Port is null or 443) &&
        request.Headers["X-Forwarded-Proto"] == "https" &&
        string.Equals(request.Headers["X-Forwarded-Host"].ToString(), request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
        !request.Headers.ContainsKey("Tailscale-Funnel-Request") &&
        IPAddress.TryParse(request.Headers["X-Forwarded-For"].ToString(), out var peer) && tunnelHttpsPeers.Contains(peer);
    var allowedHost = viaTunnel
        ? remote is not null && IPAddress.IsLoopback(remote) && (viaHttps || (localHost && request.Host.Port == requestPort))
        : requestPort == port && request.Host.Port == port && allowedHosts.Contains(request.Host.Host);
    if (remote is null || !allowedHost ||
        (!IPAddress.IsLoopback(remote) && !networks.Any(network =>
            network.Address.Equals(context.Connection.LocalIpAddress) && network.Contains(remote))))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (viaHttps) request.Scheme = "https";

    if ((request.Path.StartsWithSegments("/portal") || request.Path.StartsWithSegments("/api/portal")) &&
        (viaTunnel || !IPAddress.IsLoopback(remote) || !localHost))
    {
        context.Response.StatusCode = 403;
        return;
    }

    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; object-src 'none'; " +
        "base-uri 'none'; frame-ancestors 'none'; form-action 'self'; img-src 'self' blob:";

    var fetchSite = request.Headers["Sec-Fetch-Site"];
    if (request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(request.Method) &&
        (request.Headers["X-PC-Remote"] != "1" || fetchSite == "cross-site" || fetchSite == "same-site" ||
            request.Headers.TryGetValue("Origin", out var origin) &&
                !string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase)))
    {
        context.Response.StatusCode = 403;
        return;
    }

    if ((HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        request.Path.Value?.TrimEnd('/') is "/portal" or "/portal/index.html" &&
        request.Query["view"].ToString() is not ("chat" or "manage"))
    {
        context.Response.Redirect("/?from=pc");
        return;
    }

    await next(context);
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
var api = app.MapGroup("/api").RequireAuthorization();

app.MapGet("/api/appearance", (RemoteSettings settings) =>
{
    var preferences = settings.Read().Preferences;
    return Results.Ok(new { preferences.Theme, preferences.Motion, preferences.Density, preferences.TextSize });
});

api.MapPost("/pair", async (Pairing request, HttpContext context) =>
{
    if (!pairingCode.Accepts(request.Code))
        return Results.Json(new { message = "Check the code shown on your PC." }, statusCode: 401);

    var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("N"))],
        CookieAuthenticationDefaults.AuthenticationScheme);
    await context.SignInAsync(new ClaimsPrincipal(identity),
        new AuthenticationProperties { IsPersistent = request.Remember });
    return Results.NoContent();
}).AllowAnonymous().RequireRateLimiting("pairing");

MapRemoteControls(api, desktop: false);
api.MapPost("/link/open", (SharedLink link) => ToResult(SharedLinks.Open(link.Address)));

api.MapGet("/chat", (HttpContext context, ChatStore chats) =>
{
    ObserveDevice(context, chats);
    return Results.Ok(chats.GetMessages(DeviceId(context)));
});
api.MapGet("/clipboard", (HttpContext context, ClipboardHandoff clipboard) =>
    Results.Ok(new { item = clipboard.Read(DeviceId(context), fromPc: true) }));
api.MapPost("/clipboard", (HttpContext context, ClipboardDraft draft, ClipboardHandoff clipboard) =>
    ToResult(clipboard.Send(DeviceId(context), fromPc: false, draft.Text)))
    .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
api.MapGet("/file-inbox", (HttpContext context, PersonalIndex index) => Results.Ok(index.Inbox(DeviceId(context))));
api.MapPost("/file-inbox/{file:guid}/dismiss", (Guid file, HttpContext context, PersonalIndex index) =>
{
    index.DismissFile(DeviceId(context), file);
    return Results.NoContent();
});
api.MapPost("/chat", (HttpContext context, ChatStore chats, ChatDraft draft) =>
{
    ObserveDevice(context, chats);
    return chats.Send(DeviceId(context), draft, fromPc: false);
});
api.MapPost("/chat/delete/{id:guid}", (HttpContext context, Guid id, PhotoTransfer photos) =>
    photos.DeleteAsync(DeviceId(context), id, context.RequestAborted));
api.MapPost("/chat/clear", (HttpContext context, PhotoTransfer photos) =>
    photos.DeleteAsync(DeviceId(context), null, context.RequestAborted));
api.MapPost("/chat/photo", (HttpContext context, ChatStore chats, PhotoTransfer photos) =>
{
    ObserveDevice(context, chats);
    return photos.UploadAsync(context, DeviceId(context), fromPc: false);
}).WithMetadata(new RequestSizeLimitAttribute(PhotoTransfer.MaxPhoto + 32768));
api.MapGet("/chat/photo/{id:guid}", (HttpContext context, Guid id, bool? download, PhotoTransfer photos) =>
    photos.Download(DeviceId(context), id, download == true));

var portal = app.MapGroup("/api/portal");
MapRemoteControls(portal.MapGroup("/remote"), desktop: true);
portal.MapPost("/power/display-on", () => ToResult(PowerControl.DisplayOn()));
portal.MapGet("/status", (ChatStore chats, MachineStatus machine, RoutineStore routines, PcActions pc) => Results.Ok(new
{
    computer = Environment.MachineName,
    addresses = networks.Select(network => $"http://{network.Address}:{port}"),
    pairingCode = pairingCode.Current(),
    devices = chats.ListDevices(),
    system = machine.Read(),
    wake = networks.Where(network => !string.IsNullOrEmpty(network.Mac)).Select(network => new
    {
        address = network.Address.ToString(), broadcast = network.Broadcast.ToString(), network.Mac, port = 9
    }),
    routines = routines.List(),
    commands = pc.ReadCommands().Commands.Select(command => new { command.Id, command.Label })
}));
portal.MapGet("/devices/{id:guid}/chat", (Guid id, ChatStore chats) =>
    chats.GetMessages(id) is { } messages ? Results.Ok(messages) : Results.NotFound());
portal.MapGet("/devices/{id:guid}/clipboard", (Guid id, ChatStore chats, ClipboardHandoff clipboard) =>
    chats.GetMessages(id) is null ? Results.NotFound() : Results.Ok(new { item = clipboard.Read(id, fromPc: false) }));
portal.MapPost("/devices/{id:guid}/clipboard", (Guid id, ClipboardDraft draft, ChatStore chats, ClipboardHandoff clipboard) =>
    chats.GetMessages(id) is null ? Results.NotFound() : ToResult(clipboard.Send(id, fromPc: true, draft.Text)))
    .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
portal.MapPost("/devices/{id:guid}/files/{file:guid}", (Guid id, Guid file, ChatStore chats, PersonalIndex index) =>
    chats.GetMessages(id) is not null && index.ShareFile(id, file) ? Results.NoContent() : Results.NotFound());
portal.MapPost("/devices/{id:guid}/chat", (Guid id, ChatStore chats, ChatDraft draft) =>
    chats.Send(id, draft, fromPc: true));
portal.MapPost("/devices/{device:guid}/chat/delete/{id:guid}", (Guid device, Guid id, PhotoTransfer photos, CancellationToken cancellation) =>
    photos.DeleteAsync(device, id, cancellation));
portal.MapPost("/devices/{device:guid}/chat/clear", (Guid device, PhotoTransfer photos, CancellationToken cancellation) =>
    photos.DeleteAsync(device, null, cancellation));
portal.MapPost("/chat/clear", (PhotoTransfer photos, CancellationToken cancellation) =>
    photos.DeleteAsync(null, null, cancellation));
portal.MapPost("/devices/{id:guid}/chat/photo", (Guid id, HttpContext context, PhotoTransfer photos) =>
    photos.UploadAsync(context, id, fromPc: true)).WithMetadata(new RequestSizeLimitAttribute(PhotoTransfer.MaxPhoto + 32768));
portal.MapGet("/devices/{device:guid}/chat/photo/{id:guid}", (Guid device, Guid id, bool? download, PhotoTransfer photos) =>
    photos.Download(device, id, download == true));
portal.MapPost("/devices/{id:guid}/rename", (Guid id, DeviceName request, ChatStore chats) =>
{
    var label = request.Name?.Trim();
    if (label is null or { Length: 0 or > 40 }) return ToResult("Enter a device name of up to 40 characters.");
    return ToResult(chats.Rename(id, label) ? null : "Could not rename that device.");
});
portal.MapPost("/devices/{id:guid}/revoke", (Guid id, ChatStore chats, ClipboardHandoff clipboard) =>
{
    if (!chats.Revoke(id)) return ToResult("Could not remove access for that device.");
    clipboard.Revoke(id);
    pairingCode.Rotate();
    return Results.NoContent();
});
portal.MapPost("/routines", (RoutineDraft draft, RoutineStore routines) => ToResult(routines.Save(null, draft)));
portal.MapPost("/routines/{id:guid}", (Guid id, RoutineDraft draft, RoutineStore routines) => ToResult(routines.Save(id, draft)));
portal.MapPost("/routines/{id:guid}/remove", (Guid id, RoutineStore routines) => ToResult(routines.Remove(id)));

api.MapExtra(pcOnly: false);
portal.MapExtra(pcOnly: true);
foreach (var group in new[] { api, portal })
{
    group.MapGet("/settings", (RemoteSettings settings) => Results.Ok(settings.Read()));
    group.MapPost("/settings", (SettingsUpdate request, RemoteSettings settings) => settings.Save(request));
}
app.MapGuest();

try { await app.StartAsync(); }
catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
{
    try
    {
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, "startup-error.log"), $"{DateTimeOffset.Now:O}\n{error}");
    }
    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    if (openDashboard)
        System.Windows.Forms.MessageBox.Show("PC Remote could not start. Check whether the port is already in use. See startup-error.log in the app data folder for details.", "PC Remote");
    Environment.ExitCode = 1;
    return;
}
if (openDashboard) OpenDashboard(dashboard);
await app.WaitForShutdownAsync();

static void MapRemoteControls(RouteGroupBuilder routes, bool desktop)
{
    routes.MapGet("/status", async (HttpContext context, string? player, ChatStore chats, MediaControl media, VolumeControl volume,
        PcActions actions, RoutineStore routines, RemoteSettings settings, DisplayState display, ILogger<Program> logger) =>
    {
        var latestPcMessage = desktop ? null : ObserveDevice(context, chats);
        var mediaState = new MediaOverview(null, [], null);
        string? mediaError = null;
        try { mediaState = await media.GetStateAsync(player); }
        catch (Exception error)
        {
            logger.LogWarning(error, "Could not read the active Windows media session");
            mediaError = "Windows media controls are unavailable.";
        }

        var (commands, commandError) = actions.ReadCommands();
        return Results.Ok(new
        {
            mediaState.Playback, mediaState.Players, mediaState.Selected, mediaError, commandError,
            volume = volume.GetState(), microphoneMuted = volume.MicrophoneMuted(), latestPcMessage, canSleep = PowerControl.CanSleep(),
            displayState = display.Read(),
            preferences = settings.Read().Preferences,
            routines = routines.List().Select(routine => new { routine.Id, routine.Label }),
            commands = commands.Select(command => new { command.Id, command.Label, command.OpensNotepad })
        });
    });

    routes.MapPost("/media/{action}", (string action, string? player, MediaControl media, RemoteSettings settings, ILogger<Program> logger) =>
        ApplyMedia(action, player, null, media, logger, settings.Read().Preferences.SeekSeconds));
    routes.MapPost("/media/seek", (string? player, MediaSeek seek, MediaControl media, ILogger<Program> logger) =>
        ApplyMedia("seek", player, seek.Position, media, logger, trackKey: seek.TrackKey));
    routes.MapGet("/media/artwork/{key}", async (string key, string? player, MediaControl media, HttpContext context, ILogger<Program> logger) =>
    {
        if (key.Length != 64 || !key.All(Uri.IsHexDigit)) return Results.NotFound();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await media.GetArtworkAsync(player, key, timeout.Token) is { } image
                ? Results.File(image.Bytes, image.ContentType) : Results.NotFound();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or System.Runtime.InteropServices.COMException)
        {
            logger.LogDebug(error, "Could not read the current media artwork");
            return Results.NotFound();
        }
    });

    routes.MapPost("/volume/level", (VolumeLevel request, VolumeControl volume) => request.Level is >= 0 and <= 100
        ? ToResult(volume.Apply("set", request.Level)) : Results.BadRequest(new { message = "Choose a volume from 0 to 100." }));
    routes.MapPost("/volume/{action}", (string action, VolumeControl volume, RemoteSettings settings) =>
        ToResult(volume.Apply(action, stepPercent: settings.Read().Preferences.VolumeStep)));
    if (desktop) return;

    routes.MapPost("/microphone/mute", (MicrophoneMute request, VolumeControl volume) => request.Muted is { } muted
        ? ToResult(volume.SetMicrophoneMuted(muted)) : Results.BadRequest(new { message = "Choose mute or unmute." }));
    routes.MapPost("/commands/{id}", (string id, PcActions actions) => ToResult(actions.Run(id)));
    routes.MapPost("/notepad/text", (NotepadText request) => ToResult(NotepadInput.Insert(request.Text)));
    routes.MapPost("/input", (DesktopInputRequest input) => ToResult(DesktopInput.Apply(input)));
    routes.MapPost("/routines/{id:guid}/run", async (Guid id, RoutineStore routines) => ToResult(await routines.RunAsync(id)));
    routes.MapPost("/restart", async (RestartRequest request, PcActions actions) =>
        request.Confirm ? ToResult(await actions.RestartAsync()) : ToResult("Confirm restart first."));
    routes.MapPost("/power/lock", (RestartRequest request) => request.Confirm ? ToResult(PowerControl.Lock()) : ToResult("Confirm lock first."));
    routes.MapPost("/power/display-off", (RestartRequest request, RemoteSettings settings) =>
        !settings.Read().Preferences.ConfirmDisplayOff || request.Confirm ? ToResult(PowerControl.DisplayOff()) : ToResult("Confirm switching off the PC displays first."));
    routes.MapPost("/power/display-on", () => ToResult(PowerControl.DisplayOn()));
    routes.MapPost("/power/sleep", async (RestartRequest request) => request.Confirm
        ? ToResult(await Task.Run(PowerControl.Sleep)) : ToResult("Confirm sleep first."));
}

static async Task<IResult> ApplyMedia(string action, string? player, double? position, MediaControl media, ILogger<Program> logger,
    int skipSeconds = 10, string? trackKey = null)
{
    try { return ToResult(await media.ApplyAsync(action, player, position, skipSeconds, trackKey)); }
    catch (Exception error)
    {
        logger.LogWarning(error, "Windows could not complete {Action}", action);
        return ToResult("Windows could not complete that media action.");
    }
}

static void OpenDashboard(string address)
{
    try { using var browser = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
    catch (System.ComponentModel.Win32Exception)
    {
        System.Windows.Forms.MessageBox.Show($"Open {address} in your browser.", "PC Remote Dashboard");
    }
}

static bool InsideDirectory(string path, string folder)
{
    var relative = Path.GetRelativePath(folder, path);
    return !Path.IsPathRooted(relative) && relative != ".." &&
        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}

static IResult ToResult(string? error) => error is null
    ? Results.NoContent()
    : Results.Conflict(new { message = error });

static Guid DeviceId(HttpContext context) => Guid.ParseExact(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!, "N");

static Guid? ObserveDevice(HttpContext context, ChatStore chats) => chats.Observe(DeviceId(context),
    context.Connection.RemoteIpAddress!.ToString(), context.Request.Headers.UserAgent.ToString());

record Pairing(string? Code, bool Remember);
record NotepadText(string? Text);
record MicrophoneMute(bool? Muted);
record RestartRequest(bool Confirm);
record DeviceName(string? Name);

sealed record VolumeLevel(int? Level);
