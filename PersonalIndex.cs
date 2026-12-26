using System.Text.Json;

sealed class PersonalIndex
{
    public const int PageSize = 35;
    private readonly string path;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public PersonalIndex(string path)
    {
        this.path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var db = Open();
        db.Execute("PRAGMA journal_mode=WAL");
        db.Execute("CREATE TABLE IF NOT EXISTS notes(id TEXT PRIMARY KEY, title TEXT NOT NULL, body TEXT NOT NULL, modified INTEGER NOT NULL, revision INTEGER NOT NULL)");
        db.Execute("CREATE INDEX IF NOT EXISTS notes_recent ON notes(modified DESC, id)");
        db.Execute("CREATE TABLE IF NOT EXISTS files(id TEXT PRIMARY KEY, name TEXT NOT NULL, extension TEXT NOT NULL, bytes INTEGER NOT NULL, added INTEGER NOT NULL)");
        db.Execute("CREATE INDEX IF NOT EXISTS files_recent ON files(added DESC, id)");
        db.Execute("CREATE TABLE IF NOT EXISTS shelf(id TEXT PRIMARY KEY, label TEXT NOT NULL, path TEXT NOT NULL UNIQUE COLLATE NOCASE)");
        db.Execute("CREATE TABLE IF NOT EXISTS layouts(id TEXT PRIMARY KEY, label TEXT NOT NULL, windows TEXT NOT NULL)");
        db.Execute("CREATE TABLE IF NOT EXISTS app_controls(app TEXT PRIMARY KEY COLLATE NOCASE, commands TEXT NOT NULL)");
        db.Execute("CREATE TABLE IF NOT EXISTS settings(id INTEGER PRIMARY KEY CHECK(id=1), revision INTEGER NOT NULL, preferences TEXT NOT NULL)");
        db.Execute("INSERT OR IGNORE INTO settings VALUES(1,0,?)", JsonSerializer.Serialize(RemotePreferences.Default, Json));
    }

    private LocalSqlite Open() => new(path);

    public SettingsSnapshot ReadSettings()
    {
        using var db = Open();
        return db.Query("SELECT revision,preferences FROM settings WHERE id=1", row => new SettingsSnapshot(row.Number(0),
            JsonSerializer.Deserialize<RemotePreferences>(row.Text(1), Json) ?? RemotePreferences.Default)).Single();
    }

    public SettingsSnapshot? SaveSettings(long revision, RemotePreferences preferences)
    {
        using var db = Open();
        return db.Execute("UPDATE settings SET revision=revision+1, preferences=? WHERE id=1 AND revision=?",
            JsonSerializer.Serialize(preferences, Json), revision) > 0 ? new SettingsSnapshot(revision + 1, preferences) : null;
    }
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string Pattern(string? text) => "%" + (text ?? "").Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("\0", "") + "%";

    public List<NoteSummary> Notes(string? query, int page)
    {
        using var db = Open();
        var pattern = Pattern(query);
        return db.Query("SELECT id,title,modified,revision FROM notes WHERE title LIKE ? ESCAPE '\\' OR body LIKE ? ESCAPE '\\' ORDER BY modified DESC,id LIMIT ? OFFSET ?",
            row => new NoteSummary(Guid.Parse(row.Text(0)), row.Text(1), row.Number(2), row.Number(3)), pattern, pattern, PageSize + 1, page * PageSize);
    }

    public Note? Note(Guid id)
    {
        using var db = Open();
        return db.Query("SELECT id,title,body,modified,revision FROM notes WHERE id=?",
            row => new Note(Guid.Parse(row.Text(0)), row.Text(1), row.Text(2), row.Number(3), row.Number(4)), id.ToString("N")).FirstOrDefault();
    }

    public Note? SaveNote(Guid? id, string title, string body, long revision)
    {
        using var db = Open();
        var key = (id ?? Guid.NewGuid()).ToString("N");
        var now = Now();
        if (id is null) db.Execute("INSERT INTO notes VALUES(?,?,?,?,1)", key, title, body, now);
        else if (db.Execute("UPDATE notes SET title=?,body=?,modified=?,revision=revision+1 WHERE id=? AND revision=?",
            title, body, now, key, revision) == 0) return null;
        return new Note(Guid.Parse(key), title, body, now, id.HasValue ? revision + 1 : 1);
    }

    public bool DeleteNote(Guid id, long revision)
    {
        using var db = Open();
        return db.Execute("DELETE FROM notes WHERE id=? AND revision=?", id.ToString("N"), revision) != 0;
    }

    private static StoredFile FileRow(LocalSqlite.Row row) => new(Guid.Parse(row.Text(0)), row.Text(1), row.Text(2), row.Number(3), row.Number(4));

    public List<StoredFile> Files(string? query, int page)
    {
        using var db = Open();
        return db.Query("SELECT id,name,extension,bytes,added FROM files WHERE name LIKE ? ESCAPE '\\' ORDER BY added DESC,id LIMIT ? OFFSET ?",
            FileRow, Pattern(query), PageSize + 1, page * PageSize);
    }

    public StoredFile? File(Guid id)
    {
        using var db = Open();
        return db.Query("SELECT id,name,extension,bytes,added FROM files WHERE id=?", FileRow, id.ToString("N")).FirstOrDefault();
    }

    public void AddFile(StoredFile file)
    {
        using var db = Open();
        db.Execute("INSERT INTO files VALUES(?,?,?,?,?)", file.Id.ToString("N"), file.Name, file.Extension, file.Bytes, file.Added);
    }

    public void DeleteFile(Guid id)
    {
        using var db = Open();
        db.Execute("DELETE FROM files WHERE id=?", id.ToString("N"));
    }

    public List<ShelfFolder> Folders()
    {
        using var db = Open();
        return db.Query("SELECT id,label,path FROM shelf ORDER BY label COLLATE NOCASE", row => new ShelfFolder(Guid.Parse(row.Text(0)), row.Text(1), row.Text(2)));
    }

    public void AddFolder(string label, string folder)
    {
        using var db = Open();
        db.Execute("INSERT OR IGNORE INTO shelf VALUES(?,?,?)", Guid.NewGuid().ToString("N"), label, folder);
    }

    public void RemoveFolder(Guid id)
    {
        using var db = Open();
        db.Execute("DELETE FROM shelf WHERE id=?", id.ToString("N"));
    }

    public List<DesktopLayout> Layouts()
    {
        using var db = Open();
        return db.Query("SELECT id,label,windows FROM layouts ORDER BY label COLLATE NOCASE", row => new DesktopLayout(Guid.Parse(row.Text(0)),
            row.Text(1), JsonSerializer.Deserialize<LayoutWindow[]>(row.Text(2), Json) ?? []));
    }

    public void AddLayout(string label, LayoutWindow[] windows)
    {
        using var db = Open();
        db.Execute("INSERT INTO layouts VALUES(?,?,?)", Guid.NewGuid().ToString("N"), label, JsonSerializer.Serialize(windows, Json));
    }

    public void RemoveLayout(Guid id)
    {
        using var db = Open();
        db.Execute("DELETE FROM layouts WHERE id=?", id.ToString("N"));
    }

    public List<AppControlProfile> AppControls()
    {
        using var db = Open();
        return db.Query("SELECT app,commands FROM app_controls ORDER BY app COLLATE NOCASE",
            row => new AppControlProfile(row.Text(0), JsonSerializer.Deserialize<string[]>(row.Text(1), Json) ?? []));
    }

    public string[] AppCommands(string app)
    {
        using var db = Open();
        return db.Query("SELECT commands FROM app_controls WHERE app=?", row =>
            JsonSerializer.Deserialize<string[]>(row.Text(0), Json) ?? [], app).FirstOrDefault() ?? [];
    }

    public void SaveAppControls(string app, string[] commands)
    {
        using var db = Open();
        if (commands.Length == 0) db.Execute("DELETE FROM app_controls WHERE app=?", app);
        else db.Execute("INSERT OR REPLACE INTO app_controls VALUES(?,?)", app, JsonSerializer.Serialize(commands, Json));
    }
}

record NoteSummary(Guid Id, string Title, long Modified, long Revision);
record Note(Guid Id, string Title, string Body, long Modified, long Revision);
record NoteDraft(string? Title, string? Body, long Revision);
record StoredFile(Guid Id, string Name, string Extension, long Bytes, long Added);
record ShelfFolder(Guid Id, string Label, string Path);
record AppControlProfile(string App, string[] Commands);
