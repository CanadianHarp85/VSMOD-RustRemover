using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace RustRemover;

internal sealed class AiTaskRaidStronghold : AiTaskBase
{
    internal const string TaskCode = "rustremover-raid-stronghold";
    private const int SearchRadius = 16;
    private const float ArrivalDistance = .65f;
    private readonly BlockPos anchor;
    private readonly ITreeAttribute order;
    private readonly string uid;
    private readonly PlayerRegions regions;
    private readonly RaidWaves waves;
    private readonly DrifterHunting hunting;
    private readonly Dictionary<BlockPos, long> failedApproaches = new();
    private Objective? objective;
    private bool arrived;
    private bool failed;
    private long nextBite;
    private long resumeAfterKill;
    private long waitUntil;
    private long rejectedAt;
    private BlockPos? rejectedApproach;

    private sealed record Objective(BlockPos Feet, BlockPos? Target = null, int BlockId = 0,
        Entity? Livestock = null, EntityPlayer? Defender = null, BlockPos? SharedBlock = null);

    internal RaidIntent Intent => new(arrived ? "at objective" : "approaching", !arrived && !failed,
        Block: objective?.Target, Target: objective?.Defender ?? objective?.Livestock, Waypoint: objective?.Feet);

    internal BlockPos? RecentPathFailure =>
        world.ElapsedMilliseconds - rejectedAt < 10_000 ? rejectedApproach : null;

    internal bool HoldingAfterKill => world.ElapsedMilliseconds < resumeAfterKill;

