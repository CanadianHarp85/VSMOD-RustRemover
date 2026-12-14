using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Essentials;
using Vintagestory.GameContent;
using HarmonyLib;

namespace RustRemover;

public sealed class Infiltration : ModSystem
{
    internal static readonly AssetLocation Code = new("rustremover:drifter-infiltrator");
    private static readonly AssetLocation Camouflage = new("rustremover:camoscrap");
    private static readonly AssetLocation Bomb = new("game:bomb-stone");
    private static readonly Action<BlockEntityBomb, IPlayer?>? IgniteBomb =
        AccessTools.Method(typeof(BlockEntityBomb), "OnIgnite", [typeof(IPlayer)])
            ?.CreateDelegate<Action<BlockEntityBomb, IPlayer?>>();
    private static readonly Cuboidf EscortBox = new(-.35f, 0, -.35f, .35f, 2.32f, .35f);
    private ICoreServerAPI api = null!;
    private AStar path = null!;
    private RoomRegistry? rooms;
    private readonly Dictionary<long, Mission> missions = new();
    private readonly HashSet<long> finished = new();

    private enum Stage { Approach, Dig, Return, Recruit, Lead, Escort, BombApproach, Fuse }
    private sealed record Tunnel(BlockPos Outside, BlockPos[] Steps);
    private sealed class Mission(Tunnel tunnel, long deadline)
    {
        public Tunnel Tunnel { get; } = tunnel;
        public long Deadline { get; } = deadline;
        public Stage Phase;
        public int Index;
        public EntityAgent? Recruit;
        public List<EntityAgent> Followers { get; } = [];
    }

    internal RaidIntent? TestIntent(long id, RaidIntent? movement)
    {
        if (!missions.TryGetValue(id, out var mission)) return null;
        return mission.Phase switch
        {
            Stage.Dig when mission.Index < mission.Tunnel.Steps.Length =>
                new("digging tunnel", movement?.Moving == true, Block: mission.Tunnel.Steps[mission.Index]),
            Stage.Recruit => new("recruiting an ally", movement?.Moving == true, Target: mission.Recruit),
            Stage.Fuse => new("waiting for bomb fuse", Block: mission.Tunnel.Outside),
            _ => null
        };
    }

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void Start(ICoreAPI core)
    {
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskInfiltrationMove)))
            AiTaskRegistry.Register<AiTaskInfiltrationMove>(AiTaskInfiltrationMove.Code);
    }

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        path = new AStar(server);
        rooms = api.ModLoader.GetModSystem<RoomRegistry>();
        api.Event.RegisterGameTickListener(Tick, 700);
        api.Event.OnEntityDespawn += (entity, _) =>
        {
            if (missions.Remove(entity.EntityId, out var mission)) Release(mission);
            finished.Remove(entity.EntityId);
        };
    }

    private void Tick(float dt)
    {
        long now = api.World.ElapsedMilliseconds;
        long unix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var drifter in api.World.LoadedEntities.Values.OfType<EntityAgent>()
            .Where(entity => entity.Code == Code).ToArray())
        {
            var order = drifter.Attributes.GetTreeAttribute(RustRaids.RaidKey);
            if (!drifter.Alive || order == null || order.GetLong("until") <= unix)
            {
                if (missions.Remove(drifter.EntityId, out var ended)) Release(ended);
                continue;
            }
            if (finished.Contains(drifter.EntityId)) continue;
            if (missions.TryGetValue(drifter.EntityId, out var existing))
            {
                if (existing.Phase == Stage.Fuse) continue;
                if (now <= existing.Deadline && Advance(drifter, existing)) continue;
                MoveTask(drifter)?.SetGoal(null);
                Release(existing);
                missions.Remove(drifter.EntityId);
                finished.Add(drifter.EntityId);
                continue;
            }
            var start = drifter.Pos.AsBlockPos;
            var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), order.GetInt("dimension"));
            if (start.dimension != anchor.dimension || start.DistanceSqTo(anchor.X, anchor.Y, anchor.Z) > 16 * 16) continue;
            bool bomber = order.GetInt("threatTier") >= 5;
            foreach (var face in BlockFacing.HORIZONTALS.OrderByDescending(face =>
                (anchor.X - start.X) * face.Normali.X + (anchor.Z - start.Z) * face.Normali.Z))
            {
                // The normal raid task can fail to route to a sealed room before it reaches the wall.
                var staging = start.Copy();
                for (int step = 0; step < 8 && TallWalkable(staging.AddCopy(face)); step++) staging.Add(face);
                var exit = FindGap(staging, face);
                if (exit == null) continue;
                if (bomber)
                {
                    missions[drifter.EntityId] = new Mission(new Tunnel(staging, []), now + 30_000)
                        { Phase = Stage.BombApproach };
                    break;
                }
                var tunnel = FindTunnel(staging, exit, face);
                if (tunnel == null) continue;
                missions[drifter.EntityId] = new Mission(tunnel, now + 120_000);
                break;
            }
        }
    }

    private BlockPos? FindGap(BlockPos start, BlockFacing face)
    {
        var blocks = api.World.BlockAccessor;
        var barrier = start.AddCopy(face);
        if (!RustRaids.Loaded(blocks, barrier) || TallWalkable(barrier) ||
            !Enumerable.Range(0, 3).Any(y =>
                blocks.GetBlock(barrier.UpCopy(y), BlockLayersAccess.Solid).CollisionBoxes is { Length: > 0 })) return null;
        for (int distance = 2; distance <= 9; distance++)
        {
            var exit = start.AddCopy(face.Normali.X * distance, 0, face.Normali.Z * distance);
            if (!RustRaids.Loaded(blocks, exit)) return null;
            if (!TallWalkable(exit)) continue;
            bool room = rooms?.GetRoomForPosition(exit) is { ExitCount: 0, AnyChunkUnloaded: 0 };
            if (!room && !TallWalkable(exit.AddCopy(face))) return null;
            return path.FindPath(start, exit, 2, 1.05f, EscortBox, 180, 0, EnumAICreatureType.Humanoid) == null
                ? exit : null;
        }
        return null;
    }

    private Tunnel? FindTunnel(BlockPos start, BlockPos exit, BlockFacing face)
    {
        int length = Math.Abs(start.X - exit.X) + Math.Abs(start.Z - exit.Z);
        BlockPos Offset(int forward, int down = 0) =>
            start.AddCopy(face.Normali.X * forward, -down, face.Normali.Z * forward);
        var straight = Enumerable.Range(1, length).Select(i => Offset(i)).ToArray();
        if (straight.All(CanExcavate)) return new Tunnel(start, straight);
        const int depth = 3;
        var outside = Offset(-depth - 1);
        if (!TallWalkable(outside)) return null;
        var lane = Enumerable.Range(1, depth).Select(step => Offset(-depth - 1 + step, step))
            .Concat(Enumerable.Range(0, length).Select(step => Offset(step, depth)))
            .Concat(Enumerable.Range(0, depth).Select(step => Offset(length + step, depth - step - 1))).ToArray();
        return lane.All(CanExcavate) && TallWalkable(lane[^1]) ? new Tunnel(outside, lane) : null;
    }

    private static bool IsDiggable(Block block) =>
        block.BlockMaterial == EnumBlockMaterial.Soil && block.Code is { } code &&
        !code.Path.Contains("farmland", StringComparison.OrdinalIgnoreCase) &&
        !block.GetType().Name.Contains("Farmland", StringComparison.OrdinalIgnoreCase);

    private bool CanExcavate(BlockPos feet)
    {
        var blocks = api.World.BlockAccessor;
        var floor = feet.DownCopy();
        if (!RustRaids.Loaded(blocks, floor) || !blocks.GetBlock(floor, BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index])
            return false;
        for (int y = 0; y < 3; y++)
        {
            var at = feet.UpCopy(y);
            if (!RustRaids.Loaded(blocks, at) || blocks.GetBlock(at, BlockLayersAccess.Fluid).Id != 0) return false;
            var block = blocks.GetBlock(at, BlockLayersAccess.Solid);
            if (block.Id != 0 && !IsDiggable(block)) return false;
        }
        return true;
    }

    private bool TallWalkable(BlockPos feet)
    {
        var blocks = api.World.BlockAccessor;
        var head = feet.UpCopy(2);
        return RustRaids.Walkable(blocks, feet, false) && RustRaids.Loaded(blocks, head) &&
            blocks.GetBlock(head, BlockLayersAccess.Solid).Id == 0 && blocks.GetBlock(head, BlockLayersAccess.Fluid).Id == 0;
    }

    private static bool Arrived(Entity entity, BlockPos site) =>
        entity.Pos.XYZ.SquareDistanceTo(RustRaids.Center(site)) < .75 * .75;

    private bool Advance(EntityAgent drifter, Mission mission)
    {
        var tunnel = mission.Tunnel;
        var blocks = api.World.BlockAccessor;
        switch (mission.Phase)
        {
            case Stage.BombApproach:
                if (!Move(drifter, tunnel.Outside)) return true;
                if (!TryLightBomb(drifter, tunnel.Outside)) return false;
                mission.Phase = Stage.Fuse;
                return true;
            case Stage.Approach:
                if (!Move(drifter, tunnel.Outside)) return true;
                mission.Phase = Stage.Dig;
                return true;
            case Stage.Dig:
                var cell = tunnel.Steps[mission.Index];
                if (!CanExcavate(cell)) return false;
                for (int y = 0; y < 3; y++)
                {
                    var at = cell.UpCopy(y);
                    if (IsDiggable(blocks.GetBlock(at, BlockLayersAccess.Solid))) RaidTestHistory.BreakBlock(drifter, blocks, at);
                }
                if (!Move(drifter, cell, direct: true)) return true;
                if (++mission.Index < tunnel.Steps.Length) return true;
                mission.Index -= 2;
                mission.Phase = Stage.Return;
                return true;
            case Stage.Return:
                if (mission.Index >= 0)
                {
                    if (Move(drifter, tunnel.Steps[mission.Index], direct: true)) mission.Index--;
                    return true;
                }
                if (!Move(drifter, tunnel.Outside, direct: true)) return true;
                if (!SealEntrance(tunnel.Steps[0])) return false;
                mission.Recruit = NearbyRust(drifter, 25).MinBy(ally => ally.Pos.XYZ.SquareDistanceTo(drifter.Pos.XYZ));
                mission.Phase = Stage.Recruit;
                return mission.Recruit != null;
            case Stage.Recruit:
                if (mission.Recruit is not { Alive: true } recruit || recruit.Pos.Dimension != drifter.Pos.Dimension) return false;
                if (drifter.Pos.XYZ.SquareDistanceTo(recruit.Pos.XYZ) > 2.5 * 2.5)
                {
                    Move(drifter, recruit.Pos.AsBlockPos);
                    return true;
                }
                mission.Followers.AddRange(NearbyRust(drifter, 3).Take(3));
                mission.Phase = Stage.Lead;
                return mission.Followers.Count > 0;
            case Stage.Lead:
                foreach (var ally in mission.Followers.Where(ally => ally.Alive))
                    Move(ally, drifter.Pos.AsBlockPos);
                if (!Move(drifter, tunnel.Outside)) return true;
                if (mission.Followers.Any(ally => ally.Alive && ally.Pos.XYZ.SquareDistanceTo(drifter.Pos.XYZ) > 3 * 3))
                    return true;
                if (!TallWalkable(tunnel.Steps[1]) || !IsGate(tunnel.Steps[0])) return false;
                CrossGate(drifter, tunnel.Steps[1]);
                foreach (var ally in mission.Followers.Where(ally => ally.Alive)) CrossGate(ally, tunnel.Steps[1]);
                mission.Index = 2;
                mission.Phase = Stage.Escort;
                return true;
            case Stage.Escort:
                if (mission.Index >= tunnel.Steps.Length) return false;
                var waypoint = tunnel.Steps[mission.Index];
                foreach (var ally in mission.Followers.Where(ally => ally.Alive)) Move(ally, waypoint, direct: true);
                if (Move(drifter, waypoint, direct: true) && mission.Followers.All(ally => !ally.Alive ||
                    ally.Pos.XYZ.SquareDistanceTo(RustRaids.Center(waypoint)) < 1.4 * 1.4)) mission.Index++;
                return true;
            default:
                return false;
        }
    }

    private IEnumerable<EntityAgent> NearbyRust(EntityAgent drifter, float range) =>
        api.World.GetEntitiesAround(drifter.Pos.XYZ, range, 4, entity =>
            entity.Alive && entity.Pos.Dimension == drifter.Pos.Dimension && entity.Code != Code &&
            ThreatSystem.GetFaction(entity.Code) == RaidFaction.Rust && entity.GetBehavior<EntityBehaviorTaskAI>() != null)
            .OfType<EntityAgent>();

    private bool SealEntrance(BlockPos at)
    {
        var blocks = api.World.BlockAccessor;
        var scrap = api.World.GetBlock(Camouflage);
        if (scrap == null || Enumerable.Range(0, 3).Any(y => blocks.GetBlock(at.UpCopy(y)).Id != 0)) return false;
        for (int y = 0; y < 3; y++) blocks.SetBlock(scrap.Id, at.UpCopy(y));
        return true;
    }

    private bool IsGate(BlockPos at) => api.World.BlockAccessor.GetBlock(at).Code == Camouflage;

    private static void CrossGate(EntityAgent actor, BlockPos inside)
    {
        MoveTask(actor)?.SetGoal(null);
        actor.TeleportToDouble(inside.X + .5, inside.Y, inside.Z + .5);
    }

    private bool TryLightBomb(EntityAgent drifter, BlockPos at)
    {
        var blocks = api.World.BlockAccessor;
        var bomb = api.World.GetBlock(Bomb);
        if (bomb == null || IgniteBomb == null || !RustRaids.Walkable(blocks, at, false) || blocks.GetBlock(at).Id != 0)
            return false;
        blocks.SetBlock(bomb.Id, at);
        if (blocks.GetBlockEntity(at) is not BlockEntityBomb fuse)
        {
            blocks.SetBlock(0, at);
            return false;
        }
        IgniteBomb(fuse, null);
        if (!fuse.IsLit)
        {
            blocks.SetBlock(0, at);
            return false;
        }
        RaidTestBombs.Track(fuse, drifter);
        var task = MoveTask(drifter);
        task?.Hold();
        api.Event.RegisterCallback(_ =>
        {
            if (drifter.Alive && blocks.GetBlockEntity(at) == fuse && fuse.IsLit && fuse.HasPermissionToUse())
                drifter.Die(EnumDespawnReason.Death);
            else
            {
                task?.SetGoal(null);
                missions.Remove(drifter.EntityId);
                finished.Add(drifter.EntityId);
            }
        }, Math.Max(1, (int)(fuse.FuseTimeSeconds * 1000) - 50));
        return true;
    }

    private static bool Move(EntityAgent actor, BlockPos site, bool direct = false)
    {
        if (Arrived(actor, site)) return true;
        MoveTask(actor)?.SetGoal(site, direct);
        return false;
    }

    private static AiTaskInfiltrationMove? MoveTask(EntityAgent actor)
    {
        var manager = actor.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager;
        if (manager == null) return null;
        if (manager.GetTask<AiTaskInfiltrationMove>() is { } existing) return existing;
        var task = new AiTaskInfiltrationMove(actor);
        manager.AddTask(task);
        task.AfterInitialize();
        return task;
    }

    private static void Release(Mission mission)
    {
        foreach (var ally in mission.Followers) MoveTask(ally)?.SetGoal(null);
    }
}

internal sealed class AiTaskInfiltrationMove : AiTaskBase
{
    internal const string Code = "rustremover-infiltration-move";
    private BlockPos? goal, active;
    private bool direct, hold, stopped;

    internal RaidIntent Intent => new(hold ? "holding position" : "infiltrating", !hold && !stopped, Waypoint: goal);

    internal AiTaskInfiltrationMove(EntityAgent actor) : base(actor, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        Id = Code;
        Priority = 5;
        Slot = 0;
    }

    internal void SetGoal(BlockPos? next, bool walkStraight = false)
    {
        goal = next;
        direct = walkStraight;
        hold = false;
    }

    internal void Hold()
    {
        goal = null;
        hold = true;
    }

    public override bool ShouldExecute() => entity.Alive && (hold || goal != null);

    public override void StartExecute()
    {
        base.StartExecute();
        Navigate();
    }

    private void Navigate()
    {
        active = goal;
        stopped = false;
        pathTraverser.Stop();
        if (hold || active == null) return;
        var vector = RustRaids.Center(active);
        stopped = direct
            ? !pathTraverser.WalkTowards(vector, .032f, .28f, Stop, Stop, EnumAICreatureType.Humanoid)
            : !pathTraverser.NavigateTo_Async(vector, .032f, .5f, Stop, Stop, Stop);
    }

    private void Stop() => stopped = true;

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || !entity.Alive) return false;
        if (!Equals(active, goal)) Navigate();
        return hold || (goal != null && !stopped);
    }

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
    }
}
