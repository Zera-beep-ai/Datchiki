using System.Globalization;
using Microsoft.Data.Sqlite;

public sealed class SensorLog : IDisposable
{
    private readonly string _connectionString;
    private bool _disposed;

    public SensorLog(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("Database path cannot be empty.", nameof(databasePath));

        var fullPath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS Readings (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Sensor TEXT NOT NULL,
                TimestampTicks INTEGER NOT NULL,
                Value REAL NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_Readings_Order ON Readings (TimestampTicks, Sensor, Value);
            CREATE INDEX IF NOT EXISTS IX_Readings_Sensor_Value ON Readings (Sensor, Value);
            """);
    }

    public void Append(IReadOnlyCollection<Reading> readings)
    {
        ArgumentNullException.ThrowIfNull(readings);
        if (readings.Count > 0)
            ExecuteInTransaction((conn, tx) => InsertBatch(conn, tx, readings));
    }

    public int Count()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Readings;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public (DateTime First, DateTime Last, double Average) Summary(string? sensor = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sensor is null
            ? "SELECT COUNT(*), MIN(TimestampTicks), MAX(TimestampTicks), AVG(Value) FROM Readings;"
            : "SELECT COUNT(*), MIN(TimestampTicks), MAX(TimestampTicks), AVG(Value) FROM Readings WHERE Sensor = $sensor;";

        if (sensor is not null)
            cmd.Parameters.AddWithValue("$sensor", sensor);

        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) == 0)
            throw new InvalidOperationException("No readings found for summary.");

        return (
            new DateTime(reader.GetInt64(1), DateTimeKind.Utc),
            new DateTime(reader.GetInt64(2), DateTimeKind.Utc),
            reader.GetDouble(3)
        );
    }

    public IReadOnlyList<Reading> ValuesAbove(double threshold, string? sensor = null)
    {
        if (double.IsNaN(threshold))
            throw new ArgumentException("Threshold cannot be NaN.", nameof(threshold));

        return QueryReadings(sensor, threshold).ToList();
    }

    public int ImportCsv(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ExecuteInTransaction((conn, tx) =>
        {
            var items = CsvCodec.Read(reader);
            InsertBatch(conn, tx, items);
            return items.Count;
        });
    }

    public int ImportJson(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return ExecuteInTransaction((conn, tx) =>
        {
            var items = JsonCodec.Read(stream);
            InsertBatch(conn, tx, items);
            return items.Count;
        });
    }

    public void ExportCsv(TextWriter writer, string? sensor = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        CsvCodec.Write(writer, QueryReadings(sensor));
    }

    public void ExportJson(Stream stream, string? sensor = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        JsonCodec.Write(stream, QueryReadings(sensor));
    }

    public void Reset() => Execute("DELETE FROM Readings;");

    public void Dispose() => _disposed = true;

    private SqliteConnection OpenConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private void Execute(string sql)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private void ExecuteInTransaction(Action<SqliteConnection, SqliteTransaction> action) =>
        ExecuteInTransaction((conn, tx) => { action(conn, tx); return 0; });

    private T ExecuteInTransaction<T>(Func<SqliteConnection, SqliteTransaction, T> func)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        try
        {
            var result = func(conn, tx);
            tx.Commit();
            return result;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static void InsertBatch(SqliteConnection conn, SqliteTransaction tx, IEnumerable<Reading> readings)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO Readings (Sensor, TimestampTicks, Value) VALUES ($s, $t, $v);";

        var pS = cmd.Parameters.Add("$s", SqliteType.Text);
        var pT = cmd.Parameters.Add("$t", SqliteType.Integer);
        var pV = cmd.Parameters.Add("$v", SqliteType.Real);

        foreach (var r in readings)
        {
            if (r?.Sensor is null || double.IsNaN(r.Value) || double.IsInfinity(r.Value))
                throw new ArgumentException("Invalid reading data.");

            pS.Value = r.Sensor;
            pT.Value = ToUtc(r.Timestamp).Ticks;
            pV.Value = r.Value;
            cmd.ExecuteNonQuery();
        }
    }

    private IEnumerable<Reading> QueryReadings(string? sensor, double? minThreshold = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var conditions = new List<string>();
        if (sensor is not null)
        {
            conditions.Add("Sensor = $sensor");
            cmd.Parameters.AddWithValue("$sensor", sensor);
        }
        if (minThreshold.HasValue)
        {
            conditions.Add("Value >= $threshold");
            cmd.Parameters.AddWithValue("$threshold", minThreshold.Value);
        }

        var where = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : "";
        cmd.CommandText = $"SELECT Sensor, TimestampTicks, Value FROM Readings {where} ORDER BY TimestampTicks ASC, Sensor ASC, Value ASC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            yield return new Reading(
                reader.GetString(0),
                new DateTime(reader.GetInt64(1), DateTimeKind.Utc),
                reader.GetDouble(2)
            );
        }
    }

    internal static DateTime ToUtc(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc)
    };

    internal static string FormatIsoUtc(DateTime dt) =>
        ToUtc(dt).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    internal static DateTime ParseIsoTimestamp(string text)
    {
        if (string.IsNullOrWhiteSpace(text) ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
            throw new FormatException($"Invalid ISO 8601 timestamp: '{text}'.");

        bool hasZone = text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                       (text.Length >= 6 && (text[^6] is '+' or '-' || text[^3] is '+' or '-'));
        if (!hasZone)
            throw new FormatException($"Timestamp must contain time zone: '{text}'.");

        return dto.UtcDateTime;
    }
}
