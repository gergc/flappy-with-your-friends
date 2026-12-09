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

## 2. Configure PostgreSQL and run Flappy

Flappy requires a dedicated database on PostgreSQL 18 or newer. Accounts,
sessions, chat, leaderboard scores, crew records, competitive ratings, settings,
gameplay tuning, and flap statistics live in PostgreSQL. Run one Flappy server
per database.

On Unraid, the target PostgreSQL endpoint is `10.0.0.199:5432` and the database
name is `flappy`. Use a dedicated login role that owns the database. If you
need to provision the role, connect as the PostgreSQL administrator and run:

```sql
CREATE ROLE flappy_app LOGIN;
\password flappy_app
ALTER DATABASE flappy OWNER TO flappy_app;
```

Enter the password at the PostgreSQL prompt. Set `FLAPPY_POSTGRES` as a private
container variable. The server creates its tables on startup.

```text
Host=10.0.0.199;Port=5432;Database=flappy;Username=flappy_app;Password=<your password>
```

For a fresh install, use the Docker template with port `8080` and the
connection string above. With Docker CLI, pass the already configured
environment variable to the container:

```sh
docker run -d --name flappy --restart unless-stopped -p 8080:8080 \
  -e FLAPPY_POSTGRES flappy:latest
```

### Importing an existing JSON installation

At cutover, take a final backup of the old server's AppData directory after it
has finished writing. Start the PostgreSQL-backed build with the backup mounted
read-only (for example, `-v /mnt/user/appdata/flappy:/app/legacy:ro`) and set
`FLAPPY_IMPORT_DIR=/app/legacy` on its first start. The importer looks for
`accounts.json`, `chat.json`, `endurance.json`, `flaps.json`,
`gameplay.json`, `leaderboard.json`, `ratings.json`, and `settings.json`.
If the old installation used custom filenames, copy them to these names in the
backup directory.

Each store imports in a transaction. A restart skips stores already initialized
in PostgreSQL, including stores whose contents have since been deleted. Missing
files are allowed. Fix unreadable or malformed files in the backup and retry.
Retain the backup and remove the import variable and mount once you have
verified the migrated data.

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