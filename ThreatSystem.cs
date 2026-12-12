using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace RustRemover;

public enum RaidFaction
{
    Rust = 0,
    Machine = 1,
    Insect = 2,
    Void = 3,
    Haunted = 4,
    Fungal = 5,
    Temporal = 6
}

public sealed class ThreatSystem : ModSystem
{
    private const string ConfigFile = "rustremover.json";
    private const string SaveKey = "rustremover.threat";
    private const int HistoryDays = 30;
    private static readonly (int Tier, int Kills, int Days)[] Thresholds =
    [
        (5, 250, HistoryDays),
        (4, 50, 20),
        (3, 30, 15),
        (2, 20, 10),
        (1, 10, 10)
    ];

    private ICoreServerAPI api = null!;
    private Dictionary<string, List<Kill>> history = new();
    private int startingTier;

    public double InitialSpawnMultiplier { get; private set; } = 1.0;

    public sealed record Kill(RaidFaction Faction, double Day, int Weight);

    public sealed class Config
    {
        public string Difficulty { get; set; } = "medium";
    }

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        LoadDifficulty();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
        api.Event.OnEntityDeath += OnDeath;
    }

    public int GetTier(string playerUid, RaidFaction faction)
    {
        if (!history.TryGetValue(playerUid, out var kills))
            return startingTier;

        double now = api.World.Calendar.TotalDays;
        foreach (var (tier, requiredKills, days) in Thresholds)
        {
            int score = kills.Where(kill => kill.Faction == faction
                && kill.Day >= now - days && kill.Day <= now).Sum(kill => kill.Weight);
            if (score >= requiredKills)
                return tier;
        }

        return startingTier;
    }

    private void LoadDifficulty()
    {
        Config? config = api.LoadModConfig<Config>(ConfigFile);
        if (config is null)
        {
            config = new Config();
            api.StoreModConfig(config, ConfigFile);
        }

        switch (config.Difficulty?.Trim().ToLowerInvariant())
        {
            case "easy":
                startingTier = 0;
                InitialSpawnMultiplier = 0.35;
                break;
            case "cutthroat":
                startingTier = 1;
                InitialSpawnMultiplier = 1.10;
                break;
            case "medium":
                startingTier = 0;
                InitialSpawnMultiplier = 1.0;
                break;
            default:
                startingTier = 0;
                InitialSpawnMultiplier = 1.0;
                api.Logger.Warning("Unknown difficulty in {0}. Using medium.", ConfigFile);
                break;
        }
    }

    private void OnDeath(Entity entity, DamageSource source)
    {
        if (source?.GetCauseEntity() is not EntityPlayer player || player.PlayerUID is not { } uid
            || GetFaction(entity.Code) is not { } faction)
            return;

        var now = api.World.Calendar.TotalDays;
        if (!history.TryGetValue(uid, out var kills))
            history[uid] = kills = [];

        kills.RemoveAll(kill => kill.Day < now - HistoryDays);
        int weight = entity.WatchedAttributes.GetInt("rustremover.unitTier") switch
        {
            1 => 2,
            2 => 4,
            _ => 1
        };
        kills.Add(new Kill(faction, now, weight));
    }

    internal static RaidFaction? GetFaction(AssetLocation? code)
    {
        if (code is null)
            return null;

        string path = code.Path;
        if (code.Domain == "retrotale")
        {
            return path switch
            {
                "bulk" => RaidFaction.Rust,
                "wish" or "zoyette" => RaidFaction.Haunted,
                "crumb" or "crumb-gloop" or "heist" or "tamper" or "thieflet" or "witness" => RaidFaction.Void,
                "kuleyda" or "kuleyda-nihlium" or "red-scarab" or "felmite" or "lankbug" or "lankbug-baby" => RaidFaction.Insect,
                "glirt" or "sod" or "tiollic" or "royal-razorback-male" or "shroomlord" => RaidFaction.Fungal,
                "archvalkoyev" or "resolute-valkoyev" or "tungster" or "evergrowth-seraph"
                    or "seraph-survivor" => RaidFaction.Temporal,
                _ => null
            };
        }

        if (code.Domain == "standresolute" && path == "valkoyev")
            return RaidFaction.Temporal;

        if (code.Domain == "rustremover")
        {
            return path switch
            {
                "drifter-soldier" or "shiver-troop" or "bowtorn-soldier"
                    or "drifter-priest" or "shivering-tamer" => RaidFaction.Rust,
                "locust-grunt" or "radopo" => RaidFaction.Machine,
                "archrursia" => RaidFaction.Rust,
                "archfelkoy" => RaidFaction.Haunted,
                "archvalkoyev-light" or "archvalkoyev-life" or "archvalkoyev-time" or "archvalkoyev-creation" => RaidFaction.Temporal,
                _ => null
            };
        }

        if (code.Domain != "game")
            return null;

        if (path.StartsWith("drifter-") || path.StartsWith("shiver-") || path.StartsWith("bowtorn-"))
            return RaidFaction.Rust;
        if (path is "locust-bronze" or "locust-corrupt" or "locust-corrupt-sawblade"
            or "bell-normal" or "bellmini-normal" or "eidolon-immobilized")
            return RaidFaction.Machine;

        return null;
    }

    private void Load()
    {
        byte[]? data = api.WorldManager.SaveGame.GetData(SaveKey);
        history = data is null ? new() : JsonSerializer.Deserialize<Dictionary<string, List<Kill>>>(data) ?? new();
    }

    private void Save()
    {
        double cutoff = api.World.Calendar.TotalDays - HistoryDays;
        foreach (string uid in history.Keys.ToArray())
        {
            history[uid].RemoveAll(kill => kill.Day < cutoff);
            if (history[uid].Count == 0)
                history.Remove(uid);
        }

        api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(history));
    }

    public override void Dispose()
    {
        if (api is null)
            return;

        api.Event.SaveGameLoaded -= Load;
        api.Event.GameWorldSave -= Save;
        api.Event.OnEntityDeath -= OnDeath;
    }
}
