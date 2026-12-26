using System.Runtime.InteropServices;

sealed class LocalSqlite : IDisposable
{
    private nint connection;

    public LocalSqlite(string path)
    {
        var result = Open(path, out connection, 0x0002 | 0x0004, 0);
        try
        {
            Check(result);
            Check(BusyTimeout(connection, 4000));
        }
        catch { Dispose(); throw; }
    }

    public int Execute(string sql, params object?[] args)
    {
        Query(sql, _ => 0, args);
        return Changes(connection);
    }

    public List<T> Query<T>(string sql, Func<Row, T> read, params object?[] args)
    {
        var status = Prepare(connection, sql, -1, out var statement, 0);
        try
        {
            Check(status);
            for (var index = 0; index < args.Length; index++)
            {
                Check(args[index] switch
                {
                    string text => BindText(statement, index + 1, text, -1, new nint(-1)),
                    long number => BindInt(statement, index + 1, number),
                    int number => BindInt(statement, index + 1, number),
                    null => BindNull(statement, index + 1),
                    _ => throw new ArgumentException("Unsupported SQLite value.")
                });
            }

            var rows = new List<T>();
            while ((status = Step(statement)) == 100) rows.Add(read(new Row(statement)));
            if (status != 101) Check(status);
            return rows;
        }
        finally { if (statement != 0) FinalizeStatement(statement); }
    }

    private void Check(int code)
    {
        if (code == 0) return;
        var error = connection != 0 ? Marshal.PtrToStringUTF8(Error(connection)) : null;
        throw new IOException(error ?? $"SQLite error {code}.");
    }

    public void Dispose()
    {
        if (connection != 0) Close(connection);
        connection = 0;
    }

    public readonly struct Row(nint statement)
    {
        public long Number(int index) => ColumnInt(statement, index);
        public string Text(int index)
        {
            var text = ColumnText(statement, index);
            return text == 0 ? "" : Marshal.PtrToStringUTF8(text, ColumnBytes(statement, index)) ?? "";
        }
    }

    private const string Dll = "winsqlite3.dll";
    [DllImport(Dll, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint handle, int flags, nint vfs);
    [DllImport(Dll, EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Close(nint handle);
    [DllImport(Dll, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Prepare(nint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int size, out nint statement, nint tail);
    [DllImport(Dll, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
    private static extern int FinalizeStatement(nint statement);
    [DllImport(Dll, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Step(nint statement);
    [DllImport(Dll, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BindText(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, int size, nint destructor);
    [DllImport(Dll, EntryPoint = "sqlite3_bind_int64", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BindInt(nint statement, int index, long value);
    [DllImport(Dll, EntryPoint = "sqlite3_bind_null", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BindNull(nint statement, int index);
    [DllImport(Dll, EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
    private static extern long ColumnInt(nint statement, int index);
    [DllImport(Dll, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint ColumnText(nint statement, int index);
    [DllImport(Dll, EntryPoint = "sqlite3_column_bytes", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ColumnBytes(nint statement, int index);
    [DllImport(Dll, EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint Error(nint handle);
    [DllImport(Dll, EntryPoint = "sqlite3_changes", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Changes(nint handle);
    [DllImport(Dll, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
    private static extern int BusyTimeout(nint handle, int milliseconds);
}
