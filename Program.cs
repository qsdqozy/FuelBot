using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Microsoft.Data.Sqlite;

string token = Environment.GetEnvironmentVariable("BOT_TOKEN")
    ?? throw new Exception("Токен не найден");
var bot = new TelegramBotClient(token);
string db = "Data Source=fuel.db";
string[] fuels = ["АИ-92", "АИ-95", "АИ-100", "Дизель", "Газ"];
Station[] stations = [
    new(1, "Лукойл", "ул. Крылова, 55", 61.28602, 73.37061, [0,1,2,3]),
    new(2, "Лукойл", "ул. Заячий Остров, 2", 61.25188, 73.35742, [0,1,3]),
    new(3, "Газпромнефть", "ул. Аэрофлотская, 31", 61.31466, 73.39028, [0,1,3]),
    new(4, "АртСевер", "ул. Декабристов, 1а", 61.241549, 73.481148, [0,1,3,4]),
    new(5, "АртСевер", "Нефтеюганское шоссе, 2а", 61.274405, 73.368387, [0,1,3,4])
];
var drafts = new Dictionary<long, Draft>();
var gate = new SemaphoreSlim(1);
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
var me = await bot.GetMe();
Console.WriteLine($"Бот @{me.Username} запущен!");
bot.OnMessage += OnMessage;
bot.OnUpdate += OnUpdate;
await Task.Delay(Timeout.Infinite);

ReplyKeyboardMarkup MainMenu() => new(new KeyboardButton[][] {
    ["Найти ближайшую АЗС"], ["Все заправки"], ["Сообщить о наличии топлива"]
}) { ResizeKeyboard = true };

async Task OnMessage(Message msg, UpdateType type)
{
    if (msg.Chat.Type != ChatType.Private || type != UpdateType.Message) return;
    await gate.WaitAsync();
    try
    {
        long chat = msg.Chat.Id;
        if (msg.Text is "/start" or "Главное меню")
        {
            drafts.Remove(chat);
            await bot.SendMessage(chat, "Топливо Сургут. Выберите действие.", replyMarkup: MainMenu());
        }
        else if (msg.Text == "Найти ближайшую АЗС")
        {
            drafts.Remove(chat);
            var keyboard = new ReplyKeyboardMarkup(new KeyboardButton[][] {
                [new KeyboardButton("Отправить геолокацию") { RequestLocation = true }], ["Главное меню"]
            }) { ResizeKeyboard = true };
            await bot.SendMessage(chat, "Отправьте своё местоположение.", replyMarkup: keyboard);
        }
        else if (msg.Location is { } loc)
        {
            drafts.Remove(chat);
            var nearest = stations.MinBy(s => Distance(loc.Latitude, loc.Longitude, s.Lat, s.Lon))!;
            double km = Distance(loc.Latitude, loc.Longitude, nearest.Lat, nearest.Lon);
            await bot.SendMessage(chat, $"Ближайшая АЗС из нашего списка\nРасстояние по прямой: {km:F2} км\n\n" + Card(nearest), replyMarkup: MainMenu());
            await bot.SendLocation(chat, nearest.Lat, nearest.Lon);
        }
        else if (msg.Text == "Все заправки")
        {
            drafts.Remove(chat);
            await bot.SendMessage(chat, string.Join("\n\n", stations.Select(Card)), replyMarkup: MainMenu());
        }
        else if (msg.Text == "Сообщить о наличии топлива")
        {
            drafts.Remove(chat);
            var rows = stations.Select(s => new[] { InlineKeyboardButton.WithCallbackData($"{s.Name}: {s.Address}", $"station:{s.Id}") }).ToArray();
            await bot.SendMessage(chat, "Выберите заправку.", replyMarkup: new InlineKeyboardMarkup(rows));
        }
    }
    catch (Exception ex) { Console.WriteLine($"Ошибка: {ex.GetType().Name}"); }
    finally { gate.Release(); }
}

async Task OnUpdate(Update update)
{
    if (update.CallbackQuery is not { } q || q.Message is not { } msg || msg.Chat.Type != ChatType.Private) return;
    await gate.WaitAsync();
    try
    {
        long chat = msg.Chat.Id;
        await bot.AnswerCallbackQuery(q.Id);
        string[] parts = (q.Data ?? "").Split(':');
        if (parts.Length == 2 && parts[0] == "station" && int.TryParse(parts[1], out int id))
        {
            var station = stations.FirstOrDefault(s => s.Id == id);
            if (station == null) return;
            var draft = new Draft(station, msg.MessageId);
            drafts[chat] = draft;
            await bot.EditMessageText(chat, msg.MessageId, $"{station.Name}, {station.Address}\nНажимайте на топливо: не указано → есть → нет. Затем сохраните.", replyMarkup: FuelKeyboard(draft));
            return;
        }
        if (!drafts.TryGetValue(chat, out var d) || d.MessageId != msg.MessageId) return;
        if (parts.Length == 2 && parts[0] == "fuel" && int.TryParse(parts[1], out int f) && d.Station.Fuels.Contains(f))
        {
            d.Values[f] = (d.Values[f] + 1) % 3;
            await bot.EditMessageReplyMarkup(chat, msg.MessageId, replyMarkup: FuelKeyboard(d));
        }
        else if (q.Data == "save")
        {
            if (d.Values.All(v => v == 0))
            {
                await bot.SendMessage(chat, "Отметьте хотя бы один вид топлива.");
                return;
            }
            Save(d);
            drafts.Remove(chat);
            await bot.EditMessageText(chat, msg.MessageId, "Отметки сохранены.\n\n" + Card(d.Station));
            await bot.SendMessage(chat, "Выберите действие.", replyMarkup: MainMenu());
        }
        else if (q.Data == "cancel")
        {
            drafts.Remove(chat);
            await bot.EditMessageText(chat, msg.MessageId, "Изменения отменены.");
        }
    }
    catch (Exception ex) { Console.WriteLine($"Ошибка: {ex.GetType().Name}"); }
    finally { gate.Release(); }
}

InlineKeyboardMarkup FuelKeyboard(Draft d)
{
    var rows = d.Station.Fuels.Select(f => new[] { InlineKeyboardButton.WithCallbackData($"{fuels[f]}: {Status(d.Values[f], true)}", $"fuel:{f}") }).ToList();
    rows.Add([InlineKeyboardButton.WithCallbackData("Сохранить", "save")]);
    rows.Add([InlineKeyboardButton.WithCallbackData("Отмена", "cancel")]);
    return new InlineKeyboardMarkup(rows);
}

string Status(int value, bool draft = false) => value switch { 1 => "Есть", 2 => "Нет", _ => draft ? "Не указано" : "Нет данных" };

string Card(Station s)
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
        if (reports.TryGetValue(f, out var r)) lines.Add($"{fuels[f]}: {Status(r.Status)} ({r.Time})");
        else lines.Add($"{fuels[f]}: Нет данных");
    }
    lines.Add("По последним отметкам пользователей; наличие не гарантируется.");
    return string.Join("\n", lines);
}

void Save(Draft d)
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

double Distance(double lat1, double lon1, double lat2, double lon2)
{
    double rad = Math.PI / 180;
    double a = Math.Pow(Math.Sin((lat2-lat1)*rad/2),2) + Math.Cos(lat1*rad)*Math.Cos(lat2*rad)*Math.Pow(Math.Sin((lon2-lon1)*rad/2),2);
    return 6371 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a,0,1)));
}

record Station(int Id, string Name, string Address, double Lat, double Lon, int[] Fuels);
record Draft(Station Station, int MessageId) { public int[] Values { get; } = new int[5]; }