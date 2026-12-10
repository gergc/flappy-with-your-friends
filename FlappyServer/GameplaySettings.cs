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

    public sealed record Field(string Key, string Label, string Group, double Min, double Max, bool Integer, bool Ramp);

    public static IReadOnlyList<Field> Fields { get; } = typeof(GameplayTuning).GetProperties()
        .Where(p => p.IsDefined(typeof(RangeAttribute)))
        .Select(p =>
        {
            var range = p.GetCustomAttribute<RangeAttribute>()!;
            var display = p.GetCustomAttribute<DisplayAttribute>()!;
            bool ramp = p.Name is nameof(GameplayTuning.PipesPerLevel) or nameof(GameplayTuning.MaxSpeed)
                or nameof(GameplayTuning.SpeedGain) or nameof(GameplayTuning.MinGap) or nameof(GameplayTuning.GapReduction)
                or nameof(GameplayTuning.MinSpacing) or nameof(GameplayTuning.SpacingReduction);
            return new Field(JsonNamingPolicy.CamelCase.ConvertName(p.Name), display.Name!, display.GroupName!,
                Convert.ToDouble(range.Minimum), Convert.ToDouble(range.Maximum), p.PropertyType == typeof(int), ramp);
        }).ToArray();

    private readonly object _gate = new();
    private readonly SnapshotStore _store;
    private Dictionary<string, GameplayTuning> _profiles = new(Defaults);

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
            var saved = JsonSerializer.Deserialize<Dictionary<string, GameplayTuning>>(snapshot, Json);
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

    public void ReplaceAll(Dictionary<string, GameplayTuning> profiles)
    {
        lock (_gate) Persist(new(profiles));
    }

    private void Persist(Dictionary<string, GameplayTuning> next)
    {
        if (_store is RelationalStore rows)
            rows.Save(db => rows.Gameplay.Stage(db, next.Select(e => new FlappyGameplay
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
            })));
        else _store.Write(JsonSerializer.Serialize(next, Json));
        _profiles = next;
    }
}
