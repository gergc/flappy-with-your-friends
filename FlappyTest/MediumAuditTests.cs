using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using FlappyCore;
using FlappyServer;
using FlappyServer.Persistence;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

internal static class MediumAuditTests
{
    internal static async Task Solo(Action<bool, string> check)
    {
        using var stats = new Stats();
        var accounts = new Accounts();
        accounts.ProvisionAdmin("Observer", "observer-fixture-password");
        var solo = new SoloGame(new Leaderboard(), accounts, stats, new GameplaySettings(), "fixture");
        using var player = new MultiplayerTimingTests.TestSocket();
        using var observer = new MultiplayerTimingTests.TestSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var blocked = player.BlockNext("soloResult");
        var play = solo.PlayAsync(player, null, timeout.Token);
        player.Input(new Protocol.SoloJoinMsg { Difficulty = "easy", Build = "fixture" });
        var start = await player.Receive("soloStart", timeout.Token);
        var id = start.GetProperty("roundId").GetInt32();
        player.Input(new Protocol.FlapMsg { RoundId = id, Seq = 1 });
        await player.Receive("soloState", timeout.Token);
        var watch = solo.ObserveAsync(observer, $"solo-{id}", "Observer", timeout.Token);
        observer.Input(new Protocol.JoinMsg { Name = "Observer", Version = Protocol.MultiplayerVersion, Build = "fixture" });
        var first = await observer.ReceiveAny(timeout.Token);
        await blocked.Entered.Task.WaitAsync(timeout.Token);
        blocked.Release.TrySetException(new WebSocketException("Simulated terminal send failure"));
        await observer.Receive("soloResult", timeout.Token);
        await Task.WhenAll(play, watch).WaitAsync(timeout.Token);
        check(first.GetProperty("type").GetString() == "soloStart" && observer.CloseCalls == 1 && !solo.FindGame($"solo-{id}"),
            "solo observers receive start first and terminate once even when the player result send fails");
    }

    internal static async Task Database(string connection, Action<bool, string> check)
    {
        string[] themeOrder = [];
        using (var storage = new GameDatabase(connection))
        {
            using var stats = new Stats(new RelationalStore(storage, "Stats"));
            var accounts = new Accounts(new RelationalStore(storage, "Accounts"));
            var prefs = new Settings(new RelationalStore(storage, "Settings"));
            var chat = new Chat(new RelationalStore(storage, "Chat"));
            var changelog = new Changelog(new RelationalStore(storage, "Changelog"));
            var guests = new GuestPreferences(storage, stats);
            var actor = accounts.ProvisionAdmin("AuditOperator", "temporary-audit-password");
            accounts.Signup("AuditTarget", "temporary-target-password");
            await using var app = Bootstrap.Create(url: "http://127.0.0.1:0", accounts: accounts, chat: chat, stats: stats, settings: prefs);
            guests.Map(app, changelog);
            await app.StartAsync();
            var uri = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
            using var guest = new GameTestClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = uri };
            using var admin = new GameTestClient { BaseAddress = uri };
            admin.DefaultRequestHeaders.Add("Cookie", Accounts.CookieName + "=" + actor.Token);
            using var returning = new GameTestClient { BaseAddress = uri };
            (await returning.PostAsJsonAsync("/api/device", new { })).EnsureSuccessStatusCode();
            storage.Read(db => db.Database.ExecuteSqlRaw("""
                INSERT INTO flappy_guest_devices ("TokenHash","DisplayName","LastActiveUtc")
                SELECT 'device:full-' || i, 'Bird12345', now() - interval '95 days'
                FROM generate_series(1,50000-(SELECT count(*) FROM flappy_guest_devices)) i
                """));
            check((await guest.PostAsJsonAsync("/api/device", new { })).StatusCode == HttpStatusCode.TooManyRequests
                && (await returning.PostAsJsonAsync("/api/device", new { })).IsSuccessStatusCode,
                "at the device cap a new identity is refused and a returning device keeps its settings");
            guests.Prune(DateTime.UtcNow.AddDays(-90));
            // The capacity denial also spent one attempt in this source window.
            for (int i = 0; i < 18; i++)
                (await guest.PostAsJsonAsync("/api/device", new { })).EnsureSuccessStatusCode();
            check((await guest.PostAsJsonAsync("/api/device", new { })).StatusCode == HttpStatusCode.TooManyRequests,
                "new device enrollment is rate limited on a single source");
            const string seed = """
                INSERT INTO flappy_guest_devices ("TokenHash","DisplayName","LastActiveUtc")
                SELECT 'device:expired-' || i, 'Bird12345', now() - interval '95 days' FROM generate_series(1,5000) i;
                INSERT INTO flappy_settings (player,"Music","Sfx","Fps","LiveScores","FlapSounds","Muted","OtherFlapSounds")
                SELECT "TokenHash",50,50,true,true,true,false,true FROM flappy_guest_devices WHERE "TokenHash" LIKE 'device:expired-%';
                """;
            storage.Read(db => db.Database.ExecuteSqlRaw(seed));
            string revisions() => storage.Read(db => db.Database.SqlQueryRaw<string>(
                """SELECT md5(string_agg(xmin::text, ',' ORDER BY player)) AS "Value" FROM flappy_settings WHERE player LIKE 'device:expired-%'""").Single());
            var before = revisions();
            prefs.Set("AuditTarget", new Settings.Profile { Music = 42 });
            check(before == revisions() && prefs.Get("audittarget").Music == 42,
                "saving one account preference with 5,000 guest profiles touches no guest row");
            guests.Prune(DateTime.UtcNow.AddDays(-90));
            check(storage.Read(db => !db.GuestDevices.Any(d => d.TokenHash.StartsWith("device:expired-")) &&
                !db.FlappySettings.Any(d => d.Player.StartsWith("device:expired-"))) && prefs.Get("AuditTarget").Music == 42,
                "expiry removes old guest identities and preferences together and preserves accounts");

            (await admin.PutAsJsonAsync("/api/admin/store/golden-hour", new { expectedPrice = 550, price = 52 })).EnsureSuccessStatusCode();
            var themes = accounts.Catalog.Where(i => i.Slot == "theme").Select(i => i.Id).ToArray();
            themeOrder = themes.Reverse().ToArray();
            var storeEdit = new
            {
                prices = new { winter = new { expectedPrice = 800, price = 40 } },
                orders = new { themes = new { expected = themes, itemIds = themeOrder } }
            };
            storage.Read(db => db.Database.ExecuteSqlRaw("""
                ALTER TABLE flappy_store_order ADD CONSTRAINT fail_store_order CHECK ("Category" <> 'themes') NOT VALID
                """));
            try
            {
                var result = await admin.PatchAsJsonAsync("/api/admin/store", storeEdit);
                check(result.StatusCode == HttpStatusCode.ServiceUnavailable &&
                    accounts.Catalog.Where(i => i.Slot == "theme").Select(i => i.Id).SequenceEqual(themes) &&
                    accounts.Catalog.Single(i => i.Id == "winter").Price == 800,
                    "a failed order write rolls back the combined Store save");
            }
            finally { storage.Read(db => db.Database.ExecuteSqlRaw("ALTER TABLE flappy_store_order DROP CONSTRAINT fail_store_order")); }
            (await admin.PatchAsJsonAsync("/api/admin/store", storeEdit)).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/admin/admins", new { name = "AuditTarget" })).EnsureSuccessStatusCode();
            (await admin.PutAsJsonAsync("/api/admin/users", new { name = "AuditTarget", grantAdmin = false, revokeAdmin = true, accessories = 0 })).EnsureSuccessStatusCode();
            (await admin.PostAsJsonAsync("/api/admin/users/ban", new { name = "AuditTarget", banned = true })).EnsureSuccessStatusCode();
            var msg = chat.Post("AuditOperator", "persistent message")!;
            var version = chat.Version;
            storage.Read(db => db.Database.ExecuteSqlRaw("""
                CREATE FUNCTION fail_chat_delete() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'injected chat failure'; END $$;
                CREATE TRIGGER fail_delete BEFORE DELETE ON flappy_chat FOR EACH ROW EXECUTE FUNCTION fail_chat_delete();
                ALTER TABLE flappy_settings ADD CONSTRAINT fail_music CHECK ("Music" <> 41) NOT VALID;
                """));
            try
            {
                var failure = await admin.PostAsJsonAsync("/api/chat/delete", new { id = msg.Id });
                var setting = await admin.PostAsJsonAsync("/api/settings/me", new { music = 41 });
                check(failure.StatusCode == HttpStatusCode.ServiceUnavailable && chat.Version == version && chat.History().Any(m => m.Id == msg.Id),
                    "failed moderation returns 503 and preserves the visible chat and stream version");
                check(setting.StatusCode == HttpStatusCode.ServiceUnavailable && prefs.Get("AuditOperator").Music != 41,
                    "failed preference write returns 503 and preserves the committed settings");
            }
            finally
            {
                storage.Read(db => db.Database.ExecuteSqlRaw("DROP TRIGGER fail_delete ON flappy_chat; DROP FUNCTION fail_chat_delete(); ALTER TABLE flappy_settings DROP CONSTRAINT fail_music"));
            }
            (await admin.PostAsJsonAsync("/api/chat/delete", new { id = msg.Id })).EnsureSuccessStatusCode();
            await app.StopAsync();
        }
        using var reopened = new GameDatabase(connection);
        var entries = new AdminAudit(reopened).Page(null).Where(e => e.Actor == "AuditOperator").ToArray();
        var catalog = new Accounts(new RelationalStore(reopened, "Accounts")).Catalog;
        check(catalog.Single(i => i.Id == "golden-hour").Price == 52 &&
            entries.Any(e => e.Target == "Golden Hour" && e.Fields == "Price: 550 -> 52 coins" && e.Result == "Succeeded"),
            "PostgreSQL restores the saved Store price and matching admin audit record after restart");
        check(catalog.Where(i => i.Slot == "theme").Select(i => i.Id).SequenceEqual(themeOrder) &&
            catalog.Single(i => i.Id == "winter").Price == 40 &&
            entries.Any(e => e.Action == "PATCH /api/admin/store" && e.Result == "Succeeded" &&
                e.Fields.Contains("Themes order") && e.Fields.Contains("Winter: 800 -> 40 coins")),
            "PostgreSQL restores the saved Store order, price and matching audit record after restart");
        check(entries.Count(e => e.Target == "AuditTarget" && e.Result == "Succeeded") == 3 &&
            entries.Any(e => e.Action.Contains("chat/delete") && e.Result != "Succeeded") &&
            entries.Any(e => e.Fields.Contains("revokeAdmin", StringComparison.OrdinalIgnoreCase)),
            "admin grant, demotion, ban and failed moderation remain attributable after reopening PostgreSQL");
    }
}
