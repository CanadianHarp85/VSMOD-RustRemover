using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RustRaids : ModSystem
{
    private const string SaveKey = "rustremover.raid-cooldowns";
    internal const string RaidKey = "rustremover.raid";
    internal const string UnitTierKey = "rustremover.unitTier";
    internal static readonly AssetLocation TamerCode = new("rustremover:shivering-tamer");
    private static readonly AssetLocation WolfCode = new("rustremover:rustwolf");
    private const int SurfaceSearchSteps = 20;
    private static readonly AssetLocation[] Roster =
        [new("game:drifter-normal"), new("game:shiver-surface"), new("game:bowtorn-surface")];
    private static readonly AssetLocation[] Organized =
        [new("rustremover:drifter-soldier"), new("rustremover:shiver-troop"), new("rustremover:bowtorn-soldier")];
    private readonly Dictionary<string, long> retryAfter = new();
    private readonly Dictionary<string, long> patrolAfter = new();
    private Dictionary<string, double> lastRaid = new();
    private ICoreServerAPI api = null!;
    private ThreatSystem threat = null!;
    private Strongholds strongholds = null!;
    private PriestRifts priests = null!;
    private RustOutposts outposts = null!;
    private readonly Dictionary<(string Uid, RaidFaction Faction), double> lastFactionRaid = new();

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void Start(ICoreAPI core)
    {
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskRaidStronghold)))
            AiTaskRegistry.Register<AiTaskRaidStronghold>(AiTaskRaidStronghold.TaskCode);
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskRaidWolf)))
            AiTaskRegistry.Register<AiTaskRaidWolf>(AiTaskRaidWolf.TaskCode);
    }

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        threat = api.ModLoader.GetModSystem<ThreatSystem>();
        strongholds = api.ModLoader.GetModSystem<Strongholds>();
        priests = api.ModLoader.GetModSystem<PriestRifts>();
        outposts = api.ModLoader.GetModSystem<RustOutposts>();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += () =>
            api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(lastRaid));
        api.Event.OnEntityLoaded += AttachRaidTask;
        api.Event.RegisterGameTickListener(Tick, 5000);
        api.Event.PlayerDisconnect += player =>
        {
            retryAfter.Remove(player.PlayerUID);
            patrolAfter.Remove(player.PlayerUID);
        };
    }

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } bytes) return;
        try { lastRaid = JsonSerializer.Deserialize<Dictionary<string, double>>(bytes) ?? new(); }
        catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load raid cooldowns: {0}", error.Message); }
    }

    private static bool CanRaid(int tier, double day, double last) => tier >= 3 && day - last >= 1;

    private void Tick(float dt)
    {
        var world = api.World;
        long now = world.ElapsedMilliseconds;
        double day = world.Calendar.TotalDays;
        long unix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var active = world.LoadedEntities.Values.Where(entity =>
            entity.Alive && entity.Attributes.GetTreeAttribute(RaidKey) != null).ToArray();
        foreach (var entity in active)
        {
            var order = entity.Attributes.GetTreeAttribute(RaidKey);
            if (order.GetLong("until") <= unix || outposts.CampaignTier(order.GetString("target"), RustOutposts.ActorFaction(order)) == 0)
                entity.Die(EnumDespawnReason.Expire);
            else if (entity.Code == TamerCode)
                TryReleaseWolves(entity);
            else if (entity.Code == PriestRifts.PriestCode)
                priests.TrySacrifice(entity, unix);
        }
        foreach (var player in world.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            string uid = player.PlayerUID;
            if (player is not { ConnectionState: EnumClientState.Playing } ||
                player.WorldData.CurrentGameMode != EnumGameMode.Survival ||
                player.Entity is not { Alive: true, Teleporting: false } entity || entity.Pos.Dimension != 0)
                continue;
            int tier = threat.GetTier(uid, RaidFaction.Rust);
            TryPatrol(uid, entity, tier, now);
            if (retryAfter.GetValueOrDefault(uid) > now) continue;
            bool rustReady = tier >= 5 ? outposts.CanSendWave(uid, day, RaidFaction.Rust)
                : CanRaid(tier, day, lastRaid.GetValueOrDefault(uid, double.NegativeInfinity));
            var ready = RustOutposts.Factions.Where(faction => faction == RaidFaction.Rust ? rustReady : outposts.CanSendWave(uid, day, faction))
                .OrderBy(faction => lastFactionRaid.GetValueOrDefault((uid, faction), double.NegativeInfinity)).ToArray();
            if (ready.Length == 0) continue;
            if (strongholds.GetAnchor(uid)?.Site is not { Dimension: 0 } home || entity.Pos.Dimension != home.Dimension)
                continue;
            var anchor = home.Position();
            var center = Center(anchor);
            if (entity.Pos.XYZ.SquareDistanceTo(center) > 24 * 24 ||
                active.Any(raider => raider.Alive && raider.Pos.Dimension == anchor.dimension &&
                    raider.Pos.XYZ.SquareDistanceTo(center) < 36 * 36)) continue;
            retryAfter[uid] = now + 60_000;
            var group = FindGroup(anchor, entity.Pos.XYZ, world.Rand.Next(3, 6));
            var faction = ready[0];
            bool spawned = faction != RaidFaction.Rust || tier >= 5
                ? outposts.TrySendWave(uid, day, group, anchor, unix + 600_000, faction)
                : SpawnGroup(group, anchor, unix + 600_000, tier, uid);
            if (!spawned) continue;
            lastFactionRaid[(uid, faction)] = day;
            if (faction == RaidFaction.Rust) lastRaid[uid] = day;
            player.SendMessage(Vintagestory.API.Config.GlobalConstants.GeneralChatGroup,
                Vintagestory.API.Config.Lang.GetL(player.LanguageCode, faction switch
                {
                    RaidFaction.Machine => "rustremover:notice-machine-raid",
                    RaidFaction.Insect => "rustremover:notice-insect-raid",
                    RaidFaction.Fungal => "rustremover:notice-fungal-raid",
                    RaidFaction.Haunted => "rustremover:notice-haunting-raid",
                    RaidFaction.Temporal => "rustremover:notice-temporal-raid",
                    RaidFaction.Void => "rustremover:notice-void-raid",
                    _ => "rustremover:notice-rust-raid"
                }), EnumChatType.Notification);
            // Only one new raiding party per tick, even if several players share a stronghold.
            break;
        }
    }

    private void TryPatrol(string uid, EntityPlayer player, int tier, long now)
    {
        if (tier < 1 || patrolAfter.GetValueOrDefault(uid) > now) return;
        patrolAfter[uid] = now + 60_000;
        var world = api.World;
        if (world.Rand.NextDouble() >= threat.InitialSpawnMultiplier / (tier == 1 ? 6 : 4) ||
            world.GetEntitiesAround(player.Pos.XYZ, 40, 16, entity => entity.Alive &&
                entity.Pos.Dimension == player.Pos.Dimension && Organized.Contains(entity.Code)).Length != 0) return;
        int organizedCount = PatrolSize(tier, world.Rand);
        var sites = FindGroup(player.Pos.AsBlockPos, player.Pos.XYZ, organizedCount + (tier >= 2 ? 1 : 0), dark: true);
        SpawnPatrol(sites, organizedCount);
    }

    private static int PatrolSize(int tier, Random random) => tier < 1 ? 0 : tier == 1 ? 1 : random.Next(2, 6);

    private bool SpawnPatrol(List<BlockPos> sites, int organizedCount)
    {
        if (organizedCount < 1 || sites.Count < organizedCount) return false;
        int first = api.World.Rand.Next(Organized.Length);
        var group = new List<Entity>();
        for (int i = 0; i < sites.Count; i++)
        {
            bool organized = i < organizedCount;
            var entity = CreateUnit((organized ? Organized : Roster)[(first + i) % Roster.Length], sites[i]);
            if (entity == null) return false;
            if (organized) entity.WatchedAttributes.SetInt(UnitTierKey, organizedCount == 1 ? 1 : 2);
            group.Add(entity);
        }
        foreach (var entity in group) api.World.SpawnEntity(entity);
        return true;
    }

    private List<BlockPos> FindGroup(BlockPos anchor, Vec3d player, int count, bool dark = false)
    {
        var world = api.World;
        var blocks = world.BlockAccessor;
        var group = new List<BlockPos>();
        for (int attempt = 0; attempt < 24 && group.Count == 0; attempt++)
        {
            double angle = world.Rand.NextDouble() * Math.Tau;
            int distance = world.Rand.Next(16, 23);
            var center = anchor.AddCopy((int)Math.Round(Math.Cos(angle) * distance), 0, (int)Math.Round(Math.Sin(angle) * distance));
            if (!Loaded(blocks, center)) continue;
            center.Y = blocks.GetRainMapHeightAt(center) + 1;
            for (int x = -2; x <= 2 && group.Count < count; x++)
            for (int z = -2; z <= 2 && group.Count < count; z++)
            {
                var site = center.AddCopy(x, 0, z);
                if (!Loaded(blocks, site)) continue;
                site.Y = blocks.GetRainMapHeightAt(site) + 1;
                if (Math.Abs(site.Y - center.Y) > 1 || Center(site).SquareDistanceTo(player) < 12 * 12 ||
                    !HasSurfaceAccess(blocks, site) || !Clear(blocks, site.UpCopy(2), false)) continue;
                if (!dark || blocks.GetLightLevel(site, EnumLightLevelType.MaxLight) <= 7) group.Add(site);
            }
            if (group.Count < count) group.Clear();
        }
        return group;
    }

    internal bool SpawnGroup(List<BlockPos> sites, BlockPos anchor, long until, int tier, string targetUid, RaidFaction faction = RaidFaction.Rust)
    {
        if (sites.Count < 3) return false;
        var group = new List<Entity>();
        var siegeCode = faction switch
        {
            RaidFaction.Machine => EntityRadopo.CodeId,
            RaidFaction.Insect => EntityLogimar.CodeId,
            _ => null
        };
        var siegeSite = siegeCode != null && tier >= 4 ? FindSiegeSite(sites, anchor, targetUid, siegeCode) : null;
        string wave = Guid.NewGuid().ToString("N");
        bool includeMoose = faction == RaidFaction.Rust && sites.Count >= 4 && tier >= 3 && api.World.Rand.Next(8) == 0;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool includePriest = faction == RaidFaction.Rust && priests.CanSpawn(tier, now);
        for (int i = 0; i < sites.Count; i++)
        {
            int alliedTier = i < 2 ? 4 : i == 2 ? 3 : faction == RaidFaction.Insect && i == sites.Count - 1 ? 1 : 2;
            var code = i == 0 && siegeSite != null ? siegeCode! :
                faction != RaidFaction.Rust ? RustOutposts.CodeFor(faction, alliedTier, i) :
                i == 0 ? Organized[api.World.Rand.Next(Organized.Length)] :
                i == 1 && tier >= 4 ? TamerCode :
                i == 2 && includePriest ? PriestRifts.PriestCode :
                i == 3 && tier >= 3 && (!includeMoose || sites.Count >= 5 || tier >= 5) ? Infiltration.Code :
                includeMoose && i == sites.Count - 1 ? EntityRustmoose.CodeId : Roster[i % Roster.Length];
            var entity = CreateUnit(code, i == 0 && siegeSite != null ? siegeSite : sites[i]);
            if (entity == null) return false;
            entity.Attributes.SetAttribute(RaidKey, new TreeAttribute());
            var order = entity.Attributes.GetTreeAttribute(RaidKey);
            order.SetInt("x", anchor.X);
            order.SetInt("y", anchor.Y);
            order.SetInt("z", anchor.Z);
            order.SetInt("dimension", anchor.dimension);
            order.SetLong("until", until);
            order.SetString("wave", wave);
            order.SetString("target", targetUid);
            order.SetInt("threatTier", tier);
            order.SetInt("faction", (int)faction);
            if (faction != RaidFaction.Rust) entity.WatchedAttributes.SetInt(UnitTierKey, alliedTier);
            else if (i == 0)
            {
                entity.WatchedAttributes.SetInt(UnitTierKey, 1);
                order.SetBool("breakWood", api.World.Rand.Next(20) == 0);
            }
            if (code == TamerCode || code == PriestRifts.PriestCode) entity.WatchedAttributes.SetInt(UnitTierKey, 4);
            group.Add(entity);
        }
        foreach (var entity in group)
        {
            api.World.SpawnEntity(entity);
            if (entity.Code == PriestRifts.PriestCode) priests.RecordSpawn(now);
            AttachRaidTask(entity);
        }
        return true;
    }

    private BlockPos? FindSiegeSite(List<BlockPos> sites, BlockPos anchor, string targetUid, AssetLocation code)
    {
        var blocks = api.World.BlockAccessor;
        var seed = sites[0];
        var player = api.World.PlayerByUid(targetUid)?.Entity;
        bool logimar = code == EntityLogimar.CodeId;
        double separation = logimar ? 3.25 : 2.5;
        for (int radius = 0; radius <= (logimar ? 6 : 4); radius++)
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var candidate = seed.AddCopy(x, 0, z);
            if (!Loaded(blocks, candidate)) continue;
            candidate.Y = blocks.GetRainMapHeightAt(candidate) + 1;
            if (Math.Abs(candidate.Y - seed.Y) > 2 ||
                !(logimar ? EntityLogimar.Fits(blocks, candidate) : EntityRadopo.Fits(blocks, candidate))) continue;
            var position = Center(candidate);
            if (position.SquareDistanceTo(Center(anchor)) < 12 * 12 ||
                player != null && position.SquareDistanceTo(player.Pos.XYZ) < 12 * 12 ||
                sites.Skip(1).Any(site => position.HorizontalSquareDistanceTo(site.X + .5, site.Z + .5) < separation * separation)) continue;
            return candidate;
        }
        return null;
    }

    private void TryReleaseWolves(Entity tamer)
    {
        var order = tamer.Attributes.GetTreeAttribute(RaidKey);
        if (api.World.PlayerByUid(order.GetString("target")) is not IServerPlayer { ConnectionState: EnumClientState.Playing } player ||
            player.WorldData.CurrentGameMode != EnumGameMode.Survival ||
            player.Entity is not { Alive: true, Teleporting: false } victim || victim.Pos.Dimension != tamer.Pos.Dimension)
            return;
        ReleaseWolves(tamer, victim, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    private bool ReleaseWolves(Entity tamer, Entity victim, long unix)
    {
        if (tamer.Code != TamerCode || !tamer.Alive || !victim.Alive || victim.Pos.Dimension != tamer.Pos.Dimension ||
            tamer.Attributes.GetTreeAttribute(RaidKey) is not { } order ||
            order.GetLong("until") <= unix || order.GetBool("released") ||
            order.GetInt("dimension") != tamer.Pos.Dimension) return false;
        var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), tamer.Pos.Dimension);
        var blocks = api.World.BlockAccessor;
        if (tamer.Pos.XYZ.SquareDistanceTo(Center(anchor)) > 16 || !Loaded(blocks, anchor)) return false;
        var registry = api.ModLoader.GetModSystem<RoomRegistry>();
        var room = registry?.GetRoomForPosition(anchor.UpCopy());
        if (room is { ExitCount: 0, AnyChunkUnloaded: 0 } && !room.Contains(tamer.Pos.AsBlockPos)) return false;

        var center = tamer.Pos.AsBlockPos;
        var wolves = new List<Entity>();
        for (int radius = 1; radius <= 2 && wolves.Count < 4; radius++)
        for (int x = -radius; x <= radius && wolves.Count < 4; x++)
        for (int z = -radius; z <= radius && wolves.Count < 4; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var site = center.AddCopy(x, 0, z);
            if ((room is { ExitCount: 0, AnyChunkUnloaded: 0 } && !room.Contains(site)) ||
                !Walkable(blocks, site, false) || CreateUnit(WolfCode, site) is not { } wolf) continue;
            var wolfOrder = (ITreeAttribute)order.Clone();
            wolfOrder.SetBool("wolf", true);
            wolf.Attributes.SetAttribute(RaidKey, wolfOrder);
            wolves.Add(wolf);
        }
        if (wolves.Count != 4) return false;
        order.SetBool("released", true);
        foreach (var wolf in wolves)
        {
            api.World.SpawnEntity(wolf);
            TargetWolf(wolf, victim);
        }
        return true;
    }

    private static void TargetWolf(Entity wolf, Entity victim)
    {
        if (wolf is not EntityAgent agent || wolf.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is not { } manager ||
            manager.GetTask<AiTaskRaidWolf>() != null) return;
        var chase = new AiTaskRaidWolf(agent, victim);
        manager.AddTask(chase);
        chase.AfterInitialize();
        manager.ExecuteTask(chase, chase.Slot);
    }

    private Entity? CreateUnit(AssetLocation code, BlockPos site)
    {
        var type = api.World.GetEntityType(code);
        var entity = type == null ? null : api.World.ClassRegistry.CreateEntity(type);
        entity?.Pos.SetPosWithDimension(Center(site));
        return entity;
    }

    private void AttachRaidTask(Entity entity)
    {
        if (entity is not EntityAgent { Alive: true } agent ||
            agent.Attributes.GetTreeAttribute(RaidKey) is not { } order) return;
        if (order.GetLong("until") <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            api.Event.EnqueueMainThreadTask(() => { if (agent.Alive) agent.Die(EnumDespawnReason.Expire); }, "rustremover-expire-raid");
            return;
        }
        if (order.GetBool("wolf"))
        {
            if (api.World.PlayerByUid(order.GetString("target"))?.Entity is { Alive: true } player &&
                player.Pos.Dimension == agent.Pos.Dimension) TargetWolf(agent, player);
            return;
        }
        var manager = agent.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (manager == null || manager.AllTasks.Any(task => task is AiTaskRaidStronghold)) return;
        var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), order.GetInt("dimension"));
        var task = new AiTaskRaidStronghold(agent, anchor);
        manager.AddTask(task);
        task.AfterInitialize();
    }

    internal static Vec3d Center(BlockPos pos) => new(pos.X + .5, pos.InternalY, pos.Z + .5);

    internal static bool Loaded(IBlockAccessor blocks, BlockPos pos) =>
        pos.Y >= 0 && pos.Y < blocks.MapSizeY && blocks.IsValidPos(pos) && blocks.GetChunkAtBlockPos(pos) != null;

    private static bool Clear(IBlockAccessor blocks, BlockPos pos, bool allowDoor)
    {
        if (!Loaded(blocks, pos) || blocks.GetBlock(pos, BlockLayersAccess.Fluid).Id != 0) return false;
        var solid = blocks.GetBlock(pos, BlockLayersAccess.Solid);
        return (allowDoor && Strongholds.PointOfInterest(solid) == "door") ||
            solid.GetCollisionBoxes(blocks, pos) is not { Length: > 0 };
    }

    internal static bool Walkable(IBlockAccessor blocks, BlockPos feet, bool allowDoor)
    {
        var floor = feet.DownCopy();
        return Clear(blocks, feet, allowDoor) && Clear(blocks, feet.UpCopy(), allowDoor) &&
            Loaded(blocks, floor) && blocks.GetBlock(floor, BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index];
    }

    private static bool HasSurfaceAccess(IBlockAccessor blocks, BlockPos site)
    {
        if (!Walkable(blocks, site, false)) return false;
        var queue = new Queue<(BlockPos Pos, int Steps)>();
        var seen = new HashSet<BlockPos> { site };
        queue.Enqueue((site, 0));
        while (queue.TryDequeue(out var node))
        {
            var (pos, steps) = node;
            if (pos.Y > blocks.GetRainMapHeightAt(pos)) return true;
            if (steps >= SurfaceSearchSteps) continue;
            foreach (var face in BlockFacing.HORIZONTALS)
            for (int y = -1; y <= 1; y++)
            {
                var next = pos.AddCopy(face).Add(0, y, 0);
                if (seen.Contains(next) || (y > 0 && !Clear(blocks, pos.UpCopy(2), true)) ||
                    (y < 0 && !Clear(blocks, next.UpCopy(2), true)) || !Walkable(blocks, next, true)) continue;
                seen.Add(next);
                queue.Enqueue((next, steps + 1));
            }
        }
        return false;
    }
}

