using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

public sealed class GameplaySettings
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Dictionary<string, GameplayTuning> Defaults = new()
    {
        ["easy"] = GameplayTuning.Easy, ["hard"] = GameplayTuning.Hard,
        [Protocol.Race] = GameplayTuning.Race, [Protocol.Endurance] = GameplayTuning.Endurance,
        // Competitive starts on the Race tuning; admins can diverge it.
        [Protocol.Competitive] = GameplayTuning.Race,
    };

    public sealed record Field(string Key, string Label, string Group, double Min, double Max, bool Integer, bool Ramp, bool Toggle);
    public sealed record Configuration(Dictionary<string, GameplayTuning> Modes, NpcTuning Npcs);

    public static IReadOnlyList<Field> Fields { get; } = Describe(typeof(GameplayTuning));
    public static IReadOnlyList<Field> NpcFields { get; } = Describe(typeof(NpcTuning));
    private static Field[] Describe(Type type) => type.GetProperties()
        .Where(p => p.IsDefined(typeof(DisplayAttribute)))
        .Select(p =>
        {
            var range = p.GetCustomAttribute<RangeAttribute>();
            var display = p.GetCustomAttribute<DisplayAttribute>()!;
            bool ramp = p.Name is nameof(GameplayTuning.PipesPerLevel) or nameof(GameplayTuning.MaxSpeed)
                or nameof(GameplayTuning.SpeedGain) or nameof(GameplayTuning.MinGap) or nameof(GameplayTuning.GapReduction)
                or nameof(GameplayTuning.MinSpacing) or nameof(GameplayTuning.SpacingReduction);
            return new Field(JsonNamingPolicy.CamelCase.ConvertName(p.Name), display.Name!, display.GroupName!,
                Convert.ToDouble(range?.Minimum ?? 0), Convert.ToDouble(range?.Maximum ?? 1),
                p.PropertyType == typeof(int), ramp, p.PropertyType == typeof(bool));
        }).ToArray();

    private readonly object _gate = new();
    private readonly SnapshotStore _store;
    private Dictionary<string, GameplayTuning> _profiles = new(Defaults);
    private NpcTuning _npcs = NpcTuning.Default;
    public NpcTuning Npcs { get { lock (_gate) return _npcs; } }
    public Configuration Export() { lock (_gate) return new(new(_profiles), _npcs); }

    public GameplaySettings() : this(new MemorySnapshot()) { }

    internal GameplaySettings(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_profiles, Json));
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                _npcs = rows.Query(db => db.Set<NpcTuning>().SingleOrDefault()) ?? NpcTuning.Default;
                foreach (var r in rows.Query(rows.Gameplay.Load))
                    _profiles[r.Mode] = new GameplayTuning
                    {
                        StartSpeed = r.StartSpeed,
                        MaxSpeed = r.MaxSpeed,
                        SpeedGain = r.SpeedGain,
                        PipesPerLevel = r.PipesPerLevel,
                        StartGap = r.StartGap,
                        MinGap = r.MinGap,
                        GapReduction = r.GapReduction,
                        PipeMargin = r.PipeMargin,
                        MaxGapShift = r.MaxGapShift,
                        MinGapShift = r.MinGapShift,
                        PipeWidth = r.PipeWidth,
                        StartSpacing = r.StartSpacing,
                        MinSpacing = r.MinSpacing,
                        SpacingReduction = r.SpacingReduction,
                        FirstPipeLead = r.FirstPipeLead,
                        Gravity = r.Gravity,
                        FlapStrength = r.FlapStrength,
                        MaxFallSpeed = r.MaxFallSpeed,
                        BirdX = r.BirdX,
                        StartY = r.StartY,
                        StartYSpread = r.StartYspread,
                    };
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            using var document = JsonDocument.Parse(snapshot);
            var modes = document.RootElement;
            if (modes.TryGetProperty("modes", out var wrapped))
            {
                _npcs = modes.GetProperty("npcs").Deserialize<NpcTuning>(Json) ?? NpcTuning.Default;
                modes = wrapped;
            }
            var saved = modes.Deserialize<Dictionary<string, GameplayTuning>>(Json);
            if (saved is null) return;
            foreach (var (mode, tuning) in saved)
                if (Defaults.ContainsKey(mode) && tuning is not null && Validate(mode, tuning) is null)
                    _profiles[mode] = tuning;
        }
        catch (Exception ex) when (_store.IsFixture && ex is (IOException or UnauthorizedAccessException or JsonException))
        {
            // Defaults keep the game playable if the settings file cannot be read.
        }
    }

    public GameplayTuning ForMode(string mode)
    {
        lock (_gate) return _profiles[mode];
    }

    public Dictionary<string, GameplayTuning> Snapshot()
    {
        lock (_gate) return new(_profiles);
    }

    public static IReadOnlyDictionary<string, GameplayTuning> DefaultProfiles => new Dictionary<string, GameplayTuning>(Defaults);

    public static string? Validate(string mode, GameplayTuning tuning)
    {
        if (!Defaults.ContainsKey(mode)) return "Unknown game mode.";
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(tuning, new ValidationContext(tuning), errors, validateAllProperties: true))
            return errors[0].ErrorMessage ?? "A setting is out of range.";
        if (mode != Protocol.Endurance)
        {
            if (tuning.MaxSpeed < tuning.StartSpeed) return "Maximum speed must be at least the starting speed.";
            if (tuning.MinGap > tuning.StartGap) return "Minimum gap must be at most the starting gap.";
            if (tuning.MinSpacing > tuning.StartSpacing) return "Minimum spacing must be at most the starting spacing.";
            if (tuning.MinGapShift > 0 && tuning.MaxGapShift > 0 && tuning.MinGapShift > tuning.MaxGapShift)
                return "Minimum gap center shift must not exceed the maximum gap center shift.";
        }
        if (tuning.StartGap + 2 * tuning.PipeMargin > GameSim.WorldHeight - GameSim.GroundHeight)
            return "The starting gap and both pipe margins must fit above the ground.";
        double shortestSpacing = mode == Protocol.Endurance ? tuning.StartSpacing : tuning.MinSpacing;
        if (shortestSpacing <= tuning.PipeWidth + 2 * GameSim.BirdRadius)
            return "The tightest spacing must leave room for the bird between pipes.";
        if (tuning.StartY - tuning.StartYSpread < GameSim.BirdRadius ||
            tuning.StartY + tuning.StartYSpread > GameSim.WorldHeight - GameSim.GroundHeight - GameSim.BirdRadius)
            return "The starting height and its variation must stay inside the playfield.";
        return null;
    }

    public void Save(string mode, GameplayTuning tuning)
    {
        lock (_gate) Persist(new Dictionary<string, GameplayTuning>(_profiles) { [mode] = tuning });
    }

    public void SaveNpcs(NpcTuning npcs)
    {
        lock (_gate) Persist(_profiles, npcs);
    }

    public void ReplaceAll(Dictionary<string, GameplayTuning> profiles, NpcTuning? npcs = null)
    {
        lock (_gate) Persist(new(profiles), npcs);
    }

    private void Persist(Dictionary<string, GameplayTuning> next, NpcTuning? npcs = null)
    {
        if (_store is RelationalStore rows)
            rows.Save(db =>
            {
                if (npcs is not null)
                {
                    var saved = db.Set<NpcTuning>().Find(1);
                    if (saved is null) db.Add(npcs with { }).Property<int>("Id").CurrentValue = 1;
                    else db.Entry(saved).CurrentValues.SetValues(npcs);
                }
                return rows.Gameplay.Stage(db, ToRows(next));
            });
        else _store.Write(JsonSerializer.Serialize(new Configuration(next, npcs ?? _npcs), Json));
        _profiles = next;
        if (npcs is not null) _npcs = npcs;
    }

    private static IEnumerable<FlappyGameplay> ToRows(Dictionary<string, GameplayTuning> profiles)
    {
        foreach (var e in profiles)
            yield return new FlappyGameplay
            {
                Mode = e.Key,
                StartSpeed = e.Value.StartSpeed,
                MaxSpeed = e.Value.MaxSpeed,
                SpeedGain = e.Value.SpeedGain,
                PipesPerLevel = e.Value.PipesPerLevel,
                StartGap = e.Value.StartGap,
                MinGap = e.Value.MinGap,
                GapReduction = e.Value.GapReduction,
                PipeMargin = e.Value.PipeMargin,
                MaxGapShift = e.Value.MaxGapShift,
                MinGapShift = e.Value.MinGapShift,
                PipeWidth = e.Value.PipeWidth,
                StartSpacing = e.Value.StartSpacing,
                MinSpacing = e.Value.MinSpacing,
                SpacingReduction = e.Value.SpacingReduction,
                FirstPipeLead = e.Value.FirstPipeLead,
                Gravity = e.Value.Gravity,
                FlapStrength = e.Value.FlapStrength,
                MaxFallSpeed = e.Value.MaxFallSpeed,
                BirdX = e.Value.BirdX,
                StartY = e.Value.StartY,
                StartYspread = e.Value.StartYSpread,
            };
    }
}
