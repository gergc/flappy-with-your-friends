using Microsoft.EntityFrameworkCore;
using FlappyServer;
using FlappyServer.Persistence;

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
if (args is ["--migrate"] or ["--migrate", "--legacy-dir", _])
{
    LegacyImport.Migrate(connectionString, args.Length == 3 ? args[2] : null);
    return;
}
if (args is ["--migrate-to", _])
{
    DatabaseMigration.Run(connectionString, args[1]);
    return;
}
if (args is ["--import-json" or "--cleanup-import", var directory])
{
    LegacyImport.Run(connectionString, directory, args[0] == "--cleanup-import");
    return;
}
if (args is ["--schema-status"])
{
    using var db = FlappyDbFactory.Open(connectionString);
    Console.WriteLine(db.Database.GetMigrations().SequenceEqual(db.Database.GetAppliedMigrations()) ? "current" : "migration-required");
    return;
}
if (args is ["--create-admin", var username])
{
    if (!Console.IsInputRedirected) throw new ArgumentException("Pipe the new admin password on standard input.");
    using var adminStorage = new GameDatabase(connectionString);
    var adminAccounts = new Accounts(new RelationalStore(adminStorage, "Accounts"));
    var audit = adminAccounts.Audit.Begin("Deployment operator", "Provision administrator", username, "Admin");
    var created = adminAccounts.ProvisionAdmin(username, Console.ReadLine() ?? "");
    adminAccounts.Audit.Finish(audit, created.Error == null ? "Succeeded" : "Rejected");
    if (created.Error != null) throw new InvalidOperationException(created.Error);
    adminAccounts.Logout(created.Token);
    Console.WriteLine($"Provisioned admin account {created.Name}.");
    return;
}
if (args.Length != 0) throw new ArgumentException("Unknown Flappy command.");
using var storage = new GameDatabase(connectionString, migrateOnStartup: true);
RelationalStore Store(string name) => new(storage, name);
var leaderboard = new Leaderboard(Store("Leaderboard"));
var chat = new Chat(Store("Chat"));
var accounts = new Accounts(Store("Accounts"));
var records = new CrewRecords(Store("CrewRecords"));
var settings = new Settings(Store("Settings"));
var gameplay = new GameplaySettings(Store("Gameplay"));
var ratings = new Ratings(Store("Ratings"));
var changelog = new Changelog(Store("Changelog"));
using var stats = new Stats(Store("Stats"));
var app = Bootstrap.Create(leaderboard: leaderboard, chat: chat, accounts: accounts, records: records,
    stats: stats, settings: settings, gameplay: gameplay, ratings: ratings, changelog: changelog);
new GuestPreferences(storage, stats).Map(app, changelog);
app.MapGet("/ready", () =>
{
    try
    {
        var ready = storage.Read(db => db.Database.GetMigrations().SequenceEqual(db.Database.GetAppliedMigrations()));
        return ready ? Results.Ok() : Results.StatusCode(503);
    }
    catch { return Results.StatusCode(503); }
});
app.Run();
