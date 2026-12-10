using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal sealed class GuestPreferences(GameDatabase database)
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

    internal void Map(WebApplication app, Changelog changelog)
    {
        app.MapPost("/api/device", (HttpContext ctx, Enrollment input) => database.Read(db =>
        {
            var key = Key(ctx);
            GuestDevice? device = key == null ? null : db.GuestDevices.Find(key);
            if (device != null && db.FlappySettings.Find(key) is { } existing)
                return Results.Json(new { name = device.DisplayName, settings = View(existing) });
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            key = "device:" + Hash(token);
            var display = input.Name is { Length: 9 } n && Regex.IsMatch(n, @"^Bird[0-9]{5}$")
                ? n : $"Bird{RandomNumberGenerator.GetInt32(10000, 100000)}";
            db.GuestDevices.Add(new GuestDevice { TokenHash = key, DisplayName = display });
            var row = new FlappySetting { Player = key, ChangelogReadId = Math.Clamp(input.ReadId, 0, changelog.LatestId) };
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
        }));
        app.MapPut("/api/device/settings", (HttpContext ctx, Settings.Profile p) => database.Read(db =>
        {
            if (Key(ctx) is not { } key || db.FlappySettings.Find(key) is not { } row) return Results.Unauthorized();
            Apply(row, p);
            db.SaveChanges();
            return Results.NoContent();
        }));
        app.MapPost("/api/device/read/{id:long}", (HttpContext ctx, long id) => database.Read(db =>
        {
            if (Key(ctx) is not { } key) return Results.Unauthorized();
            if (id < 0 || id > changelog.LatestId) return Results.BadRequest();
            db.FlappySettings.Where(p => p.Player == key && (p.ChangelogReadId ?? 0) < id)
                .ExecuteUpdate(s => s.SetProperty(p => p.ChangelogReadId, id));
            return Results.NoContent();
        }));
    }
}
