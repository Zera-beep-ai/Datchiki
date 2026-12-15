using System.Text;

var dbPath = Path.Combine(Path.GetTempPath(), $"sensor_demo_{Guid.NewGuid():N}.db");
try
{
    using var log = new SensorLog(dbPath);
    log.Append([
        new Reading("t-01", DateTime.UtcNow, 21.4),
        new Reading("t-02", DateTime.UtcNow.AddSeconds(1), -3.5)
    ]);

    Console.WriteLine($"Всего записей: {log.Count()}");
    using var ms = new MemoryStream();
    log.ExportJson(ms);
    Console.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
}
finally
{
    if (File.Exists(dbPath)) File.Delete(dbPath);
    if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal");
    if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm");
}

public sealed record Reading(string Sensor, DateTime Timestamp, double Value);
