# Flappy With Your Friends

[![build & publish image](https://github.com/matthewaasi/flappy-with-your-friends/workflows/build%20&%20publish%20image/badge.svg)](https://github.com/matthewaasi/flappy-with-your-friends/actions/workflows/docker.yml)

Browser Flappy Bird with single player and multiplayer lobbies. Ready up, fly a synchronized
round on the same course, watch ghosts of the others, spectate the leader
after you crash, and see the round standings. A global chat on the main menu
lets everyone on the server talk (history is stored server-side). Player
accounts (username + password) are optional: sign in to fly under your
account name everywhere, or stay a guest with the remembered cookie name.
The leaderboard shows all-time personal scores, account levels (with lifetime
XP breaking ties), Single Player Easy and Hard scores, Multiplayer Race
scores, and shared Endurance scores by crew. Choose Easy for the regular
speed ramp or Hard to start at the top pipe speed with faster music and
more room before the first pipe. Existing solo scores
appear on Easy. Older personal scores without a recorded mode
remain on All-Time. The side-on 3D course and species-inspired bird models
use the original controls and collision geometry. Admins wear a crown, and
the Goose unlocks at level 55.

In multiplayer, the lobby host chooses **Race** or **Endurance Co-op** before
readying up. Both modes require at least two players, and admins can use
**Force Start** to override the minimum. Endurance gives everyone one bird
and one score. The pilot can select a teammate and pass control
with **P** or the **Pass** button. The course stays at its starting speed,
gap and spacing for the entire run. Each starting crew has a saved best
score on the Endurance leaderboard. Older crew bests appear there once the
same crew finishes another run. Use **Ready** in the
results to ready up for a rematch.

The **Multiplayer** menu has **Unranked Quick Play**, **Competitive**, and the
**Lobby Browser**. Quick Play picks a random public lobby with room, or opens
a new Race lobby. Create a lobby to choose Race or Endurance Co-op, with an
optional password. The browser shows the player count and current game settings
for public and password-protected lobbies. Guests and signed-in players can
join Unranked lobbies. Custom lobbies use the usual Race and Endurance boards.

**Competitive** matches two signed-in players for a 1v1 Race. Each
finished round moves both players' Glicko-2 ratings. Ratings climb a ten-bird ladder — Sparrow,
Wren, Finch, Starling, Puffin, Toucan, Macaw, Cockatoo, Peacock, Albatross —
starting everyone at Toucan (1500). New players carry a wide rating
deviation, so early rounds settle your rank quickly; the results screen
shows the round's movement and the Competitive leaderboard ranks the best
ratings. Ratings persist server-side (`ratings.json`).

Competitive is matched, not a single shared lobby: a matchmaking service
queues players and runs as many duels as the queue needs. It pairs the
longest-waiting player with the closest rating available
(within 150 points, about a rank and a half); after 30 seconds the search
widens to match the nearest opponent regardless of the rating gap,
so nobody waits forever for a perfect match. Lobbies left short-handed by a
departure are topped up from the queue, and emptied lobbies are retired.

One Docker container is the whole game: an ASP.NET Core app serving the web
client (WebGL + WebAudio) and the WebSocket lobby server on a single port.
The soundtrack is procedurally synthesized by the same C# synth the original
desktop builds used, pre-rendered into the image with baked-in seamless loop
points; the difficulty ramp crossfades the music tempo mid-round.

## Run it on unRAID

**Image (pulls the latest build):**

```
ghcr.io/matthewaasi/flappy-with-your-friends:latest
```

- Docker tab → **Add Container** → paste the image reference above into the
  Repository field (or use the template below), map port **8080**.
- Or from a terminal: `docker run -d --name flappy --restart unless-stopped -p 8080:8080 -v /mnt/user/appdata/flappy:/app/data ghcr.io/matthewaasi/flappy-with-your-friends:latest`
  (the volume keeps the leaderboard and chat history across container updates)
- Or with the Community Applications plugin: add this repo as a custom
  template repository and pick *Flappy With Your Friends* (`flappy.xml` at
  the repo root).

Publishing `:latest` happens through the Actions workflow (dispatched on each
release, plus a nightly backstop); version tags publish `:1.0`, `:1.0.0`, etc.
Updating = re-pull and recreate the container.

Publishing it at a domain of your own needs a reverse proxy with
WebSocket upgrade support — ready-made Caddy/nginx configs are in
[README-unraid.md](README-unraid.md).

## Develop

```
.\build.ps1            # render audio assets, build, run tests, build docker image
```

- `FlappyCore` — deterministic game sim, protocol, and the soundtrack synth.
- `FlappyServer` — ASP.NET Core host: static `wwwroot` web client + `/ws` lobby
  + `/api/leaderboard` (set `LEADERBOARD_FILE` or `ENDURANCE_RECORDS_FILE` to relocate the scores)
  + `/api/chat` (set `CHAT_FILE` to relocate the chat history file)
  + `/api/auth/*` accounts (set `ACCOUNTS_FILE` to relocate the accounts
  file; passwords stored as PBKDF2 hashes).
  + `/api/ranks` + `/api/leaderboard?category=competitive` — the rated
  Competitive track's Glicko-2 ratings and bird-rank ladder (set
  `RATINGS_FILE` to relocate the ratings file).
  + `/api/stats` (set `FLAPS_FILE` to relocate the all-time flap counter;
  it persists through restarts and streams live to the main menu). The same
  file also carries the per-player counters behind `/api/profile` — flaps
  flown (multiplayer is server-validated; single-player runs report their own
  count with the score), rounds played, race wins and pipes cleared — shown
  on the profile page that any clickable name opens (leaderboard, chat, lobby
  cards, the account widget).
  Matt and Greg are admins by default (re-granted on every load); admins get
  the red Admin menu (promote more via `/api/admin/admins`) and red Force
  Start buttons that begin a multiplayer round at any time — an empty lobby
  or before everyone is ready included.
  Render audio assets with `dotnet run -- --render-assets <wwwroot>`.
- `FlappyTest` — test suite, including a live two-client WebSocket lobby test.
- `Dockerfile` — multi-stage build; `PORT` env overrides 8080.
