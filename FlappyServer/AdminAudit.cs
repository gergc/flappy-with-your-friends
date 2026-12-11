using System.Text.Json;
using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer;

internal sealed class AdminAudit(GameDatabase? database)
{
    private readonly List<AdminAuditEntry> memory = [];
    internal AdminAuditEntry Begin(string actor, string action, string target, string fields)
    {
        var entry = new AdminAuditEntry { Actor = actor, WhenUtc = DateTime.UtcNow, Action = action, Target = target, Fields = fields };
        if (database != null) database.Read(db => { db.Add(entry); return db.SaveChanges(); });
        else lock (memory) { entry.Id = memory.Count + 1; memory.Add(entry); }
        return entry;
    }

    internal void Finish(AdminAuditEntry entry, string result, string? target = null)
    {
        if (database != null) database.Read(db => db.Set<AdminAuditEntry>().Where(e => e.Id == entry.Id)
            .ExecuteUpdate(s => s.SetProperty(e => e.Result, result).SetProperty(e => e.Target, target ?? entry.Target)));
        else lock (memory) { entry.Result = result; entry.Target = target ?? entry.Target; }
    }

    internal List<AdminAuditEntry> Page(long? before)
    {
        var cursor = before ?? long.MaxValue;
        if (database != null) return database.Read(db => db.Set<AdminAuditEntry>().AsNoTracking()
            .Where(e => e.Id < cursor).OrderByDescending(e => e.Id).Take(51).ToList());
        lock (memory) return memory.Where(e => e.Id < cursor).Reverse().Take(51).ToList();
    }

    // Capture only known field names. Passwords, cookies, tokens, free-text
    // notes and arbitrary request properties never enter the audit table.
    internal static async Task<(string Target, string Fields)> Describe(HttpContext ctx)
    {
        string target = ctx.Request.RouteValues.GetValueOrDefault("id")?.ToString()
            ?? ctx.Request.RouteValues.GetValueOrDefault("mode")?.ToString() ?? "";
        if (!ctx.Request.HasJsonContentType()) return (target, "");
        ctx.Request.EnableBuffering(32 * 1024, 128 * 1024);
        try
        {
            using var json = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return (target, "");
            if ((ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText == "/api/admin/store/{id}")
            {
                var item = Customization.Find(target);
                var data = json.RootElement;
                static int? Amount(JsonElement obj, string key) =>
                    obj.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var amount) ? amount : null;
                return (item?.Name ?? "Unknown item", $"Price: {Amount(data, "expectedPrice")} -> {Amount(data, "price")} coins");
            }
            if ((ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText == "/api/admin/store")
            {
                if (HttpMethods.IsPatch(ctx.Request.Method)) return ("Store", "");
                return ("Store", string.Join(", ", Customization.Items.Where(i => i.IsStoreItem && json.RootElement.TryGetProperty(i.Id, out _)).Select(i => i.Name)));
            }
            var fields = new List<string>();
            if (json.RootElement.TryGetProperty("npcs", out var npcs)) AddFields(fields, "npcs", npcs, 0);
            foreach (var pair in json.RootElement.EnumerateObject())
            {
                var key = pair.Name.ToLowerInvariant();
                if (key == "name" && pair.Value.ValueKind == JsonValueKind.String)
                    target = string.Concat((pair.Value.GetString() ?? "").Where(c => !char.IsControl(c)).Take(Accounts.MaxNameLength));
                else if (key == "id" && pair.Value.ValueKind == JsonValueKind.Number && pair.Value.TryGetInt64(out var id)) target = id.ToString();
                else if (key is "grantadmin" or "revokeadmin" or "banned" or "xp" or "coins" or "expectedcoins" or "rating" or "easy" or "hard" or "race" or "accessories")
                    fields.Add(pair.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False
                        ? pair.Name + "=" + pair.Value.ToString()[..Math.Min(pair.Value.ToString().Length, 24)] : pair.Name);
                else if (key == "newname" && pair.Value.ValueKind == JsonValueKind.String)
                    fields.Add("newName=" + string.Concat((pair.Value.GetString() ?? "").Where(c => !char.IsControl(c)).Take(Accounts.MaxNameLength)));
                else if (key is "appearance" or "scores" or "modes")
                    AddFields(fields, key, pair.Value, 0);
                else if (key is "title" or "body" || GameplaySettings.Fields.Concat(GameplaySettings.NpcFields).Any(f => f.Key.Equals(pair.Name, StringComparison.OrdinalIgnoreCase)))
                    fields.Add(pair.Name);
            }
            return (target, string.Join(", ", fields.Distinct().Take(80)));
        }
        catch (JsonException) { return (target, "Invalid JSON"); }
        finally { ctx.Request.Body.Position = 0; }
    }

    private static void AddFields(List<string> fields, string prefix, JsonElement value, int depth)
    {
        if (depth >= 3 || value.ValueKind != JsonValueKind.Object)
        {
            fields.Add(prefix);
            return;
        }
        foreach (var pair in value.EnumerateObject())
        {
            if (fields.Count >= 80) break;
            var key = pair.Name;
            if (key is "easy" or "hard" or "race" or "endurance" or "skin" or "slots" or "ownership" ||
                Customization.Items.Any(i => i.Slot == key || i.Id == key) || GameplaySettings.DefaultProfiles.ContainsKey(key) ||
                GameplaySettings.Fields.Concat(GameplaySettings.NpcFields).Any(f => f.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                AddFields(fields, prefix + "." + key, pair.Value, depth + 1);
        }
    }
}