    internal AiTaskRaidStronghold(EntityAgent agent, BlockPos anchor, ITreeAttribute order)
        : base(agent, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        this.anchor = anchor;
        this.order = order;
        uid = order.GetString("target");
        regions = agent.World.Api.ModLoader.GetModSystem<PlayerRegions>();
        waves = agent.World.Api.ModLoader.GetModSystem<RaidWaves>();
        hunting = agent.World.Api.ModLoader.GetModSystem<DrifterHunting>();
        Id = TaskCode;
        // Keep the route ahead of ordinary pursuit while leaving combat and siege tasks above it.
        Priority = 1.75f;
        Slot = 0;
        MinCooldownMs = 900;
        MaxCooldownMs = 1500;
        timeout = TimeSpan.FromSeconds(35);
    }

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !RaidActive() || world.ElapsedMilliseconds < resumeAfterKill) return false;
        foreach (var feet in failedApproaches.Where(pair => pair.Value <= world.ElapsedMilliseconds).Select(pair => pair.Key).ToArray())
            failedApproaches.Remove(feet);

        objective = FindObjective();
        if (objective != null) return true;
        ResetCooldown();
        return false;
    }

    private bool RaidActive() => entity.Alive && entity.Pos.Dimension == anchor.dimension &&
        order.GetLong("until") > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private Objective? FindObjective()
    {
        var blocks = world.BlockAccessor;
        var origin = entity.Pos.XYZ;
        bool tamer = entity.Code == RustRaids.TamerCode;
        if (tamer || entity.Code == PriestRifts.PriestCode) return FindEntrance(blocks, tamer);
        bool siege = entity.Code == EntityRadopo.CodeId || entity.Code == EntityLogimar.CodeId;
        var target = waves.PrimaryBlock(order);
        var defender = target == null ? waves.Defender(uid, anchor) : null;
        var destination = target ?? defender?.Pos.AsBlockPos ?? anchor;
        if (!siege && waves.RallyAlly(entity, destination) is { } ally &&
            FindStance(blocks, ally.Pos.AsBlockPos, 1, 2) is { } regroup)
            return new Objective(regroup, SharedBlock: target);

        if (target != null)
        {
            var block = blocks.GetBlock(target, BlockLayersAccess.Solid);
            bool canStrike = RaidSabotage.CanSabotage(entity) && RaidSabotage.CanBreak(entity, order, block);
            if (canStrike && RaidSabotage.CanReach(world, origin, target))
                return new Objective(entity.Pos.AsBlockPos, target, block.Id);
            var feet = canStrike ? FindStance(blocks, target, 1, 2, target) : FindStance(blocks, target, 2, 4);
            if (feet != null)
            {
                if (canStrike) return new Objective(feet, target, block.Id);
                return origin.SquareDistanceTo(RustRaids.Center(feet)) > 1 ? new Objective(feet, SharedBlock: target) : null;
            }
            if (canStrike) waves.RejectApproach(entity, target);
            return FindEntrance(blocks, false);
        }
        if (defender != null)
        {
            if (origin.SquareDistanceTo(defender.Pos.XYZ) <= 2.25) return null;
            var feet = FindStance(blocks, defender.Pos.AsBlockPos, 1, 3);
            if (feet != null && origin.SquareDistanceTo(RustRaids.Center(feet)) > .42)
                return new Objective(feet, Defender: defender);
            return FindEntrance(blocks, false);
        }
        if (RaidSabotage.CanSabotage(entity))
        {
            bool drifter = DrifterHunting.IsDrifter(entity);
            var animal = world.GetEntitiesAround(RustRaids.Center(anchor), SearchRadius, 6,
                    candidate => candidate.Alive && (drifter ? hunting.IsFood(candidate) : Strongholds.IsLivestock(candidate)) &&
                        regions.IsRaidTarget(uid, anchor, candidate.Pos.AsBlockPos))
                .Where(candidate => CanBite(candidate) || Available(blocks, candidate.Pos.AsBlockPos))
                .MinBy(candidate => origin.SquareDistanceTo(candidate.Pos.XYZ));
            if (animal != null) return new Objective(animal.Pos.AsBlockPos, Livestock: animal);
        }
        return FindEntrance(blocks, false);
    }

    private BlockPos? FindStance(IBlockAccessor blocks, BlockPos center, int minimum, int maximum, BlockPos? strike = null)
    {
        var origin = entity.Pos.XYZ;
        var preferred = BlockFacing.HORIZONTALS[(int)(unchecked((ulong)entity.EntityId) % 4)];
        BlockPos? best = null;
        double shortest = double.PositiveInfinity;
        foreach (var face in BlockFacing.HORIZONTALS)
        for (int offset = minimum; offset <= maximum; offset++)
        for (int dy = -2; dy <= 1; dy++)
        {
            var feet = center.AddCopy(face.Normali.X * offset, dy, face.Normali.Z * offset);
            var position = RustRaids.Center(feet);
            // Favor separate approach lanes without forcing a long detour to reach one.
            double distance = origin.SquareDistanceTo(position) + (face == preferred ? 0 : 6);
            if (distance >= shortest || !Available(blocks, feet) ||
                (strike != null && !RaidSabotage.CanReach(world, position, strike))) continue;
            shortest = distance;
            best = feet;
        }
        return best;
    }

    private bool Available(IBlockAccessor blocks, BlockPos feet)
    {
        if (failedApproaches.ContainsKey(feet)) return false;
        if (entity.Code == EntityRadopo.CodeId) return EntityRadopo.Fits(blocks, feet);
        if (entity.Code == EntityLogimar.CodeId) return EntityLogimar.Fits(blocks, feet);
        return RustRaids.Walkable(blocks, feet, false);
    }

    private Objective? FindEntrance(IBlockAccessor blocks, bool tamer)
    {
        var room = tamer && RustRaids.Loaded(blocks, anchor.UpCopy())
            ? world.Api.ModLoader.GetModSystem<RoomRegistry>()?.GetRoomForPosition(anchor.UpCopy())
            : null;
        Vec3d center = RustRaids.Center(anchor);
        for (int radius = 0; radius <= (tamer ? 4 : 12); radius++)
        {
            BlockPos? best = null;
            double nearest = double.PositiveInfinity;
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++)
            {
                if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
                for (int y = -3; y <= 3; y++)
                {
                    var feet = anchor.AddCopy(x, y, z);
                    var position = RustRaids.Center(feet);
                    if (!regions.IsRaidTarget(uid, anchor, feet) ||
                        (tamer && position.SquareDistanceTo(center) > 16) ||
                        (room is { ExitCount: 0, AnyChunkUnloaded: 0 } && !room.Contains(feet)) ||
                        !Available(blocks, feet)) continue;
                    double distance = entity.Pos.XYZ.SquareDistanceTo(position);
                    if (distance >= nearest) continue;
                    nearest = distance;
                    best = feet;
                }
            }
            if (best != null) return nearest > ArrivalDistance * ArrivalDistance ? new Objective(best) : null;
        }
        return null;
    }

    public override void StartExecute()
    {
        base.StartExecute();
        arrived = failed = false;
        if (objective is not { } current) return;
        if ((current.Livestock != null && CanBite(current.Livestock)) || CanStrike(current))
        {
            Arrive();
            return;
        }
        float speed = entity.Code == EntityRadopo.CodeId ? .016f : entity.Code == EntityLogimar.CodeId ? .023f : .031f;
        if (!pathTraverser.NavigateTo_Async(RustRaids.Center(current.Feet), speed, ArrivalDistance, Arrive,
            RejectApproach, RejectApproach, 1800))
            RejectApproach();
    }

    private bool CanStrike(Objective current) =>
        current.Target != null && RaidSabotage.CanSabotage(entity) && RaidSabotage.CanReach(world, entity.Pos.XYZ, current.Target);

    private bool CanBite(Entity animal) => AiTaskDrifterHunt.CanBite(entity, animal);

    private void Arrive()
    {
        rejectedApproach = null;
        arrived = true;
        waitUntil = world.ElapsedMilliseconds + 5500;
    }

    private void RejectApproach()
    {
        if (objective != null)
        {
            rejectedAt = world.ElapsedMilliseconds;
            rejectedApproach = objective.Feet;
            failedApproaches[objective.Feet] = rejectedAt + 30_000;
            RaidTestHistory.PathProblemAt(entity, "Path failed", objective.Feet);
            if (objective.Target != null) waves.RejectApproach(entity, objective.Target);
        }
        failed = true;
    }

    public override bool ContinueExecute(float dt)
    {
        if (failed || !RaidActive() || objective is not { } current) return false;
        if (timeoutExceeded())
        {
            if (!arrived) RejectApproach();
            return false;
        }
        if (!base.ContinueExecute(dt)) return false;
        if (current.SharedBlock != null && !Equals(waves.PrimaryBlock(order), current.SharedBlock)) return false;
        if (current.Defender is { } defender)
            return !arrived && waves.PrimaryBlock(order) == null && waves.Defender(uid, anchor, defender) != null &&
                entity.Pos.XYZ.SquareDistanceTo(defender.Pos.XYZ) > 2.25 &&
                RustRaids.Center(current.Feet).SquareDistanceTo(defender.Pos.XYZ) <= 5 * 5;
        if (current.Livestock is { } animal)
        {
            if (!animal.Alive || waves.PrimaryBlock(order) != null || waves.Defender(uid, anchor) != null ||
                !regions.IsRaidTarget(uid, anchor, animal.Pos.AsBlockPos)) return false;
            if (!CanBite(animal)) return !arrived;
            if (!arrived)
            {
                pathTraverser.Stop();
                Arrive();
            }
            if (world.ElapsedMilliseconds < nextBite) return true;
            nextBite = world.ElapsedMilliseconds + 1500;
            animal.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity,
                SourceEntity = entity, Type = EnumDamageType.PiercingAttack }, 2);
            if (animal.Alive) return true;
            resumeAfterKill = world.ElapsedMilliseconds + 10_000;
            return false;
        }
        if (current.Target is not { } target) return !arrived;
        if (!Equals(waves.PrimaryBlock(order), target) || !RustRaids.Loaded(world.BlockAccessor, target) ||
            world.BlockAccessor.GetBlock(target, BlockLayersAccess.Solid).Id != current.BlockId) return false;
        if (!arrived)
        {
            if (!CanStrike(current)) return true;
            pathTraverser.Stop();
            Arrive();
        }
        return CanStrike(current) && world.ElapsedMilliseconds < waitUntil;
    }

    public override void FinishExecute(bool cancelled)
    {
        pathTraverser.Stop();
        base.FinishExecute(cancelled);
    }
}
