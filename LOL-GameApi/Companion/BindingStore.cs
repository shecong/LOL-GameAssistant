using Microsoft.Data.Sqlite;

namespace LOL_GameApi.Companion;

internal sealed record Binding(string Desktop, string Mobile, string DesktopName, string MobileName, string Id);

// 单实例部署。所有读写由 CompanionRelay 串行调用，只有双方确认后才写入一条绑定。
internal sealed class BindingStore : IDisposable
{
    private readonly SqliteConnection _db;

    public BindingStore(CompanionOptions options, IWebHostEnvironment environment)
    {
        var path = Path.GetFullPath(options.DatabasePath, environment.ContentRootPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 3 }.ToString());
        _db.Open();
        using var sql = _db.CreateCommand();
        sql.CommandText = "PRAGMA journal_mode=WAL";
        sql.ExecuteNonQuery();

        // 只迁移绑定标识，控制权限由电脑针对该标识保存。旧绑定升级后仍需本人授权一次。
        using var migration = _db.BeginTransaction();
        sql.Transaction = migration;
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS companion_bindings (
                desktop TEXT PRIMARY KEY, mobile TEXT UNIQUE NOT NULL,
                desktopName TEXT NOT NULL, mobileName TEXT NOT NULL, bindingId TEXT
            );
            """;
        sql.ExecuteNonQuery();
        sql.CommandText = "SELECT 1 FROM pragma_table_info('companion_bindings') WHERE name='bindingId' COLLATE NOCASE";
        if (sql.ExecuteScalar() == null)
        {
            sql.CommandText = "ALTER TABLE companion_bindings ADD COLUMN bindingId TEXT";
            sql.ExecuteNonQuery();
        }
        sql.CommandText = """
            UPDATE companion_bindings SET bindingId=lower(hex(randomblob(16))) WHERE bindingId IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS ix_companion_binding_id ON companion_bindings(bindingId);
            """;
        sql.ExecuteNonQuery();
        migration.Commit();
    }

    public Binding? Find(string id, bool desktop)
    {
        using var sql = _db.CreateCommand();
        sql.CommandText = desktop
            ? "SELECT desktop,mobile,desktopName,mobileName,bindingId FROM companion_bindings WHERE desktop=$id"
            : "SELECT desktop,mobile,desktopName,mobileName,bindingId FROM companion_bindings WHERE mobile=$id";
        sql.Parameters.AddWithValue("$id", id);
        using var row = sql.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetString(4)) : null;
    }

    public void Add(Binding binding)
    {
        using var sql = _db.CreateCommand();
        sql.CommandText = """
            INSERT INTO companion_bindings(desktop,mobile,desktopName,mobileName,bindingId)
            VALUES($desktop,$mobile,$desktopName,$mobileName,$id)
            """;
        sql.Parameters.AddWithValue("$desktop", binding.Desktop);
        sql.Parameters.AddWithValue("$mobile", binding.Mobile);
        sql.Parameters.AddWithValue("$desktopName", binding.DesktopName);
        sql.Parameters.AddWithValue("$mobileName", binding.MobileName);
        sql.Parameters.AddWithValue("$id", binding.Id);
        sql.ExecuteNonQuery();
    }

    public void Remove(Binding binding)
    {
        using var sql = _db.CreateCommand();
        sql.CommandText = "DELETE FROM companion_bindings WHERE desktop=$desktop AND mobile=$mobile AND bindingId=$id";
        sql.Parameters.AddWithValue("$desktop", binding.Desktop);
        sql.Parameters.AddWithValue("$mobile", binding.Mobile);
        sql.Parameters.AddWithValue("$id", binding.Id);
        if (sql.ExecuteNonQuery() != 1) throw new InvalidOperationException("Binding changed.");
    }

    public void Dispose() => _db.Dispose();
}