internal sealed class AiTaskRaidWolf : AiTaskBase
{
    internal const string TaskCode = "rustremover-raid-wolf";
    public Entity Target { get; }
    private Vec3d? destination;
    private bool finished;

    internal AiTaskRaidWolf(EntityAgent wolf, Entity target)
        : base(wolf, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        Target = target;
        Id = TaskCode;
        Priority = 2.2f;
        Slot = 0;
        MinCooldownMs = 300;
        MaxCooldownMs = 600;
        timeout = TimeSpan.FromSeconds(12);
        animMeta = new AnimationMetaData { Code = "Run", Animation = "Run" }.Init();
    }

    public override bool ShouldExecute() => !IsOnCooldown() && CanChase();

    private bool CanChase() => entity.Alive && Target is { Alive: true, Teleporting: false } &&
        entity.Pos.Dimension == Target.Pos.Dimension && entity.Pos.XYZ.SquareDistanceTo(Target.Pos.XYZ) > 2.25;

    public override void StartExecute()
    {
        base.StartExecute();
        Navigate();
    }

    private void Navigate()
    {
        destination = Target.Pos.XYZ;
        finished = !pathTraverser.NavigateTo_Async(destination, .045f, 1.35f, Stop, Stop, Stop);
    }

    private void Stop() => finished = true;

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || finished || timeoutExceeded() || !CanChase()) return false;
        if (destination!.SquareDistanceTo(Target.Pos.XYZ) > 4) Navigate();
        return !finished;
    }

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
    }
}

