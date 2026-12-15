using System.Text.Json;

internal static class JsonCodec
{
    public static List<Reading> Read(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new FormatException("JSON root must be an array.");

        var readings = new List<Reading>();
        foreach (var element in doc.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new FormatException("JSON array element must be an object.");

            if (!element.TryGetProperty("sensor", out var sensorProp) || sensorProp.ValueKind != JsonValueKind.String)
                throw new FormatException("Missing or invalid 'sensor' property.");

            if (!element.TryGetProperty("timestamp", out var tsProp) || tsProp.ValueKind != JsonValueKind.String)
                throw new FormatException("Missing or invalid 'timestamp' property.");

            if (!element.TryGetProperty("value", out var valProp) || valProp.ValueKind != JsonValueKind.Number)
                throw new FormatException("Missing or invalid 'value' property.");

            var sensor = sensorProp.GetString()!;
            var timestamp = SensorLog.ParseIsoTimestamp(tsProp.GetString()!);
            var value = valProp.GetDouble();

            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new FormatException("JSON value cannot be NaN or Infinity.");

            readings.Add(new Reading(sensor, timestamp, value));
        }

        return readings;
    }

    public static void Write(Stream stream, IEnumerable<Reading> readings)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });

        writer.WriteStartArray();
        foreach (var r in readings)
        {
            writer.WriteStartObject();
            writer.WriteString("sensor", r.Sensor);
            writer.WriteString("timestamp", SensorLog.FormatIsoUtc(r.Timestamp));
            writer.WriteNumber("value", r.Value);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
    }
}
