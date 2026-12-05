using Microsoft.Data.Sqlite;

static class Database
{
    private const string db = "Data Source=fuel.db";

    public static void Initialize()
    {
        using (var connection = new SqliteConnection(db))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS reports (
                    station_id INTEGER NOT NULL, fuel INTEGER NOT NULL,
                    status INTEGER NOT NULL, updated TEXT NOT NULL,
                    PRIMARY KEY(station_id, fuel)
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public static string Status(int value, bool draft = false) => value switch { 1 => "Есть", 2 => "Нет", _ => draft ? "Не указано" : "Нет данных" };

    public static string Card(Station s)
    {
        using var connection = new SqliteConnection(db);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT fuel, status, updated FROM reports WHERE station_id = $id";
        cmd.Parameters.AddWithValue("$id", s.Id);
        using var reader = cmd.ExecuteReader();
        var reports = new Dictionary<int, (int Status, string Time)>();
        while (reader.Read()) reports[reader.GetInt32(0)] = (reader.GetInt32(1), reader.GetString(2));
        var lines = new List<string> { $"{s.Name} — {s.Address}" };
        foreach (int f in s.Fuels)
        {
            if (reports.TryGetValue(f, out var r)) lines.Add($"{StationData.Fuels[f]}: {Status(r.Status)} ({r.Time})");
            else lines.Add($"{StationData.Fuels[f]}: Нет данных");
        }
        lines.Add("По последним отметкам пользователей; наличие не гарантируется.");
        return string.Join("\n", lines);
    }

    public static void Save(Draft d)
    {
        using var connection = new SqliteConnection(db);
        connection.Open();
        using var tx = connection.BeginTransaction();
        foreach (int f in d.Station.Fuels)
        {
            if (d.Values[f] == 0) continue;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO reports (station_id, fuel, status, updated) VALUES ($id,$fuel,$status,$time)
                ON CONFLICT(station_id,fuel) DO UPDATE SET status=excluded.status, updated=excluded.updated;
                """;
            cmd.Parameters.AddWithValue("$id", d.Station.Id);
            cmd.Parameters.AddWithValue("$fuel", f);
            cmd.Parameters.AddWithValue("$status", d.Values[f]);
            cmd.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(5)).ToString("dd.MM.yyyy HH:mm"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