internal sealed class AiTaskRaidStronghold : AiTaskBase
{
    internal const string TaskCode = "rustremover-raid-stronghold";
    private readonly BlockPos anchor;
    private Vec3d? goal;
    private bool finished;

    internal AiTaskRaidStronghold(EntityAgent agent, BlockPos anchor)
        : base(agent, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        this.anchor = anchor;
        Id = TaskCode;
        Priority = 1.4f;
        Slot = 0;
        MinCooldownMs = 5000;
        MaxCooldownMs = 8000;
        timeout = TimeSpan.FromSeconds(35);
    }

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !entity.Alive || entity.Pos.Dimension != anchor.dimension) return false;
        goal = FindGoal();
        if (goal != null && entity.Pos.XYZ.SquareDistanceTo(goal) > 2.25) return true;
        ResetCooldown();
        return false;
    }

    private Vec3d? FindGoal()
    {
        var blocks = world.BlockAccessor;
        if (entity.Code == RustRaids.TamerCode || entity.Code == PriestRifts.PriestCode) return FindEntrance(blocks);
        Vec3d? best = null;
        double bestDistance = double.MaxValue;
        for (int x = -7; x <= 7; x++)
        for (int z = -7; z <= 7; z++)
        for (int y = -2; y <= 2; y++)
        {
            var site = anchor.AddCopy(x, y, z);
            if (!RustRaids.Loaded(blocks, site) || Strongholds.PointOfInterest(blocks.GetBlock(site)) == null) continue;
            foreach (var face in BlockFacing.HORIZONTALS)
            {
                var feet = site.AddCopy(face);
                if (!RustRaids.Walkable(blocks, feet, false)) continue;
                var position = RustRaids.Center(feet);
                double distance = entity.Pos.XYZ.SquareDistanceTo(position);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = position;
            }
        }
        foreach (var animal in world.GetEntitiesAround(RustRaids.Center(anchor), 7, 3,
            candidate => candidate.Pos.Dimension == anchor.dimension && Strongholds.IsLivestock(candidate)))
        {
            double distance = entity.Pos.XYZ.SquareDistanceTo(animal.Pos.XYZ);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = animal.Pos.XYZ;
        }
        if (best != null) return best;
        return FindEntrance(blocks);
    }

    private Vec3d? FindEntrance(IBlockAccessor blocks)
    {
        var entrance = anchor.Copy();
        for (int y = 1; y >= -2; y--)
        {
            entrance.Y = anchor.Y + y;
            if (RustRaids.Walkable(blocks, entrance, false)) return RustRaids.Center(entrance);
        }
        return null;
    }

    public override void StartExecute()
    {
        base.StartExecute();
        float speed = entity.Code == EntityRadopo.CodeId ? .016f : entity.Code == EntityLogimar.CodeId ? .023f : .031f;
        finished = !pathTraverser.NavigateTo_Async(goal, speed, 1.2f, Stop, Stop, Stop);
    }

    private void Stop() => finished = true;

    public override bool ContinueExecute(float dt) =>
        base.ContinueExecute(dt) && !finished && entity.Pos.Dimension == anchor.dimension && !timeoutExceeded();

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
    }
}
