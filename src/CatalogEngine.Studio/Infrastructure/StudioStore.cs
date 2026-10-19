using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CatalogEngine.Targets;
using Microsoft.Data.Sqlite;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>
/// Studio's SQLite database: workspaces, profiles, uploaded files, imports and the journal of API stores. Plain SQL
/// over Microsoft.Data.Sqlite; one connection per call (the provider pools them).
/// </summary>
public sealed class StudioStore
{
    private const int SchemaVersion = 1;

    private readonly string _connectionString;

    public StudioStore(StudioPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            ForeignKeys = true,
            DefaultTimeout = 30,
        }.ToString();
    }

    /// <summary>Creates the schema on first start.</summary>
    public void Migrate()
    {
        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode = WAL;");
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS schema_info (version INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS workspaces (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                kind TEXT NOT NULL,
                api_url TEXT,
                api_key TEXT,
                api_key_hint TEXT,
                price_jump_percent TEXT NOT NULL,
                is_demo INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                kind TEXT NOT NULL,
                description TEXT,
                json TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                UNIQUE (workspace_id, name));
            CREATE TABLE IF NOT EXISTS files (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
                name TEXT NOT NULL,
                sha256 TEXT NOT NULL,
                length INTEGER NOT NULL,
                content BLOB NOT NULL,
                created_utc TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS files_by_hash ON files (workspace_id, sha256, name);
            CREATE TABLE IF NOT EXISTS imports (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
                file_id INTEGER NOT NULL REFERENCES files(id),
                profile_id INTEGER REFERENCES profiles(id) ON DELETE SET NULL,
                profile_name TEXT NOT NULL,
                profile_json TEXT NOT NULL,
                snapshot_json TEXT NOT NULL,
                item_count INTEGER NOT NULL,
                error_count INTEGER NOT NULL,
                blocking_error_count INTEGER NOT NULL,
                warning_count INTEGER NOT NULL,
                change_set_json TEXT,
                compared_utc TEXT,
                status TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                created_by TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS import_applies (
                import_id INTEGER NOT NULL REFERENCES imports(id) ON DELETE CASCADE,
                journal_id TEXT NOT NULL,
                change_ids TEXT NOT NULL,
                utc TEXT NOT NULL,
                PRIMARY KEY (import_id, journal_id));
            CREATE TABLE IF NOT EXISTS journal (
                seq INTEGER PRIMARY KEY AUTOINCREMENT,
                workspace_id INTEGER NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE,
                id TEXT NOT NULL,
                entry_json TEXT NOT NULL,
                UNIQUE (workspace_id, id));
            """);
        using var version = connection.CreateCommand();
        version.CommandText = "SELECT COUNT(*) FROM schema_info";
        if (Convert.ToInt64(version.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
        {
            Execute(connection, "INSERT INTO schema_info (version) VALUES (" + SchemaVersion.ToString(CultureInfo.InvariantCulture) + ");");
        }
    }

    // ---------------------------------------------------------------- workspaces

    public IReadOnlyList<Workspace> ListWorkspaces() =>
        Query("SELECT * FROM workspaces ORDER BY is_demo DESC, name COLLATE NOCASE, id", ReadWorkspace);

    public Workspace? FindWorkspace(long id) =>
        Query("SELECT * FROM workspaces WHERE id = $id", ReadWorkspace, ("$id", id)).FirstOrDefault();

    public Workspace? FindDemoWorkspace() =>
        Query("SELECT * FROM workspaces WHERE is_demo = 1 ORDER BY id LIMIT 1", ReadWorkspace).FirstOrDefault();

    public long AddWorkspace(Workspace workspace)
    {
        using var connection = Open();
        using var command = Command(
            connection,
            """
            INSERT INTO workspaces (name, kind, api_url, api_key, api_key_hint, price_jump_percent, is_demo, created_utc)
            VALUES ($name, $kind, $url, $key, $hint, $jump, $demo, $created);
            SELECT last_insert_rowid();
            """,
            ("$name", workspace.Name),
            ("$kind", workspace.Kind.ToString()),
            ("$url", workspace.ApiUrl),
            ("$key", workspace.ProtectedApiKey),
            ("$hint", workspace.ApiKeyHint),
            ("$jump", workspace.PriceJumpPercent.ToString(CultureInfo.InvariantCulture)),
            ("$demo", workspace.IsDemo ? 1 : 0),
            ("$created", Utc(workspace.CreatedUtc)));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void UpdateWorkspace(Workspace workspace)
    {
        using var connection = Open();
        using var command = Command(
            connection,
            "UPDATE workspaces SET name = $name, api_url = $url, api_key = $key, api_key_hint = $hint, price_jump_percent = $jump WHERE id = $id",
            ("$id", workspace.Id),
            ("$name", workspace.Name),
            ("$url", workspace.ApiUrl),
            ("$key", workspace.ProtectedApiKey),
            ("$hint", workspace.ApiKeyHint),
            ("$jump", workspace.PriceJumpPercent.ToString(CultureInfo.InvariantCulture)));
        command.ExecuteNonQuery();
    }

    public void DeleteWorkspace(long id)
    {
        using var connection = Open();
        using var command = Command(connection, "DELETE FROM workspaces WHERE id = $id", ("$id", id));
        command.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------- profiles

    public IReadOnlyList<StoredProfile> ListProfiles(long workspaceId) =>
        Query("SELECT * FROM profiles WHERE workspace_id = $w ORDER BY name COLLATE NOCASE", ReadProfile, ("$w", workspaceId));

    public StoredProfile? FindProfile(long workspaceId, long id) =>
        Query("SELECT * FROM profiles WHERE workspace_id = $w AND id = $id", ReadProfile, ("$w", workspaceId), ("$id", id)).FirstOrDefault();

    /// <summary>Adds the profile, or replaces the workspace's profile of the same name. Returns its id.</summary>
    public long SaveProfile(long workspaceId, string name, string kind, string? description, string json, DateTimeOffset utc)
    {
        using var connection = Open();
        using var command = Command(
            connection,
            """
            INSERT INTO profiles (workspace_id, name, kind, description, json, updated_utc) VALUES ($w, $name, $kind, $description, $json, $utc)
            ON CONFLICT (workspace_id, name) DO UPDATE SET kind = excluded.kind, description = excluded.description, json = excluded.json, updated_utc = excluded.updated_utc;
            SELECT id FROM profiles WHERE workspace_id = $w AND name = $name;
            """,
            ("$w", workspaceId),
            ("$name", name),
            ("$kind", kind),
            ("$description", description),
            ("$json", json),
            ("$utc", Utc(utc)));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public void DeleteProfile(long workspaceId, long id)
    {
        using var connection = Open();
        using var command = Command(connection, "DELETE FROM profiles WHERE workspace_id = $w AND id = $id", ("$w", workspaceId), ("$id", id));
        command.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------- files

    /// <summary>Stores a source file, or returns the one already stored with the same name and content.</summary>
    public StoredFile SaveFile(long workspaceId, string name, byte[] content, DateTimeOffset utc)
    {
        ArgumentNullException.ThrowIfNull(content);
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        var existing = Query(
            "SELECT id, workspace_id, name, sha256, length, created_utc FROM files WHERE workspace_id = $w AND sha256 = $sha AND name = $name",
            ReadFile,
            ("$w", workspaceId),
            ("$sha", sha),
            ("$name", name)).FirstOrDefault();
        if (existing is not null)
        {
            return existing;
        }

        using var connection = Open();
        using var command = Command(
            connection,
            "INSERT INTO files (workspace_id, name, sha256, length, content, created_utc) VALUES ($w, $name, $sha, $length, $content, $utc); SELECT last_insert_rowid();",
            ("$w", workspaceId),
            ("$name", name),
            ("$sha", sha),
            ("$length", content.LongLength),
            ("$content", content),
            ("$utc", Utc(utc)));
        var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return new StoredFile { Id = id, WorkspaceId = workspaceId, Name = name, Sha256 = sha, Length = content.LongLength, CreatedUtc = utc };
    }

    public IReadOnlyList<StoredFile> ListFiles(long workspaceId) =>
        Query("SELECT id, workspace_id, name, sha256, length, created_utc FROM files WHERE workspace_id = $w ORDER BY id DESC", ReadFile, ("$w", workspaceId));

    public StoredFile? FindFile(long workspaceId, long id) =>
        Query("SELECT id, workspace_id, name, sha256, length, created_utc FROM files WHERE workspace_id = $w AND id = $id", ReadFile, ("$w", workspaceId), ("$id", id))
            .FirstOrDefault();

    public byte[]? ReadFileContent(long workspaceId, long id) =>
        Query("SELECT content FROM files WHERE workspace_id = $w AND id = $id", r => (byte[])r["content"], ("$w", workspaceId), ("$id", id)).FirstOrDefault();

    // ---------------------------------------------------------------- imports

    public long AddImport(ImportRecord import)
    {
        using var connection = Open();
        using var command = Command(
            connection,
            """
            INSERT INTO imports (workspace_id, file_id, profile_id, profile_name, profile_json, snapshot_json, item_count, error_count,
                                 blocking_error_count, warning_count, status, created_utc, created_by)
            VALUES ($w, $file, $profile, $profileName, $profileJson, $snapshot, $items, $errors, $blocking, $warnings, $status, $created, $by);
            SELECT last_insert_rowid();
            """,
            ("$w", import.WorkspaceId),
            ("$file", import.FileId),
            ("$profile", import.ProfileId),
            ("$profileName", import.ProfileName),
            ("$profileJson", import.ProfileJson),
            ("$snapshot", import.SnapshotJson),
            ("$items", import.ItemCount),
            ("$errors", import.ErrorCount),
            ("$blocking", import.BlockingErrorCount),
            ("$warnings", import.WarningCount),
            ("$status", import.Status.ToString()),
            ("$created", Utc(import.CreatedUtc)),
            ("$by", import.CreatedBy));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A workspace's imports for a list, newest first, without their JSON bodies (profile, snapshot and change set
    /// come back empty): a long history of large price lists is not read into memory to draw a table.
    /// </summary>
    public IReadOnlyList<ImportRecord> ListImports(long workspaceId) =>
        Query(ImportListSelect + " WHERE i.workspace_id = $w ORDER BY i.id DESC", ReadImport, ("$w", workspaceId));

    public ImportRecord? FindImport(long workspaceId, long id) =>
        Query(ImportSelect + " WHERE i.workspace_id = $w AND i.id = $id", ReadImport, ("$w", workspaceId), ("$id", id)).FirstOrDefault();

    public void SaveComparison(long importId, string changeSetJson, DateTimeOffset utc)
    {
        using var connection = Open();
        using var command = Command(
            connection,
            "UPDATE imports SET change_set_json = $json, compared_utc = $utc, status = CASE WHEN status = 'Applied' THEN status ELSE 'Compared' END WHERE id = $id",
            ("$id", importId),
            ("$json", changeSetJson),
            ("$utc", Utc(utc)));
        command.ExecuteNonQuery();
    }

    public void RecordApply(long importId, JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var insert = Command(
            connection,
            "INSERT INTO import_applies (import_id, journal_id, change_ids, utc) VALUES ($import, $journal, $ids, $utc)",
            ("$import", importId),
            ("$journal", entry.Id),
            ("$ids", JsonSerializer.Serialize(entry.Changes.Select(c => c.Id).ToList())),
            ("$utc", Utc(entry.Utc))))
        {
            insert.Transaction = transaction;
            insert.ExecuteNonQuery();
        }

        using (var update = Command(connection, "UPDATE imports SET status = 'Applied' WHERE id = $id", ("$id", importId)))
        {
            update.Transaction = transaction;
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<ImportApply> ListApplies(long importId) =>
        Query("SELECT * FROM import_applies WHERE import_id = $id ORDER BY utc", ReadApply, ("$id", importId));

    /// <summary>Which import each journal entry of the workspace came from.</summary>
    public IReadOnlyDictionary<string, long> ImportsByJournalId(long workspaceId) =>
        Query(
            "SELECT a.journal_id, a.import_id FROM import_applies a JOIN imports i ON i.id = a.import_id WHERE i.workspace_id = $w",
            r => (r.GetString(0), r.GetInt64(1)),
            ("$w", workspaceId))
        .ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    // ---------------------------------------------------------------- journal (API workspaces)

    public IReadOnlyList<JournalEntry> LoadJournal(long workspaceId) =>
        Query(
            "SELECT entry_json FROM journal WHERE workspace_id = $w ORDER BY seq",
            r => CatalogJson.Deserialize<JournalEntry>(r.GetString(0), "journal"),
            ("$w", workspaceId));

    public void AppendJournal(long workspaceId, JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var connection = Open();
        using var command = Command(
            connection,
            "INSERT INTO journal (workspace_id, id, entry_json) VALUES ($w, $id, $json)",
            ("$w", workspaceId),
            ("$id", entry.Id),
            ("$json", CatalogJson.Serialize(entry, indented: false)));
        command.ExecuteNonQuery();
    }

    // ---------------------------------------------------------------- plumbing

    private const string ImportSelect = "SELECT i.*, f.name AS file_name FROM imports i JOIN files f ON f.id = i.file_id";

    private const string ImportListSelect =
        "SELECT i.id, i.workspace_id, i.file_id, i.profile_id, i.profile_name, '' AS profile_json, '' AS snapshot_json, "
        + "i.item_count, i.error_count, i.blocking_error_count, i.warning_count, NULL AS change_set_json, i.compared_utc, "
        + "i.status, i.created_utc, i.created_by, f.name AS file_name FROM imports i JOIN files f ON f.id = i.file_id";

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var results = new List<T>();
        while (reader.Read())
        {
            results.Add(read(reader));
        }

        return results;
    }

    private static string Utc(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseUtc(object value) =>
        DateTimeOffset.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static string? Text(SqliteDataReader reader, string column) => reader[column] is string text ? text : null;

    private static Workspace ReadWorkspace(SqliteDataReader r) => new()
    {
        Id = (long)r["id"],
        Name = (string)r["name"],
        Kind = Enum.Parse<WorkspaceKind>((string)r["kind"]),
        ApiUrl = Text(r, "api_url"),
        ProtectedApiKey = Text(r, "api_key"),
        ApiKeyHint = Text(r, "api_key_hint"),
        PriceJumpPercent = decimal.Parse((string)r["price_jump_percent"], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture),
        IsDemo = (long)r["is_demo"] != 0,
        CreatedUtc = ParseUtc(r["created_utc"]),
    };

    private static StoredProfile ReadProfile(SqliteDataReader r) => new()
    {
        Id = (long)r["id"],
        WorkspaceId = (long)r["workspace_id"],
        Name = (string)r["name"],
        Kind = (string)r["kind"],
        Description = Text(r, "description"),
        Json = (string)r["json"],
        UpdatedUtc = ParseUtc(r["updated_utc"]),
    };

    private static StoredFile ReadFile(SqliteDataReader r) => new()
    {
        Id = (long)r["id"],
        WorkspaceId = (long)r["workspace_id"],
        Name = (string)r["name"],
        Sha256 = (string)r["sha256"],
        Length = (long)r["length"],
        CreatedUtc = ParseUtc(r["created_utc"]),
    };

    private static ImportRecord ReadImport(SqliteDataReader r) => new()
    {
        Id = (long)r["id"],
        WorkspaceId = (long)r["workspace_id"],
        FileId = (long)r["file_id"],
        FileName = (string)r["file_name"],
        ProfileId = r["profile_id"] is long profile ? profile : null,
        ProfileName = (string)r["profile_name"],
        ProfileJson = (string)r["profile_json"],
        SnapshotJson = (string)r["snapshot_json"],
        ItemCount = (int)(long)r["item_count"],
        ErrorCount = (int)(long)r["error_count"],
        BlockingErrorCount = (int)(long)r["blocking_error_count"],
        WarningCount = (int)(long)r["warning_count"],
        ChangeSetJson = Text(r, "change_set_json"),
        ComparedUtc = r["compared_utc"] is string compared ? ParseUtc(compared) : null,
        Status = Enum.Parse<ImportStatus>((string)r["status"]),
        CreatedUtc = ParseUtc(r["created_utc"]),
        CreatedBy = (string)r["created_by"],
    };

    private static ImportApply ReadApply(SqliteDataReader r) => new(
        (long)r["import_id"],
        (string)r["journal_id"],
        JsonSerializer.Deserialize<List<string>>((string)r["change_ids"]) ?? [],
        ParseUtc(r["utc"]));
}
