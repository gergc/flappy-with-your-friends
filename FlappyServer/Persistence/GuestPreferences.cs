using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal sealed class GuestPreferences(GameDatabase database, Stats stats)
{
    private const string Cookie = "fwyf-device";
    internal sealed record Enrollment(string? Name, Settings.Profile? Settings, long ReadId);

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
    internal static string? Key(HttpContext ctx) => ctx.Request.Cookies[Cookie] is { Length: 64 } token && token.All(Uri.IsHexDigit)
        ? "device:" + Hash(token) : null;

    private static object View(FlappySetting p) => new { p.Music, p.Sfx, p.Fps, p.LiveScores, p.FlapSounds, p.OtherFlapSounds, p.Muted, p.ChangelogReadId };
    private static void Apply(FlappySetting row, Settings.Profile? profile)
    {
        var p = (profile ?? new Settings.Profile()).Clamped();
        row.Music = p.Music; row.Sfx = p.Sfx; row.Fps = p.Fps; row.LiveScores = p.LiveScores;
        row.Muted = p.Muted; row.FlapSounds = p.FlapSounds; row.OtherFlapSounds = p.OtherFlapSounds;
    }

    internal const int MaxDevices = 50_000;
    private readonly Dictionary<string, int> enrollments = new();
    private long windowStart = -1;
    private int total;

    // Called under the database gate, only for a new device. The global limit
    // also bounds the number of source keys kept for this minute.
    private bool Admit(string source)
    {
        long now = Environment.TickCount64;
        if (windowStart < 0 || now - windowStart >= 60_000) { enrollments.Clear(); total = 0; windowStart = now; }
        if (total >= 120 || enrollments.GetValueOrDefault(source) >= 20) return false;
        total++;
        enrollments[source] = enrollments.GetValueOrDefault(source) + 1;
        return true;
    }

    internal void Prune(DateTime cutoff)
    {
        lock (stats.SyncRoot)
        lock (stats.CounterGate)
        {
            stats.Flush(requireSuccess: true);
            var removed = database.Atomic(() => database.Read(db =>
            {
                var expired = db.GuestDevices.Where(d => d.LastActiveUtc < cutoff);
                var keys = expired.Select(d => d.TokenHash).ToArray();
                if (keys.Length > 0)
                {
                    db.FlappySettings.Where(s => expired.Any(d => d.TokenHash == s.Player)).ExecuteDelete();
                    db.FlappyPlayerStats.Where(s => expired.Any(d => d.TokenHash == s.Player)).ExecuteDelete();
                    expired.ExecuteDelete();
                }
                return keys;
            }));
            stats.ForgetDevices(removed);
        }
    }

    internal static string? ActiveKey(HttpContext ctx, GameDatabase? database)
    {
        var key = Key(ctx);
        if (database == null || key == null) return key;
        return database.Read(db =>
        {
            if (db.GuestDevices.Find(key) is not { } device) return null;
            Touch(device);
            db.SaveChanges();
            return key;
        });
    }

    private static void Touch(GuestDevice device)
    {
        var now = DateTime.UtcNow;
        if (device.LastActiveUtc < now.AddHours(-1)) device.LastActiveUtc = now;
    }

    internal void Map(WebApplication app, Changelog changelog)
    {
        void Sweep()
        {
            try { Prune(DateTime.UtcNow.AddDays(-90)); }
            catch (Exception e) { ServerLog.Error($"Guest expiry failed: {e.GetBaseException().Message}"); }
        }
        Sweep();
        var timer = new Timer(_ => Sweep(), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        app.Lifetime.ApplicationStopping.Register(timer.Dispose);
        app.MapPost("/api/device", (HttpContext ctx, Enrollment input) =>
        {
            var latest = changelog.LatestId;
            return database.Read<IResult>(db =>
            {
                var key = Key(ctx);
                GuestDevice? device = key == null ? null : db.GuestDevices.Find(key);
                if (device != null && db.FlappySettings.Find(key) is { } existing)
                {
                    Touch(device);
                    db.SaveChanges();
                    return Results.Json(new { name = device.DisplayName, settings = View(existing) });
                }
                if (!Admit(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown") || db.GuestDevices.Count() >= MaxDevices)
                    return Results.StatusCode(StatusCodes.Status429TooManyRequests);
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                key = "device:" + Hash(token);
                var display = input.Name is { Length: 9 } n && Regex.IsMatch(n, @"^Bird[0-9]{5}$")
                    ? n : $"Bird{RandomNumberGenerator.GetInt32(10000, 100000)}";
                db.GuestDevices.Add(new GuestDevice { TokenHash = key, DisplayName = display, LastActiveUtc = DateTime.UtcNow });
                var row = new FlappySetting { Player = key, ChangelogReadId = Math.Clamp(input.ReadId, 0, latest) };
                Apply(row, input.Settings);
                db.FlappySettings.Add(row);
                db.SaveChanges();
                ctx.Response.Cookies.Append(Cookie, token, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Path = "/",
                    Secure = ctx.Request.IsHttps,
                    MaxAge = TimeSpan.FromDays(365)
                });
                return Results.Json(new { name = display, settings = View(row) });
            });
        });
        app.MapPut("/api/device/settings", (HttpContext ctx, Settings.Profile p) => database.Read(db =>
        {
            if (Key(ctx) is not { } key || db.FlappySettings.Find(key) is not { } row || db.GuestDevices.Find(key) is not { } device) return Results.Unauthorized();
            Touch(device);
            Apply(row, p);
            db.SaveChanges();
            return Results.NoContent();
        }));
        app.MapPost("/api/device/read/{id:long}", (HttpContext ctx, long id) =>
        {
            if (id < 0 || id > changelog.LatestId) return Results.BadRequest();
            return database.Read<IResult>(db =>
            {
                if (Key(ctx) is not { } key || db.GuestDevices.Find(key) is not { } device || db.FlappySettings.Find(key) is not { } row)
                    return Results.Unauthorized();
                Touch(device);
                row.ChangelogReadId = Math.Max(row.ChangelogReadId ?? 0, id);
                db.SaveChanges();
                return Results.NoContent();
            });
        });
    }
}
