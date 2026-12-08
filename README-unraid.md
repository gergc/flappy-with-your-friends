# Flappy With Your Friends — unRAID deployment

One Docker container serves everything: the web client (static files) and the
WebSocket lobby server on a single port (default **8080**, override with `PORT`).
TLS is terminated by your reverse proxy; the browser talks `wss://` to the same
host and path.

## 1. Build the image

On the unRAID box (or anywhere with docker), from the `flappy-exe` folder:

```
docker build -t flappy:latest .
```

## 2. Run it

Plain docker:

```
docker run -d --name flappy --restart unless-stopped -p 8080:8080 \
  -v /mnt/user/appdata/flappy:/app/data flappy:latest
```

(The volume keeps the leaderboard, the global chat history, player accounts,
and the all-time flap counter across container rebuilds — see `LEADERBOARD_FILE`
/ `CHAT_FILE` / `ACCOUNTS_FILE` / `FLAPS_FILE` in the Dockerfile.)

Or in the unRAID UI: Docker tab → Add Container →
- Repository: `flappy:latest` (after building on the box, or push to a registry)
- Console flag: none needed (port is baked in)
- Port mapping: `8080` → `8080` (or any host port you like)
- Path mapping (optional, recommended): `/mnt/user/appdata/flappy` → `/app/data`
  (the CA template maps this for you — it keeps the leaderboard, chat history,
  and accounts across updates)

Health check: `http://<unraid-ip>:8080/health` returns `{"ok":true,"players":N}`.

## 3. Reverse proxy for your domain

**Caddy** (simplest — automatic HTTPS):

```
game.example.com {
    reverse_proxy 127.0.0.1:8080
}
```

**nginx**:

```
server {
    listen 443 ssl;
    server_name game.example.com;
    # ssl_certificate ...;  (your cert of choice)

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;      # WebSocket upgrade
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_read_timeout 3600s;                    # keep long-lived WS alive
    }
}
```

**SWAG / reverse proxy apps**: same idea — forward the domain to the container
with WebSocket upgrade support enabled (most templates have a "Websockets"
toggle) and a long read timeout.

The client picks `wss://` automatically when the page is served over HTTPS,
so no configuration is needed in the game itself.

## 4. Notes

- The music (`wwwroot/audio/*.wav`) is the shipped "Wing It!" arcade
  soundtrack: title / lobby / dead cues plus the adaptive `Phase_N` gameplay
  score. It ships inside the image; the server scans the folder at startup and
  serves the phase list at `/api/music`, so dropping in more `Phase_N_Entry` /
  `Phase_N_Loop` pairs needs no code change. The flap quack is still rendered
  by the C# synth at build time (`--render-assets`).
- Multiplayer is a single shared lobby: everyone who opens the page plays
  together, readying up between synchronized rounds.