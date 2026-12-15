using Microsoft.Data.Sqlite;

namespace Archive.Storage;

/// <summary>
/// PRD §12 설계를 적용한 SQLite 연결: 외래 키 ON, WAL, busy_timeout, safe journal용 synchronous=FULL,
/// schema_version 기반 마이그레이션. 활성 WAL 파일 복사는 금지이며 백업은 online backup API로만 수행한다.
/// </summary>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection _connection;

    public const int CurrentSchemaVersion = 2;

    private Database(SqliteConnection connection) => _connection = connection;

    public SqliteConnection Connection => _connection;

    public static Database Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        connection.Open();

        // 외래 키는 연결마다 기본 꺼져 있으므로 명시적으로 활성화 (PRD §12).
        Exec(connection, "PRAGMA foreign_keys = ON;");
        Exec(connection, "PRAGMA journal_mode = WAL;");
        Exec(connection, "PRAGMA synchronous = FULL;");
        Exec(connection, "PRAGMA busy_timeout = 5000;");

        var db = new Database(connection);
        db.Migrate();
        return db;
    }

    /// <summary>PRAGMA의 단일 값 반환 (문자열 변환 — synchronous 등은 숫자를 반환).</summary>
    public string Pragma(string name)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"PRAGMA {name};";
        return (cmd.ExecuteScalar() ?? string.Empty).ToString() ?? string.Empty;
    }

    public int AppliedSchemaVersion()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? 0 : (int)(long)v;
    }

    private void Migrate()
    {
        using var tx = _connection.BeginTransaction();
        foreach (var statement in DatabaseSchema.StatementsV1)
        {
            Exec(_connection, statement, tx);
        }

        // GA-003 v2 — plans.destination_root 추가(기존 DB 호환: 컬럼 존재 확인 후 추가)
        using (var col = _connection.CreateCommand())
        {
            col.Transaction = tx;
            col.CommandText = "SELECT COUNT(*) FROM pragma_table_info('plans') WHERE name = 'destination_root';";
            if ((long)(col.ExecuteScalar() ?? 0L) == 0)
            {
                Exec(_connection, "ALTER TABLE plans ADD COLUMN destination_root TEXT;", tx);
            }
        }

        // GA-008 — 복구 operation과 원본 격이 operation의 명시적 연결
        using (var col2 = _connection.CreateCommand())
        {
            col2.Transaction = tx;
            col2.CommandText = "SELECT COUNT(*) FROM pragma_table_info('operations') WHERE name = 'related_op_id';";
            if ((long)(col2.ExecuteScalar() ?? 0L) == 0)
            {
                Exec(_connection, "ALTER TABLE operations ADD COLUMN related_op_id TEXT;", tx);
            }
        }

        // RGA-005 — 계획 시점 보호·백업 정책 기록(실행 시 현재 값과 대조)
        foreach (var (colName, ddl) in new[] { ("protected_root", "ALTER TABLE plan_items ADD COLUMN protected_root INTEGER;"), ("backup_role", "ALTER TABLE plan_items ADD COLUMN backup_role INTEGER;") })
        {
            using var col3 = _connection.CreateCommand();
            col3.Transaction = tx;
            col3.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('plan_items') WHERE name = '{colName}';";
            if ((long)(col3.ExecuteScalar() ?? 0L) == 0)
            {
                Exec(_connection, ddl, tx);
            }
        }

        // RGA-004 — 활성 operation의 source_path 부분 고유 인덱스: 타 계획이 같은 파일을
        // 동시에 예약·실행하는 것을 DB 차원에서 차단한다(완료된 작업은 제외).
        Exec(_connection, """
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operations_active_source
            ON operations(source_path) WHERE source_path IS NOT NULL
              AND phase NOT IN ('COMMITTED','RESTORED','RESTORE_DONE','RESTORE_ABORTED','RESTORE_FAILED');
            """, tx);

        // GA-003 — 실행 예약 원자화: 동일 plan_item에 대한 operation 이중 생성을 DB 차원에서 차단
        Exec(_connection, """
            CREATE UNIQUE INDEX IF NOT EXISTS ux_operations_item
            ON operations(item_id) WHERE item_id IS NOT NULL;
            """, tx);

        var version = AppliedSchemaVersion();
        if (version < CurrentSchemaVersion)
        {
            using var insert = _connection.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO schema_migrations(version, applied_at_utc) VALUES ($v, $t);";
            insert.Parameters.AddWithValue("$v", CurrentSchemaVersion);
            insert.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("o"));
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>SQLite online backup API 경로. 활성 DB 파일의 단순 파일 복사 대신 사용 (PRD §12).</summary>
    public void BackupTo(string destinationPath)
    {
        using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        dest.Open();
        _connection.BackupDatabase(dest);
    }

    private static void Exec(SqliteConnection connection, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}
