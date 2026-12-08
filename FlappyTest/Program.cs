using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using FlappyCore;
using FlappyServer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name);
    if (!ok) failures++;
}

// Local autopilot: mirrors a web client — runs its own replica of the
// round's sim, flaps to thread the gap ahead, and reports each flap to the
// server exactly like the real client does (type flap + the replica's sim
// frame). Positions are never reported, so whatever scores appear in the
// round result came from the server's own authoritative simulation.
async Task AutoFlyAsync(WsClient cl, long seed, int startYOffset, int flyMs, CancellationToken ct)
{
    var replica = new GameSim(seed);
    replica.StartYOffset = startYOffset;
    replica.BeginMultiplayerRound(seed);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < flyMs
           && replica.State != GameSim.Phase.Dead
           && !ct.IsCancellationRequested)
    {
        await Task.Delay(16);
        long target = (long)(watch.Elapsed.TotalSeconds * GameSim.TickRate);
        while (replica.Frame < target && replica.State != GameSim.Phase.Dead)
        {
            if (replica.State == GameSim.Phase.Playing)
            {
                var pipe = replica.Pipes.FirstOrDefault(p =>
                    p.X + GameSim.PipeWidth > GameSim.BirdX - GameSim.BirdRadius);
                // Aim slightly below gap center: a flap's apex (~73 px up)
                // then stays inside the gap even at the worst timing.
                double goal = pipe is null ? 300 : pipe.GapY + pipe.Gap / 2 + 15;
                if (replica.BirdY > goal && replica.BirdV > -100)
                {
                    replica.Flap();
                    await cl.Send(new Protocol.FlapMsg { F = replica.Frame });
                }
            }
            replica.Step();
        }
    }
}

// Fly two sims with the same flap script; return whether they stayed
// bit-identical (course, score, state) for the whole run. This is exactly
// what MP relies on: the client's local sim — seeded from the seed that
// crossed the wire — must match the server's authoritative sim frame for
// frame, or the client dies on pipes it never saw.
static bool CoursesIdentical(long seedA, long seedB, int ticks)
{
    var a = new GameSim(seedA);
    var b = new GameSim(seedB);
    a.BeginMultiplayerRound(seedA);
    b.BeginMultiplayerRound(seedB);
    for (int i = 0; i < ticks; i++)
    {
        if (i % 8 == 0 && a.State == GameSim.Phase.Playing && a.BirdY > 280)
        {
            a.Flap(); b.Flap();
        }
        a.Step(); b.Step();
        if (a.State == GameSim.Phase.Dead && b.State == GameSim.Phase.Dead) break;
    }
    if (a.Pipes.Count != b.Pipes.Count) return false;
    for (int i = 0; i < a.Pipes.Count; i++)
    {
        var pa = a.Pipes[i]; var pb = b.Pipes[i];
        if (Math.Abs(pa.X - pb.X) > 1e-9 || Math.Abs(pa.GapY - pb.GapY) > 1e-9
            || Math.Abs(pa.Gap - pb.Gap) > 1e-9 || pa.Passed != pb.Passed) return false;
    }
    return a.Score == b.Score && a.Frame == b.Frame
        && (a.State == GameSim.Phase.Dead) == (b.State == GameSim.Phase.Dead);
}

// ============ 1. sim: determinism, ramp, countdown, spectate ============

// Gentle autopilot: flap when sinking below a target height so the bird
// survives a few seconds (may still die on a pipe — identical inputs make
// identical deaths, which the comparisons below account for).
{
    var a = new GameSim(999);
    var b = new GameSim(999);
    for (int i = 0; i < 240 * 5; i++)
    {
        if (i == 0 || (i % 8 == 0 && a.BirdY > 280)) { a.Flap(); b.Flap(); }
        a.Step(); b.Step();
    }
    bool same = a.Pipes.Count >= 1 && a.Pipes.Count == b.Pipes.Count
        && a.Frame == b.Frame && a.Score == b.Score
        && a.Pipes.Zip(b.Pipes).All(p =>
            Math.Abs(p.First.X - p.Second.X) < 1e-9
            && Math.Abs(p.First.GapY - p.Second.GapY) < 1e-9
            && Math.Abs(p.First.Gap - p.Second.Gap) < 1e-9);
    Check(same, "same seed -> identical course");

    var c = new GameSim(1000);
    for (int i = 0; i < 240 * 5; i++)
    {
        if (i == 0 || (i % 8 == 0 && c.BirdY > 280)) c.Flap();
        c.Step();
    }
    bool different = c.Pipes.Count != a.Pipes.Count
        || c.Pipes.Any(p => a.Pipes.Any(q => Math.Abs(q.GapY - p.GapY) > 1e-9))
        || c.Score != a.Score;
    Check(different, "different seed -> different course");
}

{
    var s = new GameSim(1);
    var spawned = typeof(GameSim).GetField("_spawned", BindingFlags.NonPublic | BindingFlags.Instance)!;
    spawned.SetValue(s, 20);
    Check(s.Level == 5 && Math.Abs(s.Speed - 210 * 1.4) < 1e-9 && Math.Abs(s.GapSize - 120) < 1e-9 && Math.Abs(s.Spacing - 370) < 1e-9,
        "difficulty ramp at level 5");
    spawned.SetValue(s, 100);
    Check(s.Level == 25 && Math.Abs(s.Speed - 210 * 1.8) < 1e-9 && Math.Abs(s.GapSize - 110) < 1e-9 && Math.Abs(s.Spacing - 330) < 1e-9,
        "difficulty ramp caps (speed 1.8x, gap 110, spacing 330)");
}

{
    var s = new GameSim(5);
    s.BeginMultiplayerRound(77);
    Check(s.State == GameSim.Phase.Countdown && Math.Abs(s.CountdownRemaining - 3.0) < 0.01,
        "multiplayer round starts with 3s countdown");
    for (int i = 0; i < 240 * 3 + 2; i++) s.Step();
    Check(s.State == GameSim.Phase.Playing, "countdown rolls into playing");
}

{
    var s = new GameSim(9);
    s.Flap();
    for (int i = 0; i < 240 * 3 && s.State != GameSim.Phase.Dead; i++) s.Step();
    Check(s.State == GameSim.Phase.Dead, "bird dies without flapping");
    s.Spectate = true;
    double y0 = s.BirdY, d0 = s.Distance;
    for (int i = 0; i < 240; i++) s.Step();
    Check(s.Distance > d0 && Math.Abs(s.BirdY - y0) < 1e-9, "spectate: world scrolls, dead bird frozen");
}

// ============ 1b. MP seed integrity: the seed crosses the wire as a JSON number ============
// Browsers parse JSON numbers as float64, so any seed above 2^53 loses its
// low bits in JSON.parse. The mulberry32 stream is seeded from the seed's
// low 32 bits, so a corrupted seed makes every client generate a DIFFERENT
// pipe course than the server's authoritative sim — the "I threaded the gap
// perfectly but still died in MP" defect. A 32-bit seed survives the round
// trip exactly and, since the sim only ever consumes 32 bits, loses nothing.
{
    long big = 5_238_914_721_383_456_789;            // what NextInt64 returns ~99.9% of the time
    long viaJson = (long)(double)big;                // what JSON.parse yields in the browser
    Check(viaJson != big, "a 64-bit seed does NOT survive JSON/float64 (the hazard)");
    Check(!CoursesIdentical(big, viaJson, 240 * 5),
        "a corrupted seed flies a different course than the server's");

    long low32 = unchecked((long)(uint)big);         // the low 32 bits — what the server must send
    Check(CoursesIdentical(big, low32, 240 * 5),
        "masking a seed to 32 bits loses nothing — identical course");
}

// ============ 1c. flap alignment: snap on catch-up jumps, EMA on drift ============
// The server maps each client flap (which carries the CLIENT's sim frame) onto
// its authoritative timeline with a tracked offset. The offset is a constant
// (round-start skew + latency) PLUS jumps whenever the client catches its
// world up — a fast-forward or a hidden-tab catch-up burst shifts the client's
// frame numbers mid-round. The old 0.3-gain EMA needed ~10 flaps to re-converge
// after a jump, so flaps landed up to ~1.75 s early in the meantime and the
// server killed birds the players had flown cleanly (the 7-player playtest
// desync). A jump bigger than the snap threshold must re-anchor at once.
{
    long? a = FlapAlignTracker.Step(null, 24);                 // first sample bootstraps
    Check(a == 24, "flap align bootstraps from the first sample");

    a = FlapAlignTracker.Step(a, 30);                          // small drift: gentle EMA
    Check(a == 25, "small drift folds in with a gentle EMA (24 -> 25 on +6)");

    a = FlapAlignTracker.Step(a, 26);                          // noise around the estimate stays put
    Check(Math.Abs(a!.Value - 25) <= 1, "jitter around the estimate does not move it much");

    a = FlapAlignTracker.Step(a, 425);                         // client caught up: frames jumped
    Check(a == 425, "a jump above the snap threshold re-anchors instantly (not over ~10 flaps)");

    a = FlapAlignTracker.Step(a, 27);                          // ...and snaps back when the client re-aligns
    Check(a == 27, "the offset snaps back after the client's catch-up completes");

    Check(FlapAlignTracker.Step(null, 999_999) == FlapAlignTracker.ClampTicks
        && FlapAlignTracker.Step(null, -999_999) == -FlapAlignTracker.ClampTicks,
        "bogus frame numbers clamp to +/-2 s — they can't steer flaps further out");

    // The playtest shape: steady play, a stall that leaves the client behind
    // (implied offset climbs), flaps while lagging, then the catch-up burst
    // lands the client's frames back on the server's timeline — the offset
    // must snap back at once, not glide over ~10 flaps (the glide is what
    // misapplied flaps and killed cleanly-flown birds).
    long? b = FlapAlignTracker.Step(null, 12);
    for (int i = 0; i < 50; i++) b = FlapAlignTracker.Step(b, 12 + (i % 3) - 1);   // steady play
    Check(b == 12, "steady play holds the offset at its healthy value");
    b = FlapAlignTracker.Step(b, 412);                         // client falls 400 ticks behind
    Check(b == 412, "a lag jump above the snap threshold re-anchors instantly");
    for (int i = 0; i < 5; i++) b = FlapAlignTracker.Step(b, 400 + (i % 3) - 1);   // flapping while lagging
    b = FlapAlignTracker.Step(b, 14);                          // catch-up burst: client frames jump back
    Check(b == 14, "the offset snaps back the moment the client's frames catch up");
    b = FlapAlignTracker.Step(b, 16);
    Check(Math.Abs(b!.Value - 14) <= 1, "tracking resumes smoothly after the snap");
}

// ============ 2. soundtrack assets ============

{
    bool WavOk(byte[] wav) => wav.Length > 44 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F'
        && wav[8] == 'W' && wav[9] == 'A' && wav[10] == 'V' && wav[11] == 'E';

    Check(WavOk(Soundtrack.BuildLoopWav()), "menu wav header");
    Check(WavOk(Soundtrack.BuildWaitingWav()), "waiting wav header");
    Check(WavOk(Soundtrack.BuildSadWav()), "sad wav header");
    Check(WavOk(Soundtrack.BuildFlapWav()), "quack wav header");

    var (wav, bars) = Soundtrack.BuildGameplayWav(22050, 140);
    Check(WavOk(wav) && bars.Length == 9 && Math.Abs(bars[8] - 8 * 4 * 60.0 / 140) < 0.01,
        "gameplay wav + 8 bars at 140 bpm");

    var (hot, hotBars) = Soundtrack.BuildGameplayWav(22050, 250);
    Check(WavOk(hot) && hotBars.Length == 9 && hotBars[8] < bars[8], "250 bpm variant is shorter");

    var baked = Soundtrack.BakeSeamlessLoop(wav);
    Check(WavOk(baked) && Soundtrack.ParsePcm(baked).Length == Soundtrack.ParsePcm(wav).Length,
        "seamless-loop bake preserves length");
}

// ============ 2b. music phase manifest (folder scan + BPM ramp) ============

{
    var dir = Path.Combine(Path.GetTempPath(), $"flappy-music-{Guid.NewGuid():N}");
    Directory.CreateDirectory(dir);
    void Fake(string name) => File.WriteAllBytes(Path.Combine(dir, name), new byte[64]);
    Fake("Phase_1_Entry.wav"); Fake("Phase_1_Loop.wav");
    Fake("Phase_2_Entry.wav"); Fake("Phase_2_Loop.wav");
    Fake("Phase_4_Entry.wav");   // no matching loop -> incomplete, must be skipped
    Fake("gameplay_199.wav");    // legacy name -> ignored

    var m = MusicPhases.Build(dir);
    Check(m.Phases.Count == 2
        && m.Phases[0].Number == 1 && m.Phases[0].Entry == "Phase_1_Entry"
        && m.Phases[0].Loop == "Phase_1_Loop"
        && m.Phases[0].StartBpm == 116 && m.Phases[0].ArrivalBpm == 128
        && m.Phases[1].StartBpm == 128 && m.Phases[1].ArrivalBpm == 140,
        "manifest scans folder, pairs entry+loop, chains arrival->start BPM");

    Environment.SetEnvironmentVariable("FWYF_MUSIC_START_BPM", "100");
    Environment.SetEnvironmentVariable("FWYF_MUSIC_BPM_STEP", "10");
    var m2 = MusicPhases.Build(dir);
    Check(m2.Phases[0].StartBpm == 100 && m2.Phases[0].ArrivalBpm == 110,
        "music BPM ramp is configurable via environment");
    Environment.SetEnvironmentVariable("FWYF_MUSIC_START_BPM", null);
    Environment.SetEnvironmentVariable("FWYF_MUSIC_BPM_STEP", null);

    var m3 = MusicPhases.Build(Path.Combine(Path.GetTempPath(), $"flappy-music-missing-{Guid.NewGuid():N}"));
    Check(m3.Phases.Count == 0, "missing audio folder yields an empty phase list");
    Directory.Delete(dir, true);
}

// ============ 3. live WebSocket lobby (two clients) ============

{
    var lbPath = Path.Combine(Path.GetTempPath(), $"flappy-lb-test-{Guid.NewGuid():N}.json");
    var chatPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-test-{Guid.NewGuid():N}.json");
    var accountsPath = Path.Combine(Path.GetTempPath(), $"flappy-acc-test-{Guid.NewGuid():N}.json");
    var app = Bootstrap.Create(url: "http://127.0.0.1:0", leaderboard: new Leaderboard(lbPath), chat: new Chat(chatPath), accounts: new Accounts(accountsPath));
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    var wsUrl = new Uri(url.Replace("http", "ws") + "/ws");

    var a = new WsClient(); var b = new WsClient();
    await a.Connect(wsUrl); await b.Connect(wsUrl);

    await a.Send(new Protocol.JoinMsg { Name = "Ann" });
    await a.RecvType("joined");
    await b.Send(new Protocol.JoinMsg { Name = "Bob" });
    await b.RecvType("joined");
    await a.RecvType("lobby");

    await a.Send(new Protocol.ReadyMsg { Ready = true });
    await b.Send(new Protocol.ReadyMsg { Ready = true });
    var ra = await a.RecvType("roundStart");
    var rb = await b.RecvType("roundStart");
    Check(ra.GetProperty("seed").GetInt64() == rb.GetProperty("seed").GetInt64(), "both clients get the same round seed");
    Check(ra.TryGetProperty("startYOffset", out _) && rb.TryGetProperty("startYOffset", out _),
        "roundStart carries the server-chosen start offset");

    // Regression: "dies in MP despite perfect flying". The wire seed must
    // survive the browser's JSON.parse bit-for-bit — JS numbers are float64,
    // exact only up to 2^53. A corrupted seed makes the client's sim diverge
    // from the server's authoritative sim, so a perfectly flown round ends
    // dead on a pipe the client never saw.
    long wireSeed = ra.GetProperty("seed").GetInt64();
    Check((long)(double)wireSeed == wireSeed,
        "round seed survives the browser's JSON.parse exactly");
    Check(CoursesIdentical(wireSeed, (long)(double)wireSeed, 240 * 8),
        "the client's post-JSON-parse seed flies the identical course");

    // A late joiner mid-round must NOT block the round from ending — this
    // used to hang everyone on the "round over" screen forever.
    var c = new WsClient();
    await c.Connect(wsUrl);
    await c.Send(new Protocol.JoinMsg { Name = "Late" });
    await c.RecvType("joined");

    // Ghosts are now SERVER-computed and pushed at 5 Hz: b receives Ann's
    // position without Ann ever reporting it.
    var g = await b.RecvType("ghost", 15000);
    Check(g.GetProperty("name").GetString() == "Ann", "server broadcasts Ann's position as a ghost");

    // Ghosts go to EVERYONE including the owner: the server's authoritative
    // death has to reach the client whose local sim drifted (dropped flaps,
    // lagging tab), or the player keeps flying a dead round — the "round
    // over … but I kept playing" bug.
    var selfGhost = await a.RecvType("ghost", 15000);
    Check(selfGhost.GetProperty("name").GetString() == "Ann",
        "clients receive their own authoritative ghost (drift/death sync)");

    // Position sync: every snapshot carries the SERVER sim's frame so the
    // client can tell real lag from the constant round-start/latency skew and
    // fast-forward its world onto the server's track. It must be a non-negative
    // whole number that survives the wire as JSON exactly.
    var gf = selfGhost.GetProperty("frame");
    Check(gf.ValueKind == System.Text.Json.JsonValueKind.Number
        && gf.GetInt64() >= 0 && (long)gf.GetDouble() == gf.GetInt64(),
        "ghost snapshots carry the server sim frame for position sync");

    await a.Send(new Protocol.FlapMsg { F = 0 });
    var f = await b.RecvType("flap");
    Check(f.GetProperty("type").GetString() == "flap", "flap relay reaches other players");

    // Positions, deaths and scores are server-authoritative: Bob reports
    // nothing and crashes; Ann's autopilot flies the course and scores. The
    // round ends when both server sims die, ranked by the SERVER's scores.
    using var flyCts = new CancellationTokenSource();
    var flying = AutoFlyAsync(a, ra.GetProperty("seed").GetInt64(),
        ra.GetProperty("startYOffset").GetInt32(), 9000, flyCts.Token);
    var res = await a.RecvType("roundResult", 40000);
    flyCts.Cancel();
    try { await flying; } catch { }
    var standings = res.GetProperty("standings").EnumerateArray().ToList();
    Check(standings.Count == 2
        && standings[0].GetProperty("name").GetString() == "Ann"
        && standings[0].GetProperty("score").GetInt32() > 0
        && standings[1].GetProperty("name").GetString() == "Bob"
        && standings[1].GetProperty("score").GetInt32() == 0,
        "server-authoritative round: Ann's flown score outranks Bob's crash, despite a mid-round joiner");

    // MP scores land on the all-time leaderboard, queryable over HTTP.
    using (var http = new HttpClient { BaseAddress = new Uri(url) })
    {
        var post = await http.PostAsync("/api/score",
            new StringContent("""{"name":"Zed","score":42}""", Encoding.UTF8, "application/json"));
        Check(post.IsSuccessStatusCode, "POST /api/score accepted");

        var lb = await http.GetStringAsync("/api/leaderboard");
        using var lbDoc = JsonDocument.Parse(lb);
        var entries = lbDoc.RootElement.GetProperty("entries").EnumerateArray().ToList();
        Check(entries.Any(e => e.GetProperty("name").GetString() == "Ann" && e.GetProperty("score").GetInt32() >= 1)
            && entries.Any(e => e.GetProperty("name").GetString() == "Zed" && e.GetProperty("score").GetInt32() == 42)
            && entries[0].GetProperty("score").GetInt32() >= entries[^1].GetProperty("score").GetInt32(),
            "leaderboard endpoint returns MP + SP scores, best first");

        var bad = await http.PostAsync("/api/score",
            new StringContent("""{"name":"","score":5}""", Encoding.UTF8, "application/json"));
        Check(!bad.IsSuccessStatusCode, "leaderboard rejects a blank name");

        var man = await http.GetStringAsync("/api/music");
        using var manDoc = JsonDocument.Parse(man);
        Check(manDoc.RootElement.TryGetProperty("phases", out _),
            "GET /api/music serves the gameplay phase manifest");

        // Global chat is signed-in only: a guest's post is rejected outright,
        // and the rejected message never reaches the history endpoint. Reading
        // the transcript stays open to everyone.
        var guestChat = await http.PostAsync("/api/chat",
            new StringContent("""{"name":"Ann","text":"hello world"}""", Encoding.UTF8, "application/json"));
        Check(guestChat.StatusCode == HttpStatusCode.Unauthorized, "guest chat posts are rejected (signed-in only)");

        var chatGet = await http.GetAsync("/api/chat");
        Check(chatGet.IsSuccessStatusCode, "guests can still read the chat transcript");
        using var chatDoc = JsonDocument.Parse(await chatGet.Content.ReadAsStringAsync());
        var msgs = chatDoc.RootElement.GetProperty("messages").EnumerateArray().ToList();
        Check(!msgs.Any(m => m.GetProperty("text").GetString() == "hello world"),
            "a guest's rejected message never lands in the transcript");
    }

    // ---- accounts over HTTP: signup, me, duplicate, wrong password,
    //      name override on chat, logout ----
    using (var auth = new HttpClient { BaseAddress = new Uri(url) })
    {
        var me0 = await auth.GetAsync("/api/auth/me");
        Check(me0.StatusCode == HttpStatusCode.Unauthorized, "guest has no session");

        var up = await auth.PostAsync("/api/auth/signup",
            new StringContent("""{"name":"Flappy","password":"hunter2"}""", Encoding.UTF8, "application/json"));
        Check(up.IsSuccessStatusCode, "signup succeeds");

        var me1 = await auth.GetStringAsync("/api/auth/me");
        using var meDoc = JsonDocument.Parse(me1);
        Check(meDoc.RootElement.GetProperty("name").GetString() == "Flappy", "me returns the account name after signup");

        var dup = await auth.PostAsync("/api/auth/signup",
            new StringContent("""{"name":"flappy","password":"x"}""", Encoding.UTF8, "application/json"));
        Check(!dup.IsSuccessStatusCode, "signup rejects a duplicate username (case-insensitive)");

        var bad = await auth.PostAsync("/api/auth/login",
            new StringContent("""{"name":"Flappy","password":"wrong"}""", Encoding.UTF8, "application/json"));
        Check(bad.StatusCode == HttpStatusCode.Unauthorized, "login rejects a wrong password");

        // Signed-in chat: posts land under the ACCOUNT name (never the posted
        // one) with the server-stamped level; blank messages are still
        // rejected; guest posts (from the block above) never reached history.
        var cp = await auth.PostAsync("/api/chat",
            new StringContent("""{"name":"Impostor","text":"really me"}""", Encoding.UTF8, "application/json"));
        Check(cp.IsSuccessStatusCode, "chat post accepted while signed in");
        var cpBlank = await auth.PostAsync("/api/chat",
            new StringContent("""{"name":"Flappy","text":"   "}""", Encoding.UTF8, "application/json"));
        Check(!cpBlank.IsSuccessStatusCode, "chat rejects a blank message");
        var chatAll = await auth.GetStringAsync("/api/chat");
        using var chatAllDoc = JsonDocument.Parse(chatAll);
        var all = chatAllDoc.RootElement.GetProperty("messages").EnumerateArray().ToList();
        Check(all.Any(m => m.GetProperty("name").GetString() == "Flappy" && m.GetProperty("text").GetString() == "really me")
            && !all.Any(m => m.GetProperty("name").GetString() == "Impostor"),
            "signed-in chat overrides the posted name with the account name");
        Check(all.Any(m => m.GetProperty("name").GetString() == "Flappy"
            && m.TryGetProperty("level", out var lv) && lv.GetInt32() == 0),
            "signed-in chat stamps the account level server-side");
        Check(!all.Any(m => m.GetProperty("name").GetString() == "Ann"),
            "guest chat never reaches the transcript");

        // The live chat stream must push the same camelCase shape as GET
        // /api/chat — a PascalCase frame makes the client read undefined
        // fields and repaint the whole transcript as empty rows. Posting to
        // chat is signed-in only, so the stream test posts through this
        // client's session.
        var ssePost = await auth.PostAsync("/api/chat",
            new StringContent("""{"name":"whoever","text":"stream me"}""", Encoding.UTF8, "application/json"));
        Check(ssePost.IsSuccessStatusCode, "SSE test: post accepted");
        using var sse = await auth.GetAsync("/api/chat/stream", HttpCompletionOption.ResponseHeadersRead);
        Check(sse.StatusCode == HttpStatusCode.OK, "GET /api/chat/stream opens");
        await using var sseStream = await sse.Content.ReadAsStreamAsync();
        using var sseReader = new StreamReader(sseStream);
        using var sseCts = new CancellationTokenSource(8000);
        string? frame = null;
        while (frame is null)
        {
            var line = await sseReader.ReadLineAsync(sseCts.Token);
            if (line is null) break;
            if (line.StartsWith("data: ")) frame = line["data: ".Length..];
        }
        Check(frame is not null, "chat stream pushes a data frame");
        using var sseDoc = JsonDocument.Parse(frame ?? "{}");
        var sseMsgs = sseDoc.RootElement.GetProperty("messages").EnumerateArray().ToList();
        Check(sseMsgs.Any(m => m.TryGetProperty("name", out _)
                && m.GetProperty("name").GetString() == "Flappy"
                && m.GetProperty("text").GetString() == "stream me"
                && m.TryGetProperty("whenUtc", out _)),
            "SSE push carries messages with camelCase name/whenUtc fields");
        Check(!sseMsgs.Any(m => m.TryGetProperty("Name", out _)),
            "SSE push does not emit PascalCase fields");

        var outp = await auth.PostAsync("/api/auth/logout",
            new StringContent("", Encoding.UTF8, "application/json"));
        Check(outp.IsSuccessStatusCode, "logout succeeds");
        var me2 = await auth.GetAsync("/api/auth/me");
        Check(me2.StatusCode == HttpStatusCode.Unauthorized, "me is guest again after logout");
    }

    // ---- round teardown edge: every in-round player leaves and only a
    //      mid-round joiner remains. The round must still close — a stuck
    //      _roundActive would block every future round forever.
    a.Dispose(); b.Dispose(); c.Dispose();
    var d = new WsClient(); var e = new WsClient();
    await d.Connect(wsUrl); await e.Connect(wsUrl);
    await d.Send(new Protocol.JoinMsg { Name = "Dana" });
    await d.RecvType("joined");
    await d.Send(new Protocol.ReadyMsg { Ready = true });
    await d.RecvType("roundStart");
    await e.Send(new Protocol.JoinMsg { Name = "Eli" });
    await e.RecvType("joined");
    d.Dispose();                                   // last in-round player leaves
    await e.Send(new Protocol.ReadyMsg { Ready = true });
    var rd2 = await e.RecvType("roundStart", 15000);
    Check(rd2.TryGetProperty("seed", out _),
        "a new round starts after every in-round player left a late joiner behind");
    e.Dispose();

    await app.StopAsync();
    File.Delete(lbPath);
    File.Delete(chatPath);
    File.Delete(accountsPath);
}

// ============ 3b. MP rounds credit XP to signed-in accounts ============
// The session cookie rides the WebSocket handshake (Bootstrap /ws), so a
// signed-in browser earns XP/levels for multiplayer runs just like SP runs.

{
    var lbPath = Path.Combine(Path.GetTempPath(), $"flappy-lb-mpxp-{Guid.NewGuid():N}.json");
    var chatPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-mpxp-{Guid.NewGuid():N}.json");
    var accountsPath = Path.Combine(Path.GetTempPath(), $"flappy-acc-mpxp-{Guid.NewGuid():N}.json");
    var app = Bootstrap.Create(url: "http://127.0.0.1:0", leaderboard: new Leaderboard(lbPath), chat: new Chat(chatPath), accounts: new Accounts(accountsPath));
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    var wsUrl = new Uri(url.Replace("http", "ws") + "/ws");

    var cookies = new CookieContainer();
    using var http = new HttpClient(new HttpClientHandler { CookieContainer = cookies }) { BaseAddress = new Uri(url) };
    var up = await http.PostAsync("/api/auth/signup",
        new StringContent("""{"name":"MpAce","password":"hunter2"}""", Encoding.UTF8, "application/json"));
    Check(up.IsSuccessStatusCode, "MP XP test: signup succeeds");
    var cookie = cookies.GetCookies(new Uri(url)).Single(c => c.Name == Accounts.CookieName).ToString();

    var a = new WsClient();
    await a.Connect(wsUrl, cookie);
    // The join message claims a guest name; the handshake cookie must win.
    await a.Send(new Protocol.JoinMsg { Name = "Impostor" });
    await a.RecvType("joined");
    await a.Send(new Protocol.ReadyMsg { Ready = true });
    var ra = await a.RecvType("roundStart");
    // The client never reports a score — its autopilot only sends flaps, and
    // the server's own sim decides how far MpAce gets.
    using var flyCts = new CancellationTokenSource();
    var flying = AutoFlyAsync(a, ra.GetProperty("seed").GetInt64(),
        ra.GetProperty("startYOffset").GetInt32(), 6000, flyCts.Token);
    var res = await a.RecvType("roundResult", 30000);
    flyCts.Cancel();
    try { await flying; } catch { }
    var standings = res.GetProperty("standings").EnumerateArray().ToList();
    Check(standings.Count == 1 && standings[0].GetProperty("name").GetString() == "MpAce"
        && standings[0].GetProperty("score").GetInt32() > 0,
        "signed-in WS client joins under the account name, not the claimed one");

    var me = JsonDocument.Parse(await http.GetStringAsync("/api/auth/me")).RootElement;
    Check(me.GetProperty("xp").GetInt32() > 0, "MP round credits XP to the signed-in account");
    Check(standings[0].TryGetProperty("level", out _), "MP standings carry account levels");

    a.Dispose();
    await app.StopAsync();
    File.Delete(lbPath);
    File.Delete(chatPath);
    File.Delete(accountsPath);
}

// ============ 3c. spectator slot: watch without playing, join next game ============
// Spectators never ready up and never block a round from starting; mid-round
// joiners land in the spectator slot with a catch-up frame; "join next game"
// (ready with spectate:false) puts them in the following round's standings.

{
    var lbPath = Path.Combine(Path.GetTempPath(), $"flappy-lb-spec-{Guid.NewGuid():N}.json");
    var chatPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-spec-{Guid.NewGuid():N}.json");
    var accountsPath = Path.Combine(Path.GetTempPath(), $"flappy-acc-spec-{Guid.NewGuid():N}.json");
    var app = Bootstrap.Create(url: "http://127.0.0.1:0", leaderboard: new Leaderboard(lbPath), chat: new Chat(chatPath), accounts: new Accounts(accountsPath));
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    var wsUrl = new Uri(url.Replace("http", "ws") + "/ws");

    var spec = new WsClient();
    await spec.Connect(wsUrl);
    await spec.Send(new Protocol.JoinMsg { Name = "Spec" });
    await spec.RecvType("joined");

    var pilot = new WsClient();
    await pilot.Connect(wsUrl);
    await pilot.Send(new Protocol.JoinMsg { Name = "Pilot" });
    await pilot.RecvType("joined");

    // Spec opts into the spectator slot (the waiting room's "Spectate"
    // button: ready:false + spectate:true). Pilot then readies — the round
    // must start even though Spec never readies up, and Spec must receive
    // the round's seed (frame 0) so their replica course scrolls in sync.
    await spec.Send(new Protocol.ReadyMsg { Ready = false, Spectate = true });
    await pilot.Send(new Protocol.ReadyMsg { Ready = true });
    var rs1 = await pilot.RecvType("roundStart", 15000);
    Check(rs1.TryGetProperty("seed", out _), "round starts while a spectator never readies up");
    var rs1s = await spec.RecvType("roundStart", 15000);
    Check(rs1s.GetProperty("seed").GetInt64() == rs1.GetProperty("seed").GetInt64()
        && rs1s.GetProperty("frame").GetInt64() == 0,
        "spectator receives the round seed at frame 0");

    // Mid-round joiner: spectator slot + a catch-up frame into the live course.
    await Task.Delay(600);
    var joiner = new WsClient();
    await joiner.Connect(wsUrl);
    await joiner.Send(new Protocol.JoinMsg { Name = "Late2" });
    await joiner.RecvType("joined");
    var lobbyJ = await joiner.RecvType("lobby", 5000);
    var lateMe = lobbyJ.GetProperty("players").EnumerateArray()
        .Single(p => p.GetProperty("name").GetString() == "Late2");
    Check(lateMe.GetProperty("spectator").GetBoolean(), "mid-round joiner lands in the spectator slot");
    var rsJ = await joiner.RecvType("roundStart", 15000);
    Check(rsJ.GetProperty("frame").GetInt64() > 0, "mid-round joiner gets a catch-up frame > 0");

    // Round 1 ends (nobody flies: the birds drop). Spec gets the results but
    // is NOT in the standings — they never took part.
    await pilot.RecvType("roundResult", 30000);
    var res1s = await spec.RecvType("roundResult", 30000);
    var names1 = res1s.GetProperty("standings").EnumerateArray()
        .Select(m => m.GetProperty("name").GetString()).ToList();
    Check(names1.SequenceEqual(new[] { "Pilot" }), "spectator is absent from the round they only watched");

    // "Join next game": Spec readies out of the spectator slot; the next
    // round includes them in its standings.
    await spec.Send(new Protocol.ReadyMsg { Ready = true, Spectate = false });
    await pilot.Send(new Protocol.ReadyMsg { Ready = true });
    var rs2 = await spec.RecvType("roundStart", 20000);
    Check(rs2.TryGetProperty("seed", out _), "join-next puts the spectator in the next round");
    var res2 = await spec.RecvType("roundResult", 30000);
    var names2 = res2.GetProperty("standings").EnumerateArray()
        .Select(m => m.GetProperty("name").GetString()).ToList();
    Check(names2.Contains("Spec") && names2.Contains("Pilot"),
        "join-next player counts in the following round's standings");

    spec.Dispose(); pilot.Dispose(); joiner.Dispose();
    await app.StopAsync();
    File.Delete(lbPath);
    File.Delete(chatPath);
    File.Delete(accountsPath);
}

// ============ 3d. latency probe + bogus flap frames can't wedge a round ============
{
    var lbPath = Path.Combine(Path.GetTempPath(), $"flappy-lb-test-{Guid.NewGuid():N}.json");
    var chatPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-test-{Guid.NewGuid():N}.json");
    var accountsPath = Path.Combine(Path.GetTempPath(), $"flappy-acc-test-{Guid.NewGuid():N}.json");
    var app = Bootstrap.Create(url: "http://127.0.0.1:0", leaderboard: new Leaderboard(lbPath), chat: new Chat(chatPath), accounts: new Accounts(accountsPath));
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    var wsUrl = new Uri(url.Replace("http", "ws") + "/ws");

    // Ping/pong: the client measures the one-way delay (ghost staleness) with
    // it. The server must echo the id verbatim and keep the round flow intact.
    var a = new WsClient();
    await a.Connect(wsUrl);
    await a.Send(new Protocol.JoinMsg { Name = "Pinger" });
    await a.RecvType("joined");
    await a.Send(new Protocol.PingMsg { T = 42 });
    var pong = await a.RecvType("pong");
    Check(pong.GetProperty("t").GetInt64() == 42, "ping is echoed back verbatim as pong");

    // Bogus flap frames (a stalled/glitchy client): the align tracker clamps
    // them, the authoritative sim keeps running, and the round still settles.
    await a.Send(new Protocol.ReadyMsg { Ready = true });
    var rs = await a.RecvType("roundStart");
    Check(rs.TryGetProperty("seed", out _), "round starts for the glitchy client");
    await a.Send(new Protocol.FlapMsg { F = 999_999_999_999 });
    await a.Send(new Protocol.FlapMsg { F = -999_999_999_999 });
    await a.Send(new Protocol.FlapMsg { F = long.MinValue });
    // ...and the bird still flies its honest course: no valid flaps, it drops.
    var res = await a.RecvType("roundResult", 30000);
    var standings = res.GetProperty("standings").EnumerateArray().ToList();
    Check(standings.Count == 1 && standings[0].GetProperty("name").GetString() == "Pinger"
        && standings[0].GetProperty("score").GetInt32() == 0,
        "bogus flap frames clamp instead of wedging the round");

    a.Dispose();
    await app.StopAsync();
    File.Delete(lbPath);
    File.Delete(chatPath);
    File.Delete(accountsPath);
}

// ============ 4. leaderboard: best-per-player + persistence ============

{
    var path = Path.Combine(Path.GetTempPath(), $"flappy-lb-unit-{Guid.NewGuid():N}.json");
    var lb = new Leaderboard(path);
    lb.Submit("Ann", 3);
    lb.Submit("ann", 7);          // case-insensitive: same player, better score wins
    lb.Submit("Bob", 10);
    lb.Submit("Bob", 4);
    var top = lb.Top(10);
    Check(top.Count == 2 && top[0].Name == "Bob" && top[0].Score == 10
        && top[1].Name == "ann" && top[1].Score == 7,
        "leaderboard keeps the best score per player");

    var reloaded = new Leaderboard(path);
    Check(reloaded.Top(10).Count == 2, "leaderboard persists across restarts");
    File.Delete(path);
}

// ============ 5. global chat: validation, cap, persistence ============

{
    var path = Path.Combine(Path.GetTempPath(), $"flappy-chat-unit-{Guid.NewGuid():N}.json");
    var chat = new Chat(path);

    Check(chat.Post("Ann", "hi") is { Text: "hi" }, "chat accepts a normal message");
    Check(chat.Post("  ", "hi") is null && chat.Post("Ann", "   ") is null,
        "chat rejects blank name or text");
    Check(chat.Post("Ann", new string('x', 500))!.Text.Length == Chat.MaxTextLength,
        "chat caps message length");
    Check(chat.Post("AVeryLongPlayerNameIndeed", "hi")!.Name.Length == Chat.MaxNameLength,
        "chat caps name length");

    // Strip control characters so a message can't smuggle newlines or escapes.
    Check(chat.Post("Ann", "ab\u0000cd\u001b")!.Text == "abcd", "chat strips control characters");

    // History is capped at the most recent MaxHistory messages, oldest first.
    // (4 valid warm-up messages above + MaxHistory+25 = MaxHistory+29 stored;
    // the oldest 29 fall off, so the window starts at "m25".)
    for (int i = 0; i < Chat.MaxHistory + 25; i++) chat.Post("Bob", "m" + i);
    var hist = chat.History();
    Check(hist.Count == Chat.MaxHistory
        && hist[0].Text == "m25" && hist[^1].Text == "m" + (Chat.MaxHistory + 24),
        "chat keeps only the newest MaxHistory messages, oldest first");

    var reloaded = new Chat(path);
    Check(reloaded.History().Count == Chat.MaxHistory, "chat persists across restarts");
    File.Delete(path);

    // The level is part of the stored log: a "restarted" server (fresh Chat
    // over the same file) must serve it back. Load() used to drop it, so the
    // client showed levels only on messages posted during the current uptime
    // — the "user levels aren't loading until I type" bug.
    var lvlPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-lvl-{Guid.NewGuid():N}.json");
    var chatL = new Chat(lvlPath);
    chatL.Post("Zed", "leveled", 7);
    var reloadedL = new Chat(lvlPath);
    Check(reloadedL.History().Single() is { Name: "Zed", Level: 7 },
        "chat levels survive a server restart (stored with the log)");
    File.Delete(lvlPath);
}

// ============ 6. accounts: hashing, persistence, sessions ============

{
    var path = Path.Combine(Path.GetTempPath(), $"flappy-acc-unit-{Guid.NewGuid():N}.json");
    var acc = new Accounts(path);

    var up = acc.Signup("Zed", "s3cr3t-pw");
    Check(up.Error is null && up.Name == "Zed" && up.Token.Length > 0, "signup returns a session token");
    Check(acc.Login("zed", "s3cr3t-pw").Error is null, "login is case-insensitive on the username");
    Check(acc.Login("Zed", "wrong").Error is not null, "login rejects a wrong password");
    Check(acc.Signup("zed", "other").Error is not null, "signup rejects a duplicate username");
    Check(acc.Signup("", "pw").Error is not null && acc.Signup("Zed2", "").Error is not null,
        "signup rejects blank username or password");

    // The file must hold hashes, never the plain-text password.
    Check(!File.ReadAllText(path).Contains("s3cr3t-pw"), "password is stored hashed, not in plain text");

    // "Server restart": a fresh store over the same file keeps everything.
    var reloaded = new Accounts(path);
    Check(reloaded.ResolveSession(up.Token) == "Zed", "session tokens survive a restart");
    Check(reloaded.Login("Zed", "s3cr3t-pw").Error is null, "password hashes survive a restart");
    reloaded.Logout(up.Token);
    Check(reloaded.ResolveSession(up.Token) is null, "logout invalidates the token");
    File.Delete(path);
}

// ============ 7. XP / levels / bird skins ============

{
    // Level curve: level N starts at 100*N + 25*N*(N-1) total XP.
    Check(Accounts.XpForRun(0) == 0 && Accounts.XpForRun(10) == 10 + 5 && Accounts.XpForRun(50) == 50 + 125,
        "XP per run = score + quadratic bonus (longer runs earn more)");
    Check(Accounts.XpForRun(10) > Accounts.XpForRun(5) * 2 - 100 && Accounts.XpForRun(50) > Accounts.XpForRun(10) * 4,
        "XP grows superlinearly with score");
    Check(Accounts.LevelForXp(0) == 0 && Accounts.LevelForXp(99) == 0 && Accounts.LevelForXp(100) == 1
        && Accounts.LevelForXp(Accounts.XpForLevel(10)) == 10 && Accounts.LevelForXp(Accounts.XpForLevel(10) - 1) == 9,
        "level thresholds match the curve");
    Check(Accounts.LevelForXp(long.MaxValue / 4) == Accounts.MaxLevel && Accounts.MaxLevel == 999,
        "level caps at 999");

    var path = Path.Combine(Path.GetTempPath(), $"flappy-xp-unit-{Guid.NewGuid():N}.json");
    var acc = new Accounts(path);
    acc.Signup("Zed", "s3cr3t-pw");

    Check(acc.AwardXp("Zed", 10) is { XpGained: 15, LevelBefore: 0, LevelAfter: 0 }, "running credits XP to the account");
    Check(acc.AwardXp("zed", 10) is { Xp: 30 }, "XP award is case-insensitive on the name and accumulates");
    Check(acc.AwardXp("Ghost", 10) is null, "guests (no account) earn no XP");

    // Level-up: 100 XP is needed for level 1, and this run pushes well past it.
    long expectedTotal = 30 + Accounts.XpForRun(90);
    Check(acc.AwardXp("Zed", 90) is { LevelBefore: 0, LevelUp: true, Xp: var t } && t == expectedTotal
        && Accounts.LevelForXp(t) > 0,
        "crossing a threshold reports a level-up");

    // Skins: default always equips; the level-10 skin is locked until level 10.
    Check(acc.SetSkin("Zed", "default"), "equipping the default skin works at level 0+");
    Check(!acc.SetSkin("Zed", "pigeon"), "a locked skin cannot be equipped below its unlock level");
    Check(!acc.SetSkin("Zed", "rocket"), "an unknown skin id is rejected");

    // Push past level 10 (cumXp(10) = 3250) with one big run.
    var award = acc.AwardXp("Zed", 250);
    Check(award is { LevelAfter: >= 10 }, "a long run can cross multiple levels");
    Check(acc.SetSkin("Zed", "pigeon"), "the level-10 skin equips once unlocked");

    // "Server restart": XP, level and equipped skin all survive.
    var reloaded = new Accounts(path);
    var p = reloaded.GetProfile("Zed");
    Check(p is { Level: >= 10, Skin: "pigeon" } && p.Xp == reloaded.GetProfile("zed")!.Xp,
        "XP and equipped skin persist across restarts");
    Check(reloaded.GetProfile("Nobody") is null, "unknown accounts have no profile");
    File.Delete(path);
}

{
    // HTTP surface: catalog, me-with-level, score awards XP, skin equip is
    // validated server-side against the session's account.
    var accountsPath = Path.Combine(Path.GetTempPath(), $"flappy-xp-http-{Guid.NewGuid():N}.json");
    var lbPath = Path.Combine(Path.GetTempPath(), $"flappy-lb-xp-{Guid.NewGuid():N}.json");
    var chatPath = Path.Combine(Path.GetTempPath(), $"flappy-chat-xp-{Guid.NewGuid():N}.json");
    var app = Bootstrap.Create(url: "http://127.0.0.1:0",
        leaderboard: new Leaderboard(lbPath),
        chat: new Chat(chatPath),
        accounts: new Accounts(accountsPath));
    await app.StartAsync();
    var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    using var http = new HttpClient { BaseAddress = new Uri(url) };

    var skins = await http.GetStringAsync("/api/skins");
    using var skinsDoc = JsonDocument.Parse(skins);
    var catalog = skinsDoc.RootElement.GetProperty("skins").EnumerateArray().ToList();
    Check(catalog.Any(s => s.GetProperty("id").GetString() == "default" && s.GetProperty("unlockLevel").GetInt32() == 0)
        && catalog.Any(s => s.GetProperty("id").GetString() == "pigeon" && s.GetProperty("unlockLevel").GetInt32() == 10),
        "GET /api/skins serves the catalog with unlock levels");

    await http.PostAsync("/api/auth/signup",
        new StringContent("""{"name":"Flyer","password":"pw12345"}""", Encoding.UTF8, "application/json"));

    var me = JsonDocument.Parse(await http.GetStringAsync("/api/auth/me")).RootElement;
    Check(me.GetProperty("name").GetString() == "Flyer" && me.GetProperty("level").GetInt32() == 0
        && me.GetProperty("skin").GetString() == "default",
        "me reports level and skin for a signed-in account");

    var scoreRes = await http.PostAsync("/api/score",
        new StringContent("""{"score":10}""", Encoding.UTF8, "application/json"));
    var scoreDoc = JsonDocument.Parse(await scoreRes.Content.ReadAsStringAsync()).RootElement;
    Check(scoreDoc.GetProperty("xpGained").GetInt64() == 15 && scoreDoc.GetProperty("level").GetInt32() == 0,
        "POST /api/score credits XP and reports progress");

    var locked = await http.PostAsync("/api/auth/skin",
        new StringContent("""{"skin":"pigeon"}""", Encoding.UTF8, "application/json"));
    Check(!locked.IsSuccessStatusCode, "equipping a locked skin is rejected over HTTP");

    await http.PostAsync("/api/score",
        new StringContent("""{"score":250}""", Encoding.UTF8, "application/json"));   // -> level 10+
    var unlocked = await http.PostAsync("/api/auth/skin",
        new StringContent("""{"skin":"pigeon"}""", Encoding.UTF8, "application/json"));
    Check(unlocked.IsSuccessStatusCode, "equipping the level-10 skin succeeds once unlocked");

    var me2 = JsonDocument.Parse(await http.GetStringAsync("/api/auth/me")).RootElement;
    Check(me2.GetProperty("level").GetInt32() >= 10 && me2.GetProperty("skin").GetString() == "pigeon",
        "me reflects the new level and equipped skin");

    await app.StopAsync();
    File.Delete(accountsPath);
    File.Delete(lbPath);
    File.Delete(chatPath);
}

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TEST(S) FAILED");
return failures == 0 ? 0 : 1;

// ---- tiny WebSocket test client ----
file sealed class WsClient : IDisposable
{
    private readonly ClientWebSocket _ws = new();

    public Task Connect(Uri uri) => _ws.ConnectAsync(uri, CancellationToken.None);

    /// <summary>Connect with a raw Cookie header (mirrors a signed-in browser's WS handshake).</summary>
    public Task Connect(Uri uri, string cookie)
    {
        _ws.Options.SetRequestHeader("Cookie", cookie);
        return _ws.ConnectAsync(uri, CancellationToken.None);
    }

    public async Task Send(object msg)
    {
        var bytes = Encoding.UTF8.GetBytes(Protocol.Serialize((Protocol.Message)msg));
        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    public async Task<JsonElement> RecvType(string type, int timeoutMs = 8000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        while (true)
        {
            var sb = new StringBuilder();
            while (true)
            {
                var buf = new byte[16 * 1024];
                WebSocketReceiveResult r;
                try { r = await _ws.ReceiveAsync(buf, cts.Token); }
                catch (OperationCanceledException) { throw new TimeoutException($"timed out waiting for '{type}'"); }
                if (r.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("server closed");
                sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                if (r.EndOfMessage) break;
            }
            using var doc = JsonDocument.Parse(sb.ToString());
            if (doc.RootElement.GetProperty("type").GetString() == type)
                return doc.RootElement.Clone();
        }
    }

    public void Dispose() { _ws.Dispose(); }
}