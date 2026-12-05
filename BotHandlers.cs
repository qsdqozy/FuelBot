using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

class BotHandlers(TelegramBotClient bot)
{
    private readonly Dictionary<long, Draft> drafts = new();
    private readonly SemaphoreSlim gate = new(1);

    ReplyKeyboardMarkup MainMenu() => new(new KeyboardButton[][] {
        ["Найти ближайшую АЗС"], ["Все заправки"], ["Сообщить о наличии топлива"]
    }) { ResizeKeyboard = true };

    public async Task OnMessage(Message msg, UpdateType type)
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
                var nearest = StationData.Stations.MinBy(s => GeoHelper.Distance(loc.Latitude, loc.Longitude, s.Lat, s.Lon))!;
                double km = GeoHelper.Distance(loc.Latitude, loc.Longitude, nearest.Lat, nearest.Lon);
                await bot.SendMessage(chat, $"Ближайшая АЗС из нашего списка\nРасстояние по прямой: {km:F2} км\n\n" + Database.Card(nearest), replyMarkup: MainMenu());
                await bot.SendLocation(chat, nearest.Lat, nearest.Lon);
            }
            else if (msg.Text == "Все заправки")
            {
                drafts.Remove(chat);
                await bot.SendMessage(chat, string.Join("\n\n", StationData.Stations.Select(Database.Card)), replyMarkup: MainMenu());
            }
            else if (msg.Text == "Сообщить о наличии топлива")
            {
                drafts.Remove(chat);
                var rows = StationData.Stations.Select(s => new[] { InlineKeyboardButton.WithCallbackData($"{s.Name}: {s.Address}", $"station:{s.Id}") }).ToArray();
                await bot.SendMessage(chat, "Выберите заправку.", replyMarkup: new InlineKeyboardMarkup(rows));
            }
        }
        catch (Exception ex) { Console.WriteLine($"Ошибка: {ex.GetType().Name}"); }
        finally { gate.Release(); }
    }

    public async Task OnUpdate(Update update)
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
                var station = StationData.Stations.FirstOrDefault(s => s.Id == id);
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
                Database.Save(d);
                drafts.Remove(chat);
                await bot.EditMessageText(chat, msg.MessageId, "Отметки сохранены.\n\n" + Database.Card(d.Station));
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
        var rows = d.Station.Fuels.Select(f => new[] { InlineKeyboardButton.WithCallbackData($"{StationData.Fuels[f]}: {Database.Status(d.Values[f], true)}", $"fuel:{f}") }).ToList();
        rows.Add([InlineKeyboardButton.WithCallbackData("Сохранить", "save")]);
        rows.Add([InlineKeyboardButton.WithCallbackData("Отмена", "cancel")]);
        return new InlineKeyboardMarkup(rows);
    }
}
