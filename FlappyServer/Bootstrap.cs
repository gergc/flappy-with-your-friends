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
    public static WebApplication Create(Action<string>? log = null, string? url = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var port = Environment.GetEnvironmentVariable("PORT") ?? "8080";
        builder.WebHost.UseUrls(url ?? $"http://0.0.0.0:{port}");

        var app = builder.Build();
        var hub = new GameHub(log ?? (msg => Console.WriteLine($"[flappy] {msg}")));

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

        app.MapGet("/health", () => Results.Json(new { ok = true, players = hub.PlayerCount() }));
        return app;
    }
}