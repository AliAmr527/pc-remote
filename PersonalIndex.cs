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
        db.Execute("CREATE TABLE IF NOT EXISTS note_photos(note TEXT PRIMARY KEY, file TEXT NOT NULL)");
        db.Execute("CREATE TABLE IF NOT EXISTS files(id TEXT PRIMARY KEY, name TEXT NOT NULL, extension TEXT NOT NULL, bytes INTEGER NOT NULL, added INTEGER NOT NULL)");
        db.Execute("CREATE INDEX IF NOT EXISTS files_recent ON files(added DESC, id)");
        db.Execute("CREATE TABLE IF NOT EXISTS resumable_uploads(id TEXT PRIMARY KEY, owner TEXT NOT NULL, name TEXT NOT NULL, size INTEGER NOT NULL, touched INTEGER NOT NULL)");
        db.Execute("CREATE INDEX IF NOT EXISTS resumable_expiry ON resumable_uploads(touched)");
        db.Execute("CREATE TABLE IF NOT EXISTS file_inbox(device TEXT NOT NULL, file TEXT NOT NULL, sent INTEGER NOT NULL, PRIMARY KEY(device,file))");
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
        return db.Query("SELECT notes.id,title,body,modified,revision,files.id FROM notes LEFT JOIN note_photos ON note_photos.note=notes.id LEFT JOIN files ON files.id=note_photos.file WHERE notes.id=?",
            row => new Note(Guid.Parse(row.Text(0)), row.Text(1), row.Text(2), row.Number(3), row.Number(4),
                Guid.TryParse(row.Text(5), out var photo) ? photo : null), id.ToString("N")).FirstOrDefault();
    }

    public Note? SaveNote(Guid? id, string title, string body, long revision, Guid? photo)
    {
        using var db = Open();
        var key = (id ?? Guid.NewGuid()).ToString("N");
        var now = Now();
        db.Execute("BEGIN IMMEDIATE");
        if (id is null) db.Execute("INSERT INTO notes VALUES(?,?,?,?,1)", key, title, body, now);
        else if (db.Execute("UPDATE notes SET title=?,body=?,modified=?,revision=revision+1 WHERE id=? AND revision=?",
            title, body, now, key, revision) == 0) return null;
        if (photo is { } file)
            db.Execute("INSERT OR REPLACE INTO note_photos SELECT ?,id FROM files WHERE id=?", key, file.ToString("N"));
        var savedPhoto = db.Query("SELECT files.id FROM note_photos JOIN files ON files.id=note_photos.file WHERE note=?",
            row => (Guid?)Guid.Parse(row.Text(0)), key).FirstOrDefault();
        db.Execute("COMMIT");
        return new Note(Guid.Parse(key), title, body, now, id.HasValue ? revision + 1 : 1, savedPhoto);
    }

    public bool DeleteNote(Guid id, long revision)
    {
        using var db = Open();
        db.Execute("BEGIN IMMEDIATE");
        if (db.Execute("DELETE FROM notes WHERE id=? AND revision=?", id.ToString("N"), revision) == 0) return false;
        db.Execute("DELETE FROM note_photos WHERE note=?", id.ToString("N"));
        db.Execute("COMMIT");
        return true;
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
        db.Execute("BEGIN IMMEDIATE");
        db.Execute("DELETE FROM files WHERE id=?", id.ToString("N"));
        db.Execute("DELETE FROM file_inbox WHERE file=?", id.ToString("N"));
        db.Execute("DELETE FROM note_photos WHERE file=?", id.ToString("N"));
        db.Execute("DELETE FROM resumable_uploads WHERE id=?", id.ToString("N"));
        db.Execute("COMMIT");
    }

    public List<StoredFile> Inbox(Guid device)
    {
        using var db = Open();
        return db.Query("SELECT files.id,name,extension,bytes,added FROM file_inbox JOIN files ON files.id=file_inbox.file WHERE device=? ORDER BY sent DESC,file LIMIT 100",
            FileRow, device.ToString("N"));
    }

    public bool ShareFile(Guid device, Guid file)
    {
        using var db = Open();
        return db.Execute("INSERT OR REPLACE INTO file_inbox SELECT ?,id,? FROM files WHERE id=?",
            device.ToString("N"), Now(), file.ToString("N")) > 0;
    }

    public void DismissFile(Guid device, Guid file)
    {
        using var db = Open();
        db.Execute("DELETE FROM file_inbox WHERE device=? AND file=?", device.ToString("N"), file.ToString("N"));
    }

    public UploadSession? Upload(Guid id)
    {
        using var db = Open();
        return db.Query("SELECT owner,name,size,touched FROM resumable_uploads WHERE id=?",
            row => new UploadSession(id, row.Text(0), row.Text(1), row.Number(2), row.Number(3)), id.ToString("N")).FirstOrDefault();
    }

    public bool BeginUpload(Guid id, string owner, string name, long size)
    {
        using var db = Open();
        return db.Execute("INSERT INTO resumable_uploads SELECT ?,?,?,?,? WHERE (SELECT count(*) FROM resumable_uploads AS uploads WHERE owner=? AND NOT EXISTS(SELECT 1 FROM files WHERE files.id=uploads.id)) < 24",
            id.ToString("N"), owner, name, size, Now(), owner) > 0;
    }

    public void TouchUpload(Guid id)
    {
        using var db = Open();
        db.Execute("UPDATE resumable_uploads SET touched=? WHERE id=?", Now(), id.ToString("N"));
    }

    public Guid[] ExpiredUploads(long before)
    {
        using var db = Open();
        return db.Query("SELECT id FROM resumable_uploads WHERE touched<? ORDER BY touched LIMIT 100",
            row => Guid.Parse(row.Text(0)), before).ToArray();
    }

    public void ForgetUpload(Guid id)
    {
        using var db = Open();
        db.Execute("DELETE FROM resumable_uploads WHERE id=?", id.ToString("N"));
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
record Note(Guid Id, string Title, string Body, long Modified, long Revision, Guid? Photo);
record NoteDraft(string? Title, string? Body, long Revision, Guid? Photo);
record StoredFile(Guid Id, string Name, string Extension, long Bytes, long Added);
record UploadSession(Guid Id, string Owner, string Name, long Size, long Touched);
record ShelfFolder(Guid Id, string Label, string Path);
record AppControlProfile(string App, string[] Commands);
