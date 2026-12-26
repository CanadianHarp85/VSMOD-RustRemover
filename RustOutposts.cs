using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RustOutposts : ModSystem
{
    private const string SaveKey = "rustremover.rust-outposts";
    private static readonly (int X, int Z)[] EscortPosts = [(-2,-2), (2,-2), (1,2), (-2,2), (0,-3), (0,3)];
    internal const string OrderKey = "rustremover.outpost";
    private static readonly AssetLocation KeeperCode = new("rustremover:outpost-keeper");
    internal static readonly AssetLocation HivequeenCode = new("rustremover:gearbound-hivequeen");
    internal static readonly RaidFaction[] Factions = [RaidFaction.Rust, RaidFaction.Machine, RaidFaction.Insect, RaidFaction.Fungal, RaidFaction.Haunted, RaidFaction.Temporal, RaidFaction.Void];
    private static readonly AssetLocation VoidMonarchCode = new("rustremover:void-monarch");
    private static readonly AssetLocation ArchfelkoyCode = new("rustremover:archfelkoy");
    private static readonly AssetLocation ShroomlordCode = new("retrotale:shroomlord");
    internal static readonly AssetLocation KingCode = new("rustremover:drifter-king");
    private static readonly AssetLocation[] Soldiers =
        [new("rustremover:drifter-soldier"), new("rustremover:shiver-troop"), new("rustremover:bowtorn-soldier")];
    private Dictionary<string, Camp> camps = new();
    private Dictionary<string, Camp> machineCamps = new();
    private Dictionary<string, Camp> insectCamps = new();
    private Dictionary<string, Camp> fungalCamps = new();
    private Dictionary<string, Camp> hauntingCamps = new();
    private Dictionary<string, Camp> temporalCamps = new();
    private Dictionary<string, Camp> voidCamps = new();
    private Dictionary<string, int> progress = new();
    private Dictionary<string, int> machineProgress = new();
    private Dictionary<string, int> insectProgress = new();
    private Dictionary<string, int> fungalProgress = new();
    private Dictionary<string, int> hauntingProgress = new();
    private Dictionary<string, int> temporalProgress = new();
    private Dictionary<string, int> voidProgress = new();
    private Dictionary<string, List<Strongholds.Site>> abandoned = new();
    private readonly Dictionary<(string Uid, RaidFaction Faction), long> scoutAfter = new();
    private ICoreServerAPI api = null!;
    private OutpostTerrain terrain = null!;
    private PlayerRegions regions = null!;
    private Strongholds homes = null!;
    private ThreatSystem threat = null!;
    private DrifterHunting hunting = null!;
    private object? loadTicket;
    private long loadDeadline;
    private TagSetFast animalTag;
    private bool hasAnimalTag;

    private sealed class Camp
    {
        public Strongholds.Site Site { get; init; } = null!;
        public RaidFaction Faction { get; init; } = RaidFaction.Rust;
        public int Stage { get; set; }
        public int Rank { get; set; } = 2;
        public double? Due { get; set; }
        public int ClearRadius { get; set; } = 1;
        public int ClearCursor { get; set; }
        public int MusterRank { get; set; }
        public double NextPatrol { get; set; }
        public int PatrolVersion { get; set; }
        public double NextWave { get; set; }
        public bool KingArrived { get; set; }
        public bool KingDefeated { get; set; }
        public double ReturnDay { get; set; }
        public bool KeeperArrived { get; set; }
        public int EnvoysRemaining { get; set; }
        public int MusterGeneration { get; set; }
        public int? RadopoGeneration { get; set; }
        public int? LogimarGeneration { get; set; }
    }

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void Start(ICoreAPI core)
    {
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskOutpostDuty)))
            AiTaskRegistry.Register<AiTaskOutpostDuty>(AiTaskOutpostDuty.Code);
    }

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        terrain = new OutpostTerrain(api);
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        homes = api.ModLoader.GetModSystem<Strongholds>();
        threat = api.ModLoader.GetModSystem<ThreatSystem>();
        hunting = api.ModLoader.GetModSystem<DrifterHunting>();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
        api.Event.OnEntityLoaded += AttachDuty;
        api.Event.OnEntityDeath += OnDeath;
        api.Event.DidPlaceBlock += (_, _, selection, _) => terrain.RecordPlayerEdit(selection?.Position);
        api.Event.DidBreakBlock += (_, _, selection) => terrain.RecordPlayerEdit(selection?.Position);
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
            hasAnimalTag = api.EntityTagRegistry.TryCreateTagSet(out animalTag, (IEnumerable<string>)new[] { "animal" }) == TagRegistryError.None);
        api.Event.RegisterGameTickListener(Tick, 5000);
    }

    private void Tick(float dt)
    {
        double day = api.World.Calendar.TotalDays;
        foreach (var player in api.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            if (player.ConnectionState != EnumClientState.Playing ||
                player.WorldData.CurrentGameMode != EnumGameMode.Survival ||
                player.Entity is not { Alive: true, Teleporting: false }) continue;
            string uid = player.PlayerUID;
            foreach (var faction in Factions)
            {
                if (faction == RaidFaction.Insect && InsectUnits.Any(code => api.World.GetEntityType(code) == null) ||
                    faction == RaidFaction.Fungal && (api.World.GetEntityType(ShroomlordCode) == null ||
                        FungalUnits.Any(code => api.World.GetEntityType(code) == null))) continue;
                int tier = threat.GetTier(uid, faction);
                if (Camps(faction).TryGetValue(uid, out var camp))
                {
                    camp.Rank = Math.Max(camp.Rank, tier);
                    if (faction == RaidFaction.Machine && camp.KingDefeated && camp.ReturnDay == 0 &&
                        machineProgress.GetValueOrDefault(uid) is > -10 and < 0)
                        camp.ReturnDay = NextRecovery(day);
                    var home = camp.Site.Position();
                    if (RustRaids.Loaded(api.World.BlockAccessor, home)) UpdateCamp(uid, camp, day);
                    else if (NeedsMuster(camp, day))
                        WhenLoaded(home.X / OutpostTerrain.Size, home.Z / OutpostTerrain.Size,
                            () => UpdateCamp(uid, camp, api.World.Calendar.TotalDays));
                    if (!camp.KingDefeated) ClearNext(camp);
                }
                else if (tier >= 2 && homes.GetAnchor(uid)?.Site is { Dimension: 0 } anchor)
                    Scout(uid, anchor, faction);
            }
        }
    }

    private Dictionary<string, Camp> Camps(RaidFaction faction) => faction switch
    {
        RaidFaction.Machine => machineCamps,
        RaidFaction.Insect => insectCamps,
        RaidFaction.Fungal => fungalCamps,
        RaidFaction.Haunted => hauntingCamps,
        RaidFaction.Temporal => temporalCamps,
        RaidFaction.Void => voidCamps,
        _ => camps
    };

    private void Scout(string uid, Strongholds.Site anchor, RaidFaction faction)
    {
        long now = api.World.ElapsedMilliseconds;
        if (scoutAfter.GetValueOrDefault((uid, faction)) > now) return;
        var random = api.World.Rand;
        double angle = random.NextDouble() * Math.Tau;
        // Try the preferred distance repeatedly before sampling the wider band.
        int radius = random.Next(3) != 0 ? 20 : random.Next(21, 31);
        int x = anchor.X / OutpostTerrain.Size + (int)Math.Round(Math.Cos(angle) * radius);
        int z = anchor.Z / OutpostTerrain.Size + (int)Math.Round(Math.Sin(angle) * radius);
        scoutAfter[(uid, faction)] = now + 15_000;
        if (!EligibleDistance(uid, x, z) || IsAbandoned(uid, x, z) || !api.World.BlockAccessor.IsValidPos(
            new BlockPos(x * OutpostTerrain.Size, 1, z * OutpostTerrain.Size, 0))) return;
        WhenLoaded(x, z, () =>
        {
            if (Camps(faction).ContainsKey(uid) || !EligibleDistance(uid, x, z) || IsAbandoned(uid, x, z) || terrain.FindFoundation(x, z, faction) is not { } foundation ||
                threat.GetTier(uid, faction) < 2) return;
            StartCamp(uid, foundation, api.World.Calendar.TotalDays, faction);
        });
    }

    private bool EligibleDistance(string uid, int x, int z)
    {
        double target = regions.DistanceToRegionInChunks(uid, x, z, 0);
        return target is >= 20 and <= 30 && homes.KnownPlayers.Where(other => other != uid)
            .All(other => regions.DistanceToRegionInChunks(other, x, z, 0) >= 12) &&
            Factions.SelectMany(faction => Camps(faction).Values).All(camp => camp.Site.X / OutpostTerrain.Size != x || camp.Site.Z / OutpostTerrain.Size != z);
    }

    private bool IsAbandoned(string uid, int x, int z) => abandoned.TryGetValue(uid, out var sites) &&
        sites.Any(site => site.X / OutpostTerrain.Size == x && site.Z / OutpostTerrain.Size == z);

    private Camp StartCamp(string uid, BlockPos foundation, double day, RaidFaction faction) =>
        Camps(faction)[uid] = new Camp { Site = new Strongholds.Site(foundation), Due = day + 2, Faction = faction };

    private Dictionary<string, int> Campaign(RaidFaction faction) => faction switch
    {
        RaidFaction.Machine => machineProgress,
        RaidFaction.Insect => insectProgress,
        RaidFaction.Fungal => fungalProgress,
        RaidFaction.Haunted => hauntingProgress,
        RaidFaction.Temporal => temporalProgress,
        RaidFaction.Void => voidProgress,
        _ => progress
    };

    internal int? CampaignTier(string uid, RaidFaction faction) =>
        Factions.Contains(faction) && Campaign(faction).TryGetValue(uid, out int tier) ? Math.Max(tier, 0) : null;

    private static bool NeedsMuster(Camp camp, double day) =>
        camp.KingDefeated ? camp.ReturnDay > 0 && day >= camp.ReturnDay && !camp.KeeperArrived :
        camp.Due is double due && day >= due || camp.Stage >= 2 && (camp.Stage == 2 && camp.Rank >= 3 ||
            camp.MusterRank < GarrisonRank(camp)) || camp.Stage == 3 && camp.Rank >= 5 && !camp.KingArrived ||
        NeedsSiegeUnit(camp);

    private static bool NeedsSiegeUnit(Camp camp) => camp.Stage == 3 && camp.Rank >= 4 && (camp.Faction switch
    {
        RaidFaction.Machine => camp.RadopoGeneration != camp.MusterGeneration,
        RaidFaction.Insect => camp.LogimarGeneration != camp.MusterGeneration,
        _ => false
    });

    private void UpdateCamp(string uid, Camp camp, double day)
    {
        if (camp.KingDefeated)
        {
            if (camp.ReturnDay > 0 && day >= camp.ReturnDay && !camp.KeeperArrived)
            {
                var at = camp.Site.Position();
                var recoveryUnit = camp.Faction == RaidFaction.Rust ? Infiltration.Code : CodeFor(camp.Faction, 3, 0);
                var keeper = camp.Faction switch
                {
                    RaidFaction.Machine => new AssetLocation("rustremover:machine-outpost-keeper"),
                    RaidFaction.Insect => new AssetLocation("rustremover:insect-outpost-keeper"),
                    RaidFaction.Fungal => new AssetLocation("rustremover:fungal-outpost-keeper"),
                    RaidFaction.Haunted => new AssetLocation("rustremover:haunting-outpost-keeper"),
                    RaidFaction.Temporal => new AssetLocation("rustremover:temporal-outpost-keeper"),
                    RaidFaction.Void => new AssetLocation("rustremover:void-outpost-keeper"),
                    _ => KeeperCode
                };
                camp.KeeperArrived = SpawnRoster(uid, camp, new[]
                {
                    (recoveryUnit, at.AddCopy(-2, 1, 1), "recovery", 3),
                    (recoveryUnit, at.AddCopy(2, 1, 1), "recovery", 3),
                    (keeper, at.UpCopy(), "keeper", 4)
                }, day);
            }
            return;
        }
        if (camp.Stage == 2 && camp.Rank >= 3 && camp.Due == null)
        {
            camp.Due = day + 4;
            camp.ClearRadius = 4;
            camp.ClearCursor = 0;
        }
        if (camp.Due is double due && day >= due && terrain.Build(camp.Site.Position(), camp.Stage + 1, camp.Faction))
        {
            camp.Stage++;
            camp.Due = camp.Stage == 1 ? day + 3 : null;
        }
        if (camp.Stage == 0) return;
        if (camp.Stage >= 2) Muster(uid, camp, day);
        if (NeedsSiegeUnit(camp)) MusterSiegeUnit(uid, camp, day);
        int patrolVersion = camp.Stage == 3 && camp.Rank >= 4 ? 4 : camp.Stage;
        if (camp.PatrolVersion != patrolVersion)
        {
            foreach (var actor in Actors(uid, camp.Faction).Where(actor => Order(actor).GetString("role") == "patrol").ToArray())
                actor.Die(EnumDespawnReason.Expire);
            camp.NextPatrol = day;
            camp.PatrolVersion = patrolVersion;
        }
        if (day >= camp.NextPatrol && !Actors(uid, camp.Faction).Any(entity => Order(entity).GetString("role") == "patrol"))
        {
            if (SpawnPatrol(uid, camp, day)) camp.NextPatrol = day + .5;
        }
        foreach (var actor in Actors(uid, camp.Faction).ToArray())
        {
            var order = Order(actor);
            if (order.GetString("role") == "patrol" && order.GetDouble("expires") <= day)
                actor.Die(EnumDespawnReason.Expire);
        }
    }

    private void ClearNext(Camp camp)
    {
        int diameter = camp.ClearRadius * 2 + 1;
        if (camp.ClearCursor >= diameter * diameter) return;
        int cursor = camp.ClearCursor;
        int x = camp.Site.X / OutpostTerrain.Size + cursor % diameter - camp.ClearRadius;
        int z = camp.Site.Z / OutpostTerrain.Size + cursor / diameter - camp.ClearRadius;
        if (!api.World.BlockAccessor.IsValidPos(new BlockPos(x * OutpostTerrain.Size, 1, z * OutpostTerrain.Size, 0)))
        {
            camp.ClearCursor++;
            return;
        }
        WhenLoaded(x, z, () =>
        {
            if (camp.ClearCursor != cursor || camp.ClearRadius * 2 + 1 != diameter) return;
            terrain.ClearTreesAndCoverCaves(x, z, camp.ClearRadius == 4);
            camp.ClearCursor++;
        });
    }

    private void WhenLoaded(int x, int z, Action work)
    {
        var center = new BlockPos(x * OutpostTerrain.Size, 0, z * OutpostTerrain.Size, 0);
        if (RustRaids.Loaded(api.World.BlockAccessor, center)) { work(); return; }
        long now = api.World.ElapsedMilliseconds;
        if (loadTicket != null && now < loadDeadline) return;
        var ticket = new object();
        loadTicket = ticket;
        loadDeadline = now + 30_000;
        api.WorldManager.LoadChunkColumnPriority(x, z, new ChunkLoadOptions
        {
            OnLoaded = () => api.Event.EnqueueMainThreadTask(() =>
            {
                if (loadTicket != ticket) return;
                loadTicket = null;
                if (RustRaids.Loaded(api.World.BlockAccessor, center)) work();
            }, "rustremover-outpost")
        });
    }

    private static int GarrisonRank(Camp camp) =>
        camp.Stage < 3 ? 2 : Math.Clamp(camp.Rank, 3, 4);

    private void Muster(string uid, Camp camp, double day)
    {
        var center = camp.Site.Position();
        int rank = GarrisonRank(camp);
        var prior = Actors(uid, camp.Faction).Where(actor => Order(actor).GetString("role") is "guard" or "resident" or "escort").ToArray();
        if (camp.MusterRank < rank)
        {
            int gate = camp.Stage == 2 ? 8 : 11;
            var roster = new[]
            {
                (center.AddCopy(-1,1,1-gate), "guard"), (center.AddCopy(1,1,1-gate), "guard"),
                (center.AddCopy(-2,1,1), "resident"), (center.AddCopy(2,1,1), "resident"),
                (center.AddCopy(0,1,2), "resident")
            };
            if (SpawnRoster(uid, camp, roster.Select((unit, i) =>
                (GarrisonCode(camp.Faction, rank, i, unit.Item2), unit.Item1, unit.Item2, rank)), day))
            {
                foreach (var actor in prior) actor.Die(EnumDespawnReason.Expire);
                camp.MusterRank = rank;
            }
        }
        if (camp.Stage != 3 || camp.Rank < 5 || camp.KingArrived || camp.KingDefeated) return;
        int tier = Math.Max(5, CampaignTier(uid, camp.Faction) ?? 5);
        var leaders = new List<(AssetLocation Code, BlockPos At, string Role, int Rank)>();
        if (tier != 9)
        {
            string leader = camp.Faction switch
            {
                RaidFaction.Machine => HivequeenCode.Path,
                RaidFaction.Insect => "broodmother-kuleyda",
                RaidFaction.Fungal => "shroomlord",
                _ => KingCode.Path
            };
            var code = camp.Faction switch
            {
                RaidFaction.Haunted => ArchfelkoyCode,
                RaidFaction.Temporal => TemporalLeader(tier),
                RaidFaction.Void => VoidMonarchCode,
                RaidFaction.Fungal when tier == 5 => ShroomlordCode,
                _ => new AssetLocation("rustremover", tier == 5 ? leader : $"{leader}-{tier}")
            };
            leaders.Add((code, center.UpCopy(), "king", tier));
        }
        for (int i = 0; i < (tier == 10 ? 6 : tier == 9 ? 4 : 3); i++)
        {
            var (x, z) = EscortPosts[i];
            var code = tier switch
            {
                9 => camp.Faction switch
                {
                    RaidFaction.Machine => new AssetLocation("rustremover:hivequeen-envoy"),
                    RaidFaction.Insect => new AssetLocation("rustremover:broodmother-envoy"),
                    RaidFaction.Fungal => new AssetLocation("rustremover:shroomlord-envoy"),
                    RaidFaction.Haunted => new AssetLocation("rustremover:archfelkoy-envoy"),
                    RaidFaction.Temporal => new AssetLocation("rustremover:archvalkoyev-envoy"),
                    RaidFaction.Void => new AssetLocation("rustremover:void-monarch-envoy"),
                    _ => new AssetLocation($"rustremover:envoy-{i % 2}")
                },
                10 => camp.Faction switch
                {
                    RaidFaction.Machine => new AssetLocation("rustremover:hivequeen-overlord-guard"),
                    RaidFaction.Insect => new AssetLocation("rustremover:brood-overlord-guard"),
                    RaidFaction.Fungal => new AssetLocation("rustremover:fungal-overlord-guard"),
                    RaidFaction.Haunted => new AssetLocation("rustremover:haunting-overlord-guard"),
                    RaidFaction.Temporal => new AssetLocation("rustremover:temporal-overlord-guard"),
                    RaidFaction.Void => new AssetLocation("rustremover:void-overlord-guard"),
                    _ => new AssetLocation($"rustremover:overlord-{i % 2}")
                },
                _ => CodeFor(camp.Faction, 4, i)
            };
            leaders.Add((code, center.AddCopy(x, 1, z), tier == 9 ? "envoy" : "escort", tier == 9 ? 9 : 4));
        }
        if (!SpawnRoster(uid, camp, leaders, day)) return;
        camp.KingArrived = true;
        camp.EnvoysRemaining = tier == 9 ? 4 : 0;
        camp.NextWave = day + .5;
    }

    internal static AssetLocation TemporalLeader(int tier) => new("rustremover", tier switch
    {
        6 => "archvalkoyev-life",
        7 or 10 => "archvalkoyev-time",
        _ => "archvalkoyev-light"
    });

    private void MusterSiegeUnit(string uid, Camp camp, double day)
    {
        var center = camp.Site.Position();
        bool insect = camp.Faction == RaidFaction.Insect;
        int[] rows = insect ? [7, -13, 13] : [6];
        var code = insect ? EntityLogimar.CodeId : EntityRadopo.CodeId;
        var site = rows.SelectMany(z => new[] { 0, -3, 3 }.SelectMany(x => Enumerable.Range(-2, 5)
                .OrderBy(Math.Abs).Select(y => center.AddCopy(x, 1 + y, z))))
            .FirstOrDefault(at => (insect ? EntityLogimar.Fits(api.World.BlockAccessor, at) : EntityRadopo.Fits(api.World.BlockAccessor, at)) &&
                !Actors(uid, camp.Faction).Any(actor => actor.Pos.XYZ.SquareDistanceTo(RustRaids.Center(at)) < (insect ? 9 : 4)));
        if (site == null || !SpawnRoster(uid, camp, [(code, site, "siege", 4)], day)) return;
        if (insect) camp.LogimarGeneration = camp.MusterGeneration;
        else camp.RadopoGeneration = camp.MusterGeneration;
    }

    private static readonly AssetLocation[] MachineUnits =
    [
        new("rustremover:locust-grunt"), new("rustremover:locust-sentry"), new("rustremover:locust-enforcer"),
        new("rustremover:locust-royal-guard"), new("game:bellmini-normal")
    ];

    private static readonly AssetLocation WishCode = new("retrotale:wish");
    private static readonly AssetLocation ScarabCode = new("retrotale:red-scarab");
    private static readonly AssetLocation[] InsectUnits =
    [
        new("retrotale:felmite"), new("retrotale:kuleyda"), new("retrotale:kuleyda-nihlium"),
        new("rustremover:kuleyda-broodguard")
    ];

    private static readonly AssetLocation[] FungalUnits =
    [
        new("retrotale:glirt"), new("rustremover:glirt-warden"), new("rustremover:tiollic-sentry"),
        new("rustremover:glirt-elite")
    ];

    private static readonly AssetLocation[] HauntingUnits =
    [
        new("rustremover:dark-seraph"), new("rustremover:dark-seraph-stalker"),
        new("rustremover:dark-seraph-guard"), new("rustremover:dark-seraph-escort")
    ];

    private static readonly AssetLocation[] TemporalUnits =
    [
        new("rustremover:temporal-seraph-sentry"), new("rustremover:valkoyev-trooper"),
        new("rustremover:tungster-guard"), new("rustremover:resolute-vanguard")
    ];

    private static readonly AssetLocation[] VoidUnits =
    [
        new("rustremover:thieflet-scout"), new("rustremover:void-skirmisher"),
        new("rustremover:void-sentinel"), new("rustremover:void-monarch-guard")
    ];

    private AssetLocation GarrisonCode(RaidFaction faction, int rank, int index, string role)
    {
        var sentry = faction switch
        {
            RaidFaction.Insect => ScarabCode,
            RaidFaction.Haunted => WishCode,
            _ => null
        };
        return role == "guard" && index == 0 && sentry != null && api.World.GetEntityType(sentry) != null
            ? sentry : CodeFor(faction, rank, index);
    }

    internal static AssetLocation CodeFor(RaidFaction faction, int tier, int i) => faction switch
    {
        RaidFaction.Machine => MachineUnits[tier < 4 ? tier - 1 : 3 + i % 2],
        RaidFaction.Insect => InsectUnits[Math.Clamp(tier, 1, 4) - 1],
        RaidFaction.Fungal => FungalUnits[Math.Clamp(tier, 1, 4) - 1],
        RaidFaction.Haunted => HauntingUnits[Math.Clamp(tier, 1, 4) - 1],
        RaidFaction.Temporal => TemporalUnits[Math.Clamp(tier, 1, 4) - 1],
        RaidFaction.Void => VoidUnits[Math.Clamp(tier, 1, 4) - 1],
        _ when tier >= 4 && i % 3 == 1 => RustRaids.TamerCode,
        _ when tier >= 4 && i % 3 == 2 => PriestRifts.PriestCode,
        _ => Soldiers[i % Soldiers.Length]
    };

    private static int[] PatrolRanks(int stage, int rank) => stage switch
    {
        1 => [1, 1, 1],
        2 => [1, 1, 1, 2],
        _ => rank >= 4 ? [2, 2, 2, 2, 3, 3, 4] : [2, 2, 2, 2, 3, 3]
    };

    private bool SpawnPatrol(string uid, Camp camp, double day)
    {
        var center = camp.Site.Position();
        var ranks = PatrolRanks(camp.Stage, camp.Rank);
        return SpawnRoster(uid, camp, ranks.Select((rank, i) =>
            (CodeFor(camp.Faction, rank, i), center.AddCopy(i % 3 - 1, 1, (camp.Stage == 1 ? -2 : -5) - i / 3), "patrol", rank)), day);
    }

    private bool SpawnRoster(string uid, Camp camp, IEnumerable<(AssetLocation Code, BlockPos At, string Role, int Rank)> roster, double day)
    {
        var group = new List<Entity>();
        int patrolSeed = api.World.Rand.Next();
        foreach (var unit in roster)
        {
            var position = unit.At;
            if (unit.Role == "patrol" && !RustRaids.Walkable(api.World.BlockAccessor, position, false))
                position = Enumerable.Range(-3, 7).Select(y => position.AddCopy(0, y, 0))
                    .FirstOrDefault(at => RustRaids.Walkable(api.World.BlockAccessor, at, false));
            if (position == null || !RustRaids.Walkable(api.World.BlockAccessor, position, false) ||
                api.World.GetEntityType(unit.Code) is not { } props ||
                api.World.ClassRegistry.CreateEntity(props) is not { } entity) return false;
            entity.Pos.SetPosWithDimension(RustRaids.Center(position));
            var order = new TreeAttribute();
            order.SetString("uid", uid);
            order.SetString("role", unit.Role);
            order.SetInt("faction", (int)camp.Faction);
            order.SetInt("x", position.X);
            order.SetInt("y", position.Y);
            order.SetInt("z", position.Z);
            order.SetInt("radius", (camp.Stage == 1 ? 2 : 3) * OutpostTerrain.Size);
            order.SetInt("generation", camp.MusterGeneration);
            order.SetInt("campX", camp.Site.X);
            order.SetInt("campZ", camp.Site.Z);
            order.SetInt("patrolSeed", patrolSeed);
            order.SetDouble("expires", day + 1);
            entity.Attributes.SetAttribute(OrderKey, order);
            entity.WatchedAttributes.SetInt(RustRaids.UnitTierKey, unit.Rank);
            group.Add(entity);
        }
        foreach (var entity in group)
        {
            api.World.SpawnEntity(entity);
            int rank = entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey);
            if ((entity.Code == ArchfelkoyCode || entity.Code == VoidMonarchCode || entity is EntityHighArchvalkoyev) && rank > 5 &&
                entity.GetBehavior<EntityBehaviorHealth>() is { } health)
            {
                float maximum = health.BaseMaxHealth * (float)Math.Pow(1.25, rank == 10 ? 4 : rank - 5);
                health.BaseMaxHealth = maximum;
                health.MaxHealth = maximum;
                health.Health = maximum;
                entity.WatchedAttributes.MarkPathDirty("health");
            }
            AttachDuty(entity);
        }
        return true;
    }

    internal bool CanSendWave(string uid, double day, RaidFaction faction) =>
        Camps(faction).TryGetValue(uid, out var camp) && camp.KingArrived && !camp.KingDefeated && day >= camp.NextWave;

    internal bool TrySendWave(string uid, double day, List<BlockPos> sites, BlockPos target, long until, RaidFaction faction)
    {
        if (!CanSendWave(uid, day, faction) ||
            !api.ModLoader.GetModSystem<RustRaids>().SpawnGroup(sites, target, until, 5, uid, faction)) return false;
        Camps(faction)[uid].NextWave = day + .75;
        return true;
    }

    private IEnumerable<Entity> Actors(string uid, RaidFaction faction) => api.World.LoadedEntities.Values.Where(entity =>
        entity.Alive && Order(entity) is { } order && order.GetString("uid") == uid && ActorFaction(order) == faction);

    internal static RaidFaction ActorFaction(ITreeAttribute order) => (RaidFaction)order.GetInt("faction", (int)RaidFaction.Rust);

    private static ITreeAttribute Order(Entity entity) => entity.Attributes.GetTreeAttribute(OrderKey);

    private void AttachDuty(Entity entity)
    {
        if (Order(entity) is not { } order) return;
        string uid = order.GetString("uid");
        if (!Factions.Contains(ActorFaction(order)) || !Camps(ActorFaction(order)).TryGetValue(uid, out var camp) || order.GetInt("campX") != camp.Site.X ||
            order.GetInt("campZ") != camp.Site.Z || order.GetInt("generation") != camp.MusterGeneration || (camp.KingDefeated && order.GetString("role") is not ("keeper" or "recovery")))
        {
            entity.Die(EnumDespawnReason.Expire);
            return;
        }
        if (entity is not EntityAgent agent ||
            agent.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is not { } manager ||
            manager.GetTask<AiTaskOutpostDuty>() != null || order.GetString("role") == "infantry" ||
            order.GetString("role") == "king" && entity.Code != ArchfelkoyCode && entity is not EntityHighArchvalkoyev) return;
        var task = new AiTaskOutpostDuty(agent, this, order);
        manager.AddTask(task);
        task.AfterInitialize();
    }

    internal Entity? FindLeader(string uid, RaidFaction faction) => Actors(uid, faction).FirstOrDefault(actor => Order(actor).GetString("role") == "king");

    internal bool IsPrey(Entity hunter, Entity entity, RaidFaction faction) => entity is EntityAgent { Alive: true } and not EntityPlayer &&
        ThreatSystem.GetFaction(entity.Code) != faction &&
        (DrifterHunting.IsDrifter(hunter) ? hunting.IsFood(entity) :
            hasAnimalTag && entity.Properties.Tags.Overlaps(animalTag) || Strongholds.IsLivestock(entity));

    private void OnDeath(Entity entity, DamageSource source)
    {
        if (source != null) RecordDeath(entity, (source.GetCauseEntity() as EntityPlayer)?.PlayerUID);
    }

    private void RecordDeath(Entity entity, string? killerUid)
    {
        if (Order(entity) is not { } order) return;
        string uid = order.GetString("uid");
        if (!Camps(ActorFaction(order)).TryGetValue(uid, out var camp) || order.GetInt("campX") != camp.Site.X ||
            order.GetInt("campZ") != camp.Site.Z || order.GetInt("generation") != camp.MusterGeneration) return;
        string role = order.GetString("role");
        var campaign = Campaign(camp.Faction);
        if (role == "keeper" && camp.KingDefeated && camp.KeeperArrived && killerUid == uid)
        {
            int next = 1 - campaign.GetValueOrDefault(uid, -5);
            if (next is < 6 or > 10) return;
            campaign[uid] = next;
            if (next is 7 or 9)
            {
                if (!abandoned.TryGetValue(uid, out var sites)) abandoned[uid] = sites = [];
                sites.Add(camp.Site);
                Camps(camp.Faction).Remove(uid);
            }
            else
            {
                camp.KingDefeated = false;
                camp.MusterGeneration++;
                camp.KeeperArrived = false;
                camp.KingArrived = false;
                camp.Rank = next;
                camp.MusterRank = 0;
            }
        }
        else if (!camp.KingDefeated && (role == "king" || role == "envoy" &&
                 camp.EnvoysRemaining > 0 && --camp.EnvoysRemaining == 0))
        {
            int tier = Math.Max(5, CampaignTier(uid, camp.Faction) ?? 5);
            camp.KingDefeated = true;
            camp.MusterGeneration++;
            camp.ReturnDay = tier == 10 ? 0 : NextRecovery(api.World.Calendar.TotalDays);
            campaign[uid] = -tier;
            threat.ResetFaction(uid, camp.Faction);
        }
        else
        {
            if (role == "keeper" && camp.KingDefeated)
            {
                camp.KeeperArrived = false;
                foreach (var guard in Actors(uid, camp.Faction).Where(actor => Order(actor).GetString("role") == "recovery").ToArray())
                    guard.Die(EnumDespawnReason.Expire);
            }
            return;
        }
        foreach (var actor in Actors(uid, camp.Faction).Where(actor => actor != entity).ToArray())
            actor.Die(EnumDespawnReason.Expire);
    }

    private double NextRecovery(double day) => day + api.World.Rand.Next(15, 41);

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey + ".abandoned") is { } retired)
        {
            try { abandoned = JsonSerializer.Deserialize<Dictionary<string, List<Strongholds.Site>>>(retired) ?? new(); }
            catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load abandoned outposts: {0}", error.Message); }
        }
        if (api.WorldManager.SaveGame.GetData(SaveKey + ".campaign") is { } saved)
        {
            try { progress = JsonSerializer.Deserialize<Dictionary<string, int>>(saved) ?? new(); }
            catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load campaign: {0}", error.Message); }
        }
        if (api.WorldManager.SaveGame.GetData(SaveKey + ".machine-campaign") is { } machineSaved)
        {
            try { machineProgress = JsonSerializer.Deserialize<Dictionary<string, int>>(machineSaved) ?? new(); }
            catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load Machine campaign: {0}", error.Message); }
        }
        if (api.WorldManager.SaveGame.GetData(SaveKey + ".machine") is { } machine)
        {
            try { machineCamps = JsonSerializer.Deserialize<Dictionary<string, Camp>>(machine) ?? new(); }
            catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load Machine outposts: {0}", error.Message); }
        }
        insectCamps = LoadFactionState<Camp>(".insect");
        insectProgress = LoadFactionState<int>(".insect-campaign");
        fungalCamps = LoadFactionState<Camp>(".fungal");
        fungalProgress = LoadFactionState<int>(".fungal-campaign");
        hauntingCamps = LoadFactionState<Camp>(".haunting");
        hauntingProgress = LoadFactionState<int>(".haunting-campaign");
        temporalCamps = LoadFactionState<Camp>(".temporal");
        temporalProgress = LoadFactionState<int>(".temporal-campaign");
        voidCamps = LoadFactionState<Camp>(".void");
        voidProgress = LoadFactionState<int>(".void-campaign");
        // Version 0.1.24 saved a defeated Hivequeen without a recovery date or campaign tier.
        foreach (var (uid, camp) in machineCamps)
            if (camp.KingDefeated) machineProgress.TryAdd(uid, -Math.Max(5, camp.Rank));
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } bytes) return;
        try { camps = JsonSerializer.Deserialize<Dictionary<string, Camp>>(bytes) ?? new(); }
        catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load outposts: {0}", error.Message); }
    }

    private Dictionary<string, T> LoadFactionState<T>(string suffix)
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey + suffix) is not { } bytes) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, T>>(bytes) ?? new(); }
        catch (JsonException error)
        {
            api.Logger.Warning("[rustremover] Could not load faction outpost data {0}: {1}", suffix, error.Message);
            return new();
        }
    }

    private void Save()
    {
        api.WorldManager.SaveGame.StoreData(SaveKey + ".void", JsonSerializer.SerializeToUtf8Bytes(voidCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".void-campaign", JsonSerializer.SerializeToUtf8Bytes(voidProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".temporal", JsonSerializer.SerializeToUtf8Bytes(temporalCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".temporal-campaign", JsonSerializer.SerializeToUtf8Bytes(temporalProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".haunting", JsonSerializer.SerializeToUtf8Bytes(hauntingCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".haunting-campaign", JsonSerializer.SerializeToUtf8Bytes(hauntingProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".fungal", JsonSerializer.SerializeToUtf8Bytes(fungalCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".fungal-campaign", JsonSerializer.SerializeToUtf8Bytes(fungalProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".insect", JsonSerializer.SerializeToUtf8Bytes(insectCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".insect-campaign", JsonSerializer.SerializeToUtf8Bytes(insectProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".machine-campaign", JsonSerializer.SerializeToUtf8Bytes(machineProgress));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".machine", JsonSerializer.SerializeToUtf8Bytes(machineCamps));
        api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(camps));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".abandoned", JsonSerializer.SerializeToUtf8Bytes(abandoned));
        api.WorldManager.SaveGame.StoreData(SaveKey + ".campaign", JsonSerializer.SerializeToUtf8Bytes(progress));
    }
}

internal sealed class AiTaskOutpostDuty : AiTaskBase
{
    internal const string Code = "rustremover-outpost-duty";
    private readonly RustOutposts camps;
    private readonly ITreeAttribute order;
    private Vec3d? goal;
    private bool finished;
    private long nextForage;

    internal AiTaskOutpostDuty(EntityAgent actor, RustOutposts camps, ITreeAttribute order)
        : base(actor, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        this.camps = camps;
        this.order = order;
        Id = Code;
        Priority = order.GetString("role") is "escort" or "king" ? 4 : 1.7f;
        Slot = 0;
        MinCooldownMs = 1000;
        MaxCooldownMs = 2000;
        timeout = TimeSpan.FromSeconds(30);
    }

    public override bool ShouldExecute()
    {
        if (!entity.Alive || IsOnCooldown()) return false;
        string role = order.GetString("role");
        var post = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), entity.Pos.Dimension);
        if (role == "escort" && camps.FindLeader(order.GetString("uid"), RustOutposts.ActorFaction(order)) is { } king &&
            king.Pos.Dimension == entity.Pos.Dimension)
        {
            if (entity.Pos.XYZ.SquareDistanceTo(king.Pos.XYZ) <= 5 * 5) return false;
            goal = king.Pos.XYZ.AddCopy(post.X - order.GetInt("campX"), 0,
                post.Z - order.GetInt("campZ"));
            if (!RustRaids.Walkable(world.BlockAccessor, goal.AsBlockPos, false)) goal = RustRaids.Center(post);
            return true;
        }
        if (role == "patrol")
        {
            if (world.Calendar.TotalDays >= order.GetDouble("expires"))
            {
                entity.Die(EnumDespawnReason.Expire);
                return false;
            }
            if (NearbyPrey(5) is { } animal && entity.Pos.XYZ.SquareDistanceTo(animal.Pos.XYZ) > 1.4 * 1.4)
            {
                goal = animal.Pos.XYZ;
                return true;
            }
            var blocks = world.BlockAccessor;
            int radius = order.GetInt("radius");
            // Everyone in the patrol resolves the same leg for this part of the game day.
            var random = new Random(order.GetInt("patrolSeed") ^ (int)Math.Floor(world.Calendar.TotalHours * 2));
            var camp = new BlockPos(order.GetInt("campX"), post.Y, order.GetInt("campZ"), post.dimension);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                double angle = random.NextDouble() * Math.Tau;
                int distance = random.Next(radius / 2, radius + 1);
                var site = camp.AddCopy((int)(Math.Cos(angle) * distance), 0, (int)(Math.Sin(angle) * distance));
                if (!RustRaids.Loaded(blocks, site)) continue;
                site.Y = blocks.GetTerrainMapheightAt(site) + 1;
                if (!RustRaids.Walkable(blocks, site, false)) continue;
                goal = RustRaids.Center(site);
                return true;
            }
        }
        goal = RustRaids.Center(post);
        double tether = role == "king" ? 4 : 3;
        if (entity.Pos.XYZ.SquareDistanceTo(goal) > tether * tether) return true;
        ResetCooldown();
        return false;
    }

    public override void StartExecute()
    {
        base.StartExecute();
        bool eliteGuard = entity.Code.Path.StartsWith("overlord-", StringComparison.Ordinal) ||
            entity.Code.Path is "hivequeen-overlord-guard" or "brood-overlord-guard" or "fungal-overlord-guard" or "haunting-overlord-guard" or "temporal-overlord-guard" or "void-overlord-guard";
        float speed = entity.Code == EntityLogimar.CodeId ? .023f : eliteGuard ? .0336f : .032f;
        finished = order.GetString("role") == "escort"
            ? !pathTraverser.NavigateTo_Async(goal, speed, .6f, Stop, Stop, Stop, 1800,
                creatureType: EnumAICreatureType.Humanoid)
            : !pathTraverser.NavigateTo_Async(goal, speed, 1, Stop, Stop, Stop, 1200);
    }

    private void Stop() => finished = true;

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || finished || timeoutExceeded()) return false;
        if (order.GetString("role") == "patrol" && world.ElapsedMilliseconds >= nextForage)
        {
            nextForage = world.ElapsedMilliseconds + 2500;
            Forage();
        }
        return true;
    }

    private void Forage()
    {
        var prey = NearbyPrey(1.7f);
        if (prey != null && AiTaskDrifterHunt.CanBite(entity, prey))
        {
            prey.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = entity,
                Type = EnumDamageType.SlashingAttack }, 3);
            return;
        }
        var at = entity.Pos.AsBlockPos;
        var blocks = world.BlockAccessor;
        foreach (var face in BlockFacing.HORIZONTALS)
        {
            var berry = at.AddCopy(face);
            var block = blocks.GetBlock(berry);
            if (block.Code is { Domain: "game" } berryCode && berryCode.Path.StartsWith("fruitingbush-wild-", StringComparison.Ordinal) &&
                blocks.GetBlockEntity(berry)?.GetBehavior<BEBehaviorFruitingBush>() is { } bush && bush.IsHarvestable(null, entity))
            {
                bush.SetHarvested(null, 1);
                return;
            }
            if (block.Code is not { Domain: "game" } code || !code.Path.StartsWith("berrybush-", StringComparison.Ordinal) ||
                block.Variant["state"] != "ripe") continue;
            var harvested = world.GetBlock(block.CodeWithVariant("state", "empty"));
            if (harvested != null) blocks.SetBlock(harvested.Id, berry);
            return;
        }
    }

    private Entity? NearbyPrey(float range) => world.GetEntitiesAround(entity.Pos.XYZ, range, 1.5f, other =>
        other.Pos.Dimension == entity.Pos.Dimension && camps.IsPrey(entity, other, RustOutposts.ActorFaction(order)))
        .MinBy(other => other.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ));

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
    }
}
