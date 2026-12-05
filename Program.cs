using Telegram.Bot;

string token = Environment.GetEnvironmentVariable("BOT_TOKEN")
    ?? throw new Exception("Токен не найден");
var bot = new TelegramBotClient(token);
Database.Initialize();
var me = await bot.GetMe();
Console.WriteLine($"Бот @{me.Username} запущен!");
var handlers = new BotHandlers(bot);
bot.OnMessage += handlers.OnMessage;
bot.OnUpdate += handlers.OnUpdate;
await Task.Delay(Timeout.Infinite);
