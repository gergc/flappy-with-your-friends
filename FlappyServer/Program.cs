using FlappyServer;

// Build-time mode: render the web client's audio assets and exit.
if (args.Length >= 2 && args[0] == "--render-assets")
{
    AssetRenderer.Render(args[1]);
    return;
}

// One container = the whole game: static web client + WebSocket lobby server.
// Port comes from $PORT (unRAID templates) or defaults to 8080; a reverse
// proxy (nginx/SWAG/Caddy) terminates TLS for your domain and forwards here.
var connectionString = Environment.GetEnvironmentVariable("FLAPPY_POSTGRES")
    ?? throw new InvalidOperationException("Set FLAPPY_POSTGRES to the Flappy PostgreSQL connection string.");
using var storage = new PostgresStorage(connectionString);
var leaderboard = new Leaderboard(storage.Open("Leaderboard", "leaderboard.json"));
var chat = new Chat(storage.Open("Chat", "chat.json"));
var accounts = new Accounts(storage.Open("Accounts", "accounts.json"));
var records = new CrewRecords(storage.Open("CrewRecords", "endurance.json"));
var settings = new Settings(storage.Open("Settings", "settings.json"));
var gameplay = new GameplaySettings(storage.Open("Gameplay", "gameplay.json"));
var ratings = new Ratings(storage.Open("Ratings", "ratings.json"));
var changelog = new Changelog(storage.Open("Changelog", "changelog.json"));
using var stats = new Stats(storage.Open("Stats", "flaps.json"));
Bootstrap.Create(leaderboard: leaderboard, chat: chat, accounts: accounts, records: records,
    stats: stats, settings: settings, gameplay: gameplay, ratings: ratings, changelog: changelog).Run();
