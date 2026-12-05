using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Organizer.Core;

namespace Organizer.Persistence;

/// <summary>Uses Windows' bundled SQLite. No third-party native binary or user-file storage.</summary>
public sealed class SqliteWorkspaceStore : IWorkspaceStore, IDisposable
{
    private readonly string _path;
    private readonly object _gate = new();
    private nint _db;
    private string? _lastSavedJson;
    private const int CurrentSchema = 1;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SqliteWorkspaceStore(string path, bool readOnly = false)
    {
        _path = Path.GetFullPath(path);
        if (!readOnly) Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var existed = File.Exists(_path);
        Check(Native.sqlite3_open_v2(_path, out _db, (readOnly ? 1 : 2 | 4) | 0x00010000, 0));
        try
        {
            Native.sqlite3_busy_timeout(_db, 5000);
            var version = Scalar("PRAGMA user_version;");
            if (int.Parse(version ?? "0") > CurrentSchema) throw new InvalidDataException("配置由更新版本创建，请升级软件后再打开。");
            if (readOnly) { if (version != "1") throw new InvalidDataException("所选文件不是有效的格序布局。"); return; }
            if (version is null or "0")
            {
                if (existed) Export(_path + ".before-v1.bak");
                Exec("BEGIN IMMEDIATE; CREATE TABLE IF NOT EXISTS workspace(id INTEGER PRIMARY KEY CHECK(id=1), payload TEXT NOT NULL); PRAGMA user_version=1; COMMIT;");
            }
            Exec("PRAGMA synchronous=FULL; PRAGMA journal_mode=DELETE;");
        }
        catch { Dispose(); throw; }
    }

    public Workspace Load()
    {
        lock (_gate)
        {
            var json = Scalar("SELECT payload FROM workspace WHERE id=1;");
            var state = json is null ? new Workspace() : JsonSerializer.Deserialize<Workspace>(json, JsonOptions) ?? throw new InvalidDataException("配置内容为空。");
            new WorkspaceService(state).Validate();
            _lastSavedJson = json;
            return state;
        }
    }

    public void Save(Workspace workspace)
    {
        new WorkspaceService(workspace).Validate();
        var json = JsonSerializer.Serialize(workspace, JsonOptions);
        lock (_gate)
        {
            if (_lastSavedJson == json) return;
            Exec("BEGIN IMMEDIATE;");
            try
            {
                using var statement = Prepare("INSERT INTO workspace(id,payload) VALUES(1,?1) ON CONFLICT(id) DO UPDATE SET payload=excluded.payload;");
                var bytes = Encoding.UTF8.GetBytes(json);
                Check(Native.sqlite3_bind_text(statement.Handle, 1, bytes, bytes.Length, -1));
                if (Native.sqlite3_step(statement.Handle) != 101) throw Error();
                Exec("COMMIT;");
                _lastSavedJson = json;
            }
            catch { Exec("ROLLBACK;"); throw; }
        }
    }

    public void Export(string path)
    {
        lock (_gate)
        {
            if (string.Equals(Path.GetFullPath(path), _path, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("备份位置不能是当前数据库。");
            Check(Native.sqlite3_open_v2(Path.GetFullPath(path), out var target, 2 | 4, 0));
            try
            {
                var backup = Native.sqlite3_backup_init(target, "main", _db, "main");
                if (backup == 0) throw Error();
                try { if (Native.sqlite3_backup_step(backup, -1) != 101) throw Error(); }
                finally { Check(Native.sqlite3_backup_finish(backup)); }
            }
            finally { Native.sqlite3_close_v2(target); }
        }
    }

    public void Import(string path)
    {
        Workspace state;
        if (!File.Exists(path)) throw new FileNotFoundException("布局文件不存在。", path);
        using (var imported = new SqliteWorkspaceStore(path, true)) state = imported.Load();
        Export(_path + ".before-import.bak");
        Save(state);
    }

    private string? Scalar(string sql)
    {
        using var statement = Prepare(sql);
        var status = Native.sqlite3_step(statement.Handle);
        if (status == 101) return null;
        if (status != 100) throw Error();
        return Marshal.PtrToStringUTF8(Native.sqlite3_column_text(statement.Handle, 0));
    }
    private Statement Prepare(string sql)
    {
        Check(Native.sqlite3_prepare_v2(_db, sql, -1, out var statement, 0));
        return new Statement(statement);
    }
    private void Exec(string sql) { var result = Native.sqlite3_exec(_db, sql, 0, 0, out var error); try { Check(result); } finally { if (error != 0) Native.sqlite3_free(error); } }
    private void Check(int result) { if (result != 0) throw Error(); }
    private IOException Error() => new("SQLite: " + Marshal.PtrToStringUTF8(Native.sqlite3_errmsg(_db)));
    public void Dispose() { lock (_gate) { if (_db != 0) { Native.sqlite3_close_v2(_db); _db = 0; } } GC.SuppressFinalize(this); }
    private sealed class Statement(nint handle) : IDisposable { public nint Handle { get; } = handle; public void Dispose() => Native.sqlite3_finalize(Handle); }

    private static class Native
    {
        private const string Dll = "winsqlite3.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_close_v2(nint db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_busy_timeout(nint db, int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint sqlite3_errmsg(nint db);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, out nint error);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void sqlite3_free(nint ptr);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out nint stmt, nint tail);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_bind_text(nint stmt, int index, byte[] value, int length, nint destructor);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_step(nint stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint sqlite3_column_text(nint stmt, int column);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_finalize(nint stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern nint sqlite3_backup_init(nint target, [MarshalAs(UnmanagedType.LPUTF8Str)] string targetName, nint source, [MarshalAs(UnmanagedType.LPUTF8Str)] string sourceName);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_backup_step(nint backup, int pages);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int sqlite3_backup_finish(nint backup);
    }
}
