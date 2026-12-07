using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace FlappyServer;

/// <summary>
/// Builds the whole game app (static web client + WebSocket lobby). Shared by
/// Program.cs and the test harness so tests exercise the real pipeline.
/// </summary>
public static class Bootstrap
{
    public static WebApplication Create(Action<string>? log = null, string? url = null, Leaderboard? leaderboard = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
        builder.WebHost.UseUrls(url ?? $"http://0.0.0.0:{port}");

        var app = builder.Build();
        leaderboard ??= new Leaderboard();
        var hub = new GameHub(log ?? (msg => Console.WriteLine($"[flappy] {msg}")), leaderboard);

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.Map("/ws", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await hub.HandleAsync(ws);
        });

        // ---- leaderboard API (shared by MP rounds and single-player scores) ----
        app.MapGet("/api/leaderboard", () =>
            Results.Json(new { entries = leaderboard.Top(10) }));

        app.MapPost("/api/score", (Func<HttpContext, Task<IResult>>)(ctx => PostScoreAsync(ctx, leaderboard)));

        app.MapGet("/health", () => Results.Json(new { ok = true, players = hub.PlayerCount() }));

        // Gameplay music phase manifest: derived by scanning wwwroot/audio for
        // recorded Phase_N_Entry/Loop pairs (any count), with the configurable
        // BPM ramp attached. The web client preloads everything listed here.
        var music = MusicPhases.Build(Path.Combine(app.Environment.ContentRootPath, "wwwroot", "audio"));
        app.MapGet("/api/music", () => Results.Json(music));

        // Version shown in the landing-page corner. Source of truth is the
        // assembly version (set in FlappyServer.csproj, bumped per release);
        // APP_VERSION env var overrides it if ever needed.
        app.MapGet("/api/version", () => Results.Json(new { version = ResolveVersion() }));
        return app;
    }

    private static string ResolveVersion()
    {
        var env = Environment.GetEnvironmentVariable("APP_VERSION");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();

        var asm = typeof(Bootstrap).Assembly;
        var info = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(asm)?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) info = asm.GetName().Version?.ToString();
        info ??= "dev";
        var plus = info.IndexOf('+');           // strip any source-revision suffix
        if (plus >= 0) info = info[..plus];
        return info;
    }

    private static async Task<IResult> PostScoreAsync(HttpContext ctx, Leaderboard leaderboard)
    {
        ScorePost? post;
        try { post = await ctx.Request.ReadFromJsonAsync<ScorePost>(); }
        catch { return Results.BadRequest(); }
        if (post is null || string.IsNullOrWhiteSpace(post.Name) ||
            post.Score < 0 || post.Score > Leaderboard.MaxScore)
            return Results.BadRequest();
        leaderboard.Submit(post.Name, post.Score);
        return Results.Ok();
    }

    private sealed record ScorePost(string? Name, int Score);
}