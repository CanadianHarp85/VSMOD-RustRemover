using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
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
    private byte[]? unreadableHistory;

    public double InitialSpawnMultiplier { get; private set; } = 1.0;

    public sealed record Kill(RaidFaction Faction, double Day, int Weight);

    public sealed class Config
    {
        public string Difficulty { get; set; } = "medium";
    }

    public override void AssetsFinalize(ICoreAPI core)
    {
        if (core is not ICoreServerAPI server) return;
        api = server;
        LoadDifficulty();
        ApplySpawnDifficulty();
    }

    private void ApplySpawnDifficulty()
    {
        if (InitialSpawnMultiplier == 1) return;
        var adjusted = new HashSet<RuntimeSpawnConditions>(ReferenceEqualityComparer.Instance);
        foreach (var type in api.World.EntityTypes)
        {
            if (GetFaction(type.Code) == null || type.Server?.SpawnConditions?.Runtime is not { } runtime ||
                !adjusted.Add(runtime)) continue;
            runtime.Chance = Math.Min(1, runtime.Chance * InitialSpawnMultiplier);
        }
    }

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
        api.Event.OnEntityDeath += OnDeath;
        api.ChatCommands.Create("rustthreat")
            .WithDescription("Show your current RustRemover threat tier by faction")
            .RequiresPrivilege(Privilege.chat)
            .RequiresPlayer()
            .HandleWith(args => TextCommandResult.Success(string.Join(", ", GetThreatLevels(args.Caller.Player.PlayerUID))));
    }

    public int GetTier(string playerUid, RaidFaction faction)
    {
        if (api.ModLoader.GetModSystem<RustOutposts>()?.CampaignTier(playerUid, faction) is int campaignTier)
            return campaignTier;
        if (!history.TryGetValue(playerUid, out var kills))
            return startingTier;

        double now = api.World.Calendar.TotalDays;
        foreach (var (tier, requiredKills, days) in Thresholds)
        {
            long score = kills.Where(kill => kill.Faction == faction
                && kill.Day >= now - days && kill.Day <= now).Sum(kill => (long)kill.Weight);
            if (score >= requiredKills)
                return tier;
        }

        return startingTier;
    }

    internal void ResetFaction(string uid, RaidFaction faction)
    {
        if (history.TryGetValue(uid, out var kills)) kills.RemoveAll(kill => kill.Faction == faction);
    }

    internal string[] GetThreatLevels(string playerUid) => Enum.GetValues<RaidFaction>()
        .Select(faction => $"{faction} {GetTier(playerUid, faction)}")
        .ToArray();

    private void LoadDifficulty()
    {
        Config? config;
        try
        {
            config = api.LoadModConfig<Config>(ConfigFile);
        }
        catch (Exception error) when (error is IOException or Newtonsoft.Json.JsonException)
        {
            api.Logger.Warning("[rustremover] Could not read {0}; using medium: {1}", ConfigFile, error.Message);
            config = new Config();
        }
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

        var outposts = api.ModLoader.GetModSystem<RustOutposts>();
        if (outposts?.CampaignTier(uid, faction) != null) return;

        var now = api.World.Calendar.TotalDays;
        int previous = GetTier(uid, faction);
        if (!history.TryGetValue(uid, out var kills))
            history[uid] = kills = [];

        kills.RemoveAll(kill => kill.Day < now - HistoryDays);
        kills.Add(new Kill(faction, now, KillWeight(entity)));
        int current = GetTier(uid, faction);
        if (current > previous && player.Player is IServerPlayer serverPlayer)
            serverPlayer.SendMessage(GlobalConstants.GeneralChatGroup,
                Lang.GetL(serverPlayer.LanguageCode, "rustremover:notice-threat-tier",
                    Lang.GetL(serverPlayer.LanguageCode, $"rustremover:faction-{faction.ToString().ToLowerInvariant()}"), current),
                EnumChatType.Notification);
    }

    private static int KillWeight(Entity entity)
    {
        int defaultTier = entity.Code is { Domain: "rustremover",
            Path: "drifter-soldier" or "shiver-troop" or "bowtorn-soldier" or "locust-grunt" } ? 1 : 0;
        return entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey, defaultTier) switch
        {
            1 => 2,
            2 => 4,
            _ => 1
        };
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
                "wish" or "zoyette" or "ponder" or "dark-seraph" or "darkseraph" => RaidFaction.Haunted,
                "crumb" or "crumb-gloop" or "heist" or "tamper" or "thieflet" or "witness" => RaidFaction.Void,
                "kuleyda" or "kuleyda-nihlium" or "red-scarab" or "felmite" or "lankbug" or "lankbug-baby" => RaidFaction.Insect,
                "glirt" or "sod" or "tiollic" or "royal-razorback-male" or "shroomlord" or "pudcap" => RaidFaction.Fungal,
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
                "locust-grunt" or "locust-sentry" or "locust-enforcer" or "locust-royal-guard" or "radopo" or "gearbound-hivequeen" or "gearbound-hivequeen-6" or "gearbound-hivequeen-7"
                    or "gearbound-hivequeen-8" or "gearbound-hivequeen-10" or "machine-outpost-keeper"
                    or "hivequeen-envoy" or "hivequeen-overlord-guard" => RaidFaction.Machine,
                "archrursia" or "rustwolf" or "rustmoose" or "drifter-infiltrator" or "drifter-king" => RaidFaction.Rust,
                "kuleyda-broodguard" or "insect-outpost-keeper" or "broodmother-kuleyda" or "broodmother-kuleyda-6"
                    or "broodmother-kuleyda-7" or "broodmother-kuleyda-8" or "broodmother-kuleyda-10"
                    or "broodmother-envoy" or "brood-overlord-guard" or "logimar-beetle" or "infantrybug" => RaidFaction.Insect,
                "pudcap" or "glirt-warden" or "tiollic-sentry" or "glirt-elite" or "fungal-outpost-keeper" or "shroomlord-6"
                    or "shroomlord-7" or "shroomlord-8" or "shroomlord-10" or "shroomlord-envoy" or "fungal-overlord-guard" => RaidFaction.Fungal,
                "thieflet-scout" or "void-skirmisher" or "void-sentinel" or "void-monarch-guard" or "void-monarch"
                    or "void-outpost-keeper" or "void-monarch-envoy" or "void-overlord-guard" => RaidFaction.Void,
                "archfelkoy" or "dark-seraph" or "dark-seraph-stalker" or "dark-seraph-guard"
                    or "dark-seraph-escort" or "haunting-outpost-keeper" or "archfelkoy-envoy"
                    or "haunting-overlord-guard" => RaidFaction.Haunted,
                "archvalkoyev-light" or "archvalkoyev-life" or "archvalkoyev-time" or "archvalkoyev-creation"
                    or "temporal-seraph-sentry" or "valkoyev-trooper" or "tungster-guard" or "resolute-vanguard"
                    or "temporal-outpost-keeper" or "archvalkoyev-envoy" or "temporal-overlord-guard" => RaidFaction.Temporal,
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

    internal static Dictionary<string, List<Kill>> ReadHistory(byte[] data)
    {
        var rows = JsonSerializer.Deserialize<Dictionary<string, List<Kill>?>>(data)
            ?? new Dictionary<string, List<Kill>?>();
        var result = new Dictionary<string, List<Kill>>();
        foreach (var (player, kills) in rows)
        {
            if (string.IsNullOrWhiteSpace(player) || kills == null) continue;
            var valid = kills.Where(kill => kill != null && double.IsFinite(kill.Day) &&
                Enum.IsDefined(kill.Faction) && kill.Weight is 1 or 2 or 4).ToList();
            if (valid.Count > 0) result.Add(player, valid);
        }
        return result;
    }

    private void Load()
    {
        byte[]? data = api.WorldManager.SaveGame.GetData(SaveKey);
        unreadableHistory = null;
        try
        {
            history = data is null ? new() : ReadHistory(data);
        }
        catch (JsonException error)
        {
            history = new();
            unreadableHistory = data;
            api.Logger.Warning("[rustremover] Threat history is unreadable and will be backed up: {0}", error.Message);
        }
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

        if (unreadableHistory != null)
        {
            string backup = $"{SaveKey}.backup.{Guid.NewGuid():N}";
            api.WorldManager.SaveGame.StoreData(backup, unreadableHistory);
            unreadableHistory = null;
            api.Logger.Warning("[rustremover] Preserved unreadable threat history under {0}.", backup);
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
