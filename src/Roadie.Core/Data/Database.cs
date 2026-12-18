using Microsoft.Data.Sqlite;

namespace Roadie.Core.Data;

/// <summary>Banco SQLite local (configurações, biblioteca, jobs, permissões, peers).</summary>
public sealed class Database
{
    private readonly string _connectionString;

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = true,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 10000;";
        cmd.ExecuteNonQuery();
        return connection;
    }

    public int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var cmd = Command(connection, sql, parameters);
        return cmd.ExecuteNonQuery();
    }

    public T? Scalar<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var cmd = Command(connection, sql, parameters);
        var value = cmd.ExecuteScalar();
        if (value is null || value is DBNull) return default;
        return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var cmd = Command(connection, sql, parameters);
        using var reader = cmd.ExecuteReader();
        var list = new List<T>();
        while (reader.Read()) list.Add(map(reader));
        return list;
    }

    public void InTransaction(Action<SqliteConnection, SqliteTransaction> action)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        action(connection, tx);
        tx.Commit();
    }

    public static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }

    public void Migrate()
    {
        using var connection = Open();
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        long version;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version;";
            version = (long)cmd.ExecuteScalar()!;
        }

        for (int i = (int)version; i < Migrations.Length; i++)
        {
            using var tx = connection.BeginTransaction();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        CREATE TABLE songs (
            id INTEGER PRIMARY KEY,
            content_id TEXT NOT NULL,
            path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            root TEXT,
            kind TEXT NOT NULL,
            title TEXT,
            artist TEXT,
            album TEXT,
            charter TEXT,
            genre TEXT,
            year INTEGER,
            length_ms INTEGER,
            song_count INTEGER NOT NULL DEFAULT 1,
            pack_songs TEXT,
            instruments TEXT,
            logical_key TEXT,
            cover_path TEXT,
            origin TEXT NOT NULL,
            origin_url TEXT,
            origin_peer TEXT,
            job_id TEXT,
            yarg_status TEXT NOT NULL DEFAULT 'unknown',
            total_bytes INTEGER NOT NULL DEFAULT 0,
            installed_at TEXT,
            last_scanned_at TEXT NOT NULL,
            is_valid INTEGER NOT NULL DEFAULT 1,
            problem TEXT
        );
        CREATE INDEX ix_songs_content ON songs(content_id);
        CREATE INDEX ix_songs_logical ON songs(logical_key);
        CREATE TABLE song_files (
            song_id INTEGER NOT NULL REFERENCES songs(id) ON DELETE CASCADE,
            relative_path TEXT NOT NULL,
            size INTEGER NOT NULL,
            modified_ticks INTEGER NOT NULL,
            hash TEXT NOT NULL,
            PRIMARY KEY (song_id, relative_path)
        );
        CREATE TABLE hash_cache (
            path TEXT PRIMARY KEY COLLATE NOCASE,
            size INTEGER NOT NULL,
            modified_ticks INTEGER NOT NULL,
            hash TEXT NOT NULL
        );
        CREATE TABLE sharing_permissions (
            content_id TEXT NOT NULL,
            scope TEXT NOT NULL,
            status TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            PRIMARY KEY (content_id, scope)
        );
        CREATE TABLE peers (
            id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            address TEXT NOT NULL,
            port INTEGER NOT NULL,
            last_seen_at TEXT,
            status TEXT
        );
        CREATE TABLE install_jobs (
            id TEXT PRIMARY KEY,
            state TEXT NOT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            data TEXT NOT NULL
        );
        CREATE TABLE job_events (
            id INTEGER PRIMARY KEY,
            job_id TEXT NOT NULL,
            at TEXT NOT NULL,
            level TEXT NOT NULL,
            message TEXT NOT NULL
        );
        CREATE INDEX ix_job_events_job ON job_events(job_id);
        CREATE TABLE originals (
            id INTEGER PRIMARY KEY,
            job_id TEXT NOT NULL,
            path TEXT NOT NULL,
            size INTEGER NOT NULL,
            keep_until TEXT
        );
        CREATE TABLE game_installs (
            id INTEGER PRIMARY KEY,
            channel TEXT NOT NULL,
            exe_path TEXT NOT NULL UNIQUE COLLATE NOCASE,
            version TEXT,
            is_default INTEGER NOT NULL DEFAULT 0,
            last_launched_at TEXT,
            detected_at TEXT NOT NULL
        );
        """,
    ];
}
