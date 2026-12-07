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
Bootstrap.Create().Run();