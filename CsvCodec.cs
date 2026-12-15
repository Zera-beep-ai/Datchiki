using System.Globalization;
using System.Text;

internal static class CsvCodec
{
    public static List<Reading> Read(TextReader reader)
    {
        var rows = ReadRecords(reader).ToList();
        if (rows.Count == 0)
            throw new FormatException("CSV input is empty or missing header.");

        var header = rows[0];
        if (header.Count != 3 ||
            header[0] != "sensor" ||
            header[1] != "timestamp" ||
            header[2] != "value")
        {
            throw new FormatException("Invalid CSV header. Expected: sensor,timestamp,value");
        }

        var readings = new List<Reading>(rows.Count - 1);
        for (int i = 1; i < rows.Count; i++)
        {
            var fields = rows[i];
            if (fields.Count != 3)
                throw new FormatException($"Invalid column count at record {i}.");

            var sensor = fields[0];
            var timestamp = SensorLog.ParseIsoTimestamp(fields[1]);
            var value = ParseDoubleInvariant(fields[2]);

            readings.Add(new Reading(sensor, timestamp, value));
        }

        return readings;
    }

    public static void Write(TextWriter writer, IEnumerable<Reading> readings)
    {
        writer.Write("sensor,timestamp,value\n");
        foreach (var r in readings)
        {
            writer.Write(EscapeField(r.Sensor));
            writer.Write(',');
            writer.Write(SensorLog.FormatIsoUtc(r.Timestamp));
            writer.Write(',');
            writer.Write(r.Value.ToString("R", CultureInfo.InvariantCulture));
            writer.Write('\n');
        }
        writer.Flush();
    }

    private static double ParseDoubleInvariant(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new FormatException($"Invalid numeric value: '{text}'.");
        }
        return value;
    }

    private static string EscapeField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) >= 0)
            return "\"" + value.Replace("\"", "\"\"") + "\"";

        return value;
    }

    private static IEnumerable<List<string>> ReadRecords(TextReader reader)
    {
        var record = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldStarted = false;

        int ch;
        while ((ch = reader.Read()) != -1)
        {
            char c = (char)ch;

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else
            {
                if (c == '"')
                {
                    if (fieldStarted)
                        throw new FormatException("Unexpected quote inside unquoted CSV field.");
                    inQuotes = true;
                    fieldStarted = true;
                }
                else if (c == ',')
                {
                    record.Add(field.ToString());
                    field.Clear();
                    fieldStarted = false;
                }
                else if (c == '\r')
                {
                    if (reader.Peek() == '\n')
                        reader.Read();

                    record.Add(field.ToString());
                    field.Clear();
                    fieldStarted = false;
                    yield return record;
                    record = new List<string>();
                }
                else if (c == '\n')
                {
                    record.Add(field.ToString());
                    field.Clear();
                    fieldStarted = false;
                    yield return record;
                    record = new List<string>();
                }
                else
                {
                    field.Append(c);
                    fieldStarted = true;
                }
            }
        }

        if (inQuotes)
            throw new FormatException("Unterminated quoted field in CSV.");

        if (fieldStarted || record.Count > 0)
        {
            record.Add(field.ToString());
            yield return record;
        }
    }
}
