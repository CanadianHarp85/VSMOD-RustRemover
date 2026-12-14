using System.Text.Json;
using System.Text.Json.Serialization;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class RaidTestHistory : ModSystem
{
    private const string SaveKey = "rustremover.test-raid-reports";
    private const int MaxProblems = 8;
    internal const string StallProblem = "Possibly stuck";
    private ICoreServerAPI api = null!;
    private PlayerRegions regions = null!;
    private Harmony? bombPatch;
    private Ledger ledger = new();

    private sealed class Ledger
    {
        public Dictionary<string, Wave> Active { get; init; } = new();
        public Dictionary<string, CompletedReports> Reports { get; init; } = new();
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, Wave>? Completed { get; set; } // The 0.1.38 save format.
        public Dictionary<string, long> Cleared { get; init; } = new();
    }

    private sealed class CompletedReports
    {
        public RaidFaction Latest { get; set; }
        public Dictionary<RaidFaction, Wave> ByFaction { get; init; } = new();
    }

    private sealed class Wave
    {
        public required string Id { get; init; }
        public RaidFaction Faction { get; init; }
        public long Deadline { get; init; }
        public Strongholds.Site? Anchor { get; init; }
        public Dictionary<long, Raider> Raiders { get; init; } = new();
    }

    private sealed class Raider
    {
        public required string Name { get; init; }
        public bool Reached { get; set; }
        public bool Ended { get; set; }
        public bool? Stalled { get; set; }
        public Dictionary<string, int> Broken { get; init; } = new();
        public List<PathProblem> Problems { get; init; } = [];
        public bool ProblemsTruncated { get; set; }
    }

    private sealed record PathProblem(string Kind, Strongholds.Site Position, Strongholds.Site? Approach);

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        bombPatch = RaidTestBombs.Patch(api.Logger);
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += () =>
            api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(ledger));
        api.Event.OnEntitySpawn += actor => Track(actor);
        api.Event.OnEntityLoaded += actor => Track(actor);
        api.Event.OnEntityDeath += (actor, _) => End(actor);
        api.Event.OnEntityDespawn += (actor, data) =>
        {
            ObserveArrival(actor);
            if (data.Reason != EnumDespawnReason.Unload) End(actor);
        };
        api.Event.RegisterGameTickListener(_ =>
        {
            if (ledger.Active.Count == 0 && ledger.Cleared.Count == 0) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (string uid in ledger.Active.Keys.ToArray()) FinishIfEnded(uid, now);
            foreach (var (id, until) in ledger.Cleared.Where(entry => entry.Value <= now).ToArray())
                ledger.Cleared.Remove(id);
        }, 1000);
    }

    public override void Dispose() => bombPatch?.UnpatchAll(bombPatch.Id);

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } data) return;
        try { ledger = ReadLedger(data); }
        catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load test raid reports: {0}", error.Message); }
    }

    private static Ledger ReadLedger(byte[] data)
    {
        var saved = JsonSerializer.Deserialize<Ledger>(data) ?? new();
        if (saved.Completed == null) return saved;
        foreach (var (uid, wave) in saved.Completed)
            if (!saved.Reports.ContainsKey(uid)) SaveCompleted(saved, uid, wave);
        saved.Completed = null;
        return saved;
    }

    private static void SaveCompleted(Ledger destination, string uid, Wave wave)
    {
        if (!destination.Reports.TryGetValue(uid, out var reports))
            destination.Reports[uid] = reports = new CompletedReports();
        reports.ByFaction[wave.Faction] = wave;
        reports.Latest = wave.Faction;
    }

    private Raider? Track(Entity actor) => FindRaider(actor, allowNewWave: true);

    private Raider? FindRaider(Entity actor, bool allowNewWave)
    {
        if (RustRaids.TestRaidOrder(actor) is not { } order) return null;
        string uid = order.GetString("target");
        string id = order.GetString("wave");
        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(id)) return null;

        var faction = RustOutposts.ActorFaction(order);
        Wave wave;
        if (ledger.Reports.TryGetValue(uid, out var reports) &&
            reports.ByFaction.TryGetValue(faction, out var completed) && completed.Id == id)
            return completed.Raiders.GetValueOrDefault(actor.EntityId);
        if (ledger.Cleared.ContainsKey(id)) return null;
        if (!ledger.Active.TryGetValue(uid, out var active))
        {
            long deadline = order.GetLong("until");
            if (!allowNewWave || !actor.Alive || deadline <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return null;
            wave = new Wave
            {
                Id = id, Deadline = deadline, Faction = faction,
                Anchor = new Strongholds.Site(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), order.GetInt("dimension"))
            };
            ledger.Active.Add(uid, wave);
        }
        else
        {
            if (active.Id != id) return null;
            wave = active;
        }

        if (!wave.Raiders.TryGetValue(actor.EntityId, out var raider))
        {
            raider = new Raider { Name = actor.Code?.Path ?? "raider", Reached = RaidTestStatus.HasReached(actor), Stalled = false };
            wave.Raiders.Add(actor.EntityId, raider);
        }
        return raider;
    }

    internal void ObserveArrival(Entity actor)
    {
        if (Track(actor) is { Reached: false } raider && RustRaids.TestRaidOrder(actor) is { } order)
            raider.Reached = RaidTestStatus.HasReached(actor) || regions.Contains(order.GetString("target"), actor.Pos.AsBlockPos);
    }

    private void End(Entity actor)
    {
        ObserveArrival(actor);
        if (Track(actor) is { } raider) raider.Ended = true;
    }

    internal bool IsActive(string uid)
    {
        FinishIfEnded(uid, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return ledger.Active.ContainsKey(uid);
    }

    internal Strongholds.Site? ActiveAnchor(string uid) =>
        IsActive(uid) ? ledger.Active[uid].Anchor : null;

    internal void Clear(string uid)
    {
        if (!ledger.Active.Remove(uid, out var wave)) return;
        ledger.Cleared[wave.Id] = wave.Deadline;
        SaveCompleted(ledger, uid, wave);
    }

    internal bool WasCleared(string waveId) => ledger.Cleared.ContainsKey(waveId);

    private void FinishIfEnded(string uid, long now)
    {
        if (!ledger.Active.TryGetValue(uid, out var wave) ||
            (now < wave.Deadline && wave.Raiders.Values.Any(raider => !raider.Ended))) return;
        ledger.Active.Remove(uid);
        SaveCompleted(ledger, uid, wave);
    }

    internal static void PathProblemAt(Entity actor, string kind, BlockPos? approach = null)
    {
        if (RustRaids.TestRaidOrder(actor) == null) return;
        actor.World.Api.ModLoader.GetModSystem<RaidTestHistory>()?.RecordProblem(actor, kind, approach);
    }

    private void RecordProblem(Entity actor, string kind, BlockPos? approach)
    {
        if (Track(actor) is not { } raider) return;
        if (kind == StallProblem) raider.Stalled = true;
        var problem = new PathProblem(kind, new Strongholds.Site(actor.Pos.AsBlockPos),
            approach == null ? null : new Strongholds.Site(approach));
        if (raider.Problems.Contains(problem)) return;
        if (raider.Problems.Count < MaxProblems) raider.Problems.Add(problem);
        else raider.ProblemsTruncated = true;
    }

    internal static Block? BeforeBreak(Entity actor, IBlockAccessor blocks, BlockPos at) =>
        RustRaids.TestRaidOrder(actor) != null ? blocks.GetBlock(at, BlockLayersAccess.Solid) : null;

    internal static void BreakBlock(Entity actor, IBlockAccessor blocks, BlockPos at, float dropMultiplier = 1)
    {
        var original = BeforeBreak(actor, blocks, at);
        blocks.BreakBlock(at, null, dropMultiplier);
        RecordBroken(actor, blocks, at, original);
    }

    internal static void RecordBroken(Entity actor, IBlockAccessor blocks, BlockPos at, Block? original)
    {
        if (original is not { Id: > 0, Code: { } code } || blocks.GetBlock(at, BlockLayersAccess.Solid).Id == original.Id) return;
        if (actor.World.Api.ModLoader.GetModSystem<RaidTestHistory>()?.FindRaider(actor, allowNewWave: false) is not { } raider) return;
        string key = code.ToString();
        raider.Broken[key] = raider.Broken.GetValueOrDefault(key) + 1;
    }

    internal string Report(string uid, RaidFaction? faction = null)
    {
        IsActive(uid);
        var reports = ledger.Reports.GetValueOrDefault(uid);
        var wave = reports?.ByFaction.GetValueOrDefault(faction ?? reports.Latest);
        if (wave == null)
        {
            var current = ledger.Active.GetValueOrDefault(uid);
            if (current != null && (!faction.HasValue || current.Faction == faction.Value))
                return "Your test raid is still active. The report is available after it ends.";
            return faction is { } requested
                ? $"You have no completed {requested} test raid to report."
                : "You have no completed test raid to report.";
        }
        var lines = new List<string>
        {
            $"Last completed test raid ({wave.Faction}): {wave.Raiders.Values.Count(raider => raider.Reached)}/{wave.Raiders.Count} reached your PlayerRegion."
        };
        foreach (var (id, raider) in wave.Raiders.OrderBy(pair => pair.Key))
        {
            lines.Add($"{raider.Name} #{id} | {(raider.Reached ? "reached" : "entry not observed")}");
            string broken = string.Join(", ", raider.Broken.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key)
                .Select(pair => $"{pair.Key} ×{pair.Value}"));
            lines.Add(broken.Length > 0 ? $"  Broke {broken}" : "  Broke 0 blocks");
            foreach (var problem in raider.Problems)
            {
                string approach = problem.Approach is { } site ? $" (approach {Coordinates(site)})" : "";
                lines.Add($"  {problem.Kind} at {Coordinates(problem.Position)}{approach}");
            }
            if (raider.ProblemsTruncated) lines.Add("  Additional pathing problems omitted.");
        }
        return string.Join("\n", lines);
    }

    internal string ReportAll(string uid)
    {
        IsActive(uid);
        var reports = ledger.Reports.GetValueOrDefault(uid);
        var lines = new List<string>
        {
            "Latest completed test raids by faction",
            "Faction | Reached PlayerRegion | Blocks broken | Raiders stalled"
        };
        bool hasLowerBound = false;
        foreach (var faction in RustOutposts.Factions)
        {
            if (reports?.ByFaction.GetValueOrDefault(faction) is not { } wave)
            {
                lines.Add($"{faction} | No completed report");
                continue;
            }
            int reached = 0, stalled = 0;
            long broken = 0;
            bool incompleteStalls = false;
            foreach (var raider in wave.Raiders.Values)
            {
                if (raider.Reached) reached++;
                broken += raider.Broken.Values.Sum(count => (long)count);
                if (raider.Stalled ?? raider.Problems.Any(problem => problem.Kind == StallProblem)) stalled++;
                else if (raider.Stalled == null && raider.ProblemsTruncated) incompleteStalls = true;
            }
            hasLowerBound |= incompleteStalls;
            lines.Add($"{faction} | {reached}/{wave.Raiders.Count} | {broken} | {stalled}{(incompleteStalls ? "+" : "")}");
        }
        if (hasLowerBound) lines.Add("+ indicates a minimum for an older report with truncated pathing details.");
        return string.Join("\n", lines);
    }

    private static string Coordinates(Strongholds.Site site) => $"{site.X}, {site.Y}, {site.Z}";
}
