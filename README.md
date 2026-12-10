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

The **Multiplayer** menu offers **Unranked Quick Play**, **Ranked 1v1**, and
**Private Lobbies**. Quick Play fills hidden eight-player Race sessions before
opening another. Players who join a round in progress spectate until the next
round. The card shows how many players are in Quick Play.

The private lobby browser lists player counts and game settings for
password-protected Race and Endurance Co-op rooms. Creating or joining a room
requires its password. Guests and signed-in players can play Quick Play and
join private rooms.

**Ranked 1v1** shows your current Elo and bird rank and matches two signed-in
players for a 1v1 Race. Each
finished round moves both players' Glicko-2 ratings. Ratings climb a ten-bird ladder — Sparrow,
Wren, Finch, Starling, Puffin, Toucan, Macaw, Cockatoo, Peacock, Albatross —
starting everyone at Toucan (1500). New players carry a wide rating
deviation, so early rounds settle your rank quickly; the results screen
shows the round's movement and the Competitive leaderboard ranks the best
ratings. PostgreSQL stores both rating changes and the duel result in one
transaction. Leaving after the countdown awards the opponent a win by
forfeit. Once both runs finish, their scores determine the result.

Competitive is matched, not a single shared lobby: a matchmaking service
queues players and runs as many duels as the queue needs. It pairs the
longest-waiting player with the closest rating available
(within 300 Elo points); after 30 seconds the search
widens to match the nearest opponent regardless of the rating gap,
so nobody waits forever for a perfect match. Both players hear a cue when
paired, subject to their sound effects and mute settings. A departure before
play begins leaves an open seat for a replacement from the queue.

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

- In the Docker tab, add the image or use the Community Applications template
  (`flappy.xml`), map port **8080**, and set `FLAPPY_POSTGRES`.
- See [README-unraid.md](README-unraid.md) for the PostgreSQL 18 connection and
  instructions to import an existing AppData directory at cutover.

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
  with leaderboards, chat, accounts, competitive ratings, and player statistics
  backed by PostgreSQL. Passwords are stored as PBKDF2 hashes. Per-player
  counters appear in `/api/profile` and the player profile views.
  Matt and Greg are admins by default (re-granted on every load); admins get
  the red Admin menu (promote more via `/api/admin/admins`) and red Force
  Start buttons that begin a multiplayer round at any time — an empty lobby
  or before everyone is ready included.
  Render audio assets with `dotnet run -- --render-assets <wwwroot>`.
- `FlappyTest` — test suite, including a live two-client WebSocket lobby test.
  To run the browser's optional live predictor test, set `FLAPPY_TEST_POSTGRES`
  to a connection string for a fresh disposable PostgreSQL database and run
  `node --test FlappyTest/netcode.test.mjs` after a Debug build. Set
  `FLAPPY_TEST_POSTGRES_MIGRATION` to a separate fresh disposable PostgreSQL
  database when running the .NET suite to test all nine legacy imports and concurrent writes.
- `Dockerfile` — multi-stage build; `PORT` env overrides 8080.

See the [database development and operator guide](docs/database.md) for local setup, migrations, and rollback.

The browser pins the build supplied with the page. API clients should read the `build` field from `GET /api/version` and send it in `X-Flappy-Build` on game requests. EventSource and WebSocket clients can use the `build` query parameter instead. A stale or missing build receives HTTP 409 with `X-Flappy-Update: required`, or an update message on a game socket. Reload the client before continuing. Health and readiness probes remain available during version checks.
