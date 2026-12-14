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
    private const float LivestockReach = 1.8f;
    private readonly BlockPos anchor;
    private readonly ITreeAttribute order;
    private readonly string uid;
    private readonly PlayerRegions regions;
    private readonly Dictionary<BlockPos, long> failedApproaches = new();
    private Objective? objective;
    private bool arrived;
    private bool failed;
    private long nextBite;
    private long resumeAfterKill;
    private long waitUntil;
    private long rejectedAt;
    private BlockPos? rejectedApproach;

    private sealed record Objective(BlockPos Feet, BlockPos? Target = null, int BlockId = 0, Entity? Livestock = null);

    internal RaidIntent Intent => new(arrived ? "at objective" : "approaching", !arrived && !failed,
        Block: objective?.Target, Target: objective?.Livestock, Waypoint: objective?.Feet);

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
        bool fixtureUnit = tamer || entity.Code == PriestRifts.PriestCode;
        bool siege = entity.Code == EntityRadopo.CodeId || entity.Code == EntityLogimar.CodeId;
        bool saboteur = RaidSabotage.CanSabotage(entity);
        Objective? best = null;
        double shortest = double.PositiveInfinity;
        if (!fixtureUnit && (saboteur || siege))
        {
            for (int x = -SearchRadius; x <= SearchRadius; x++)
            for (int z = -SearchRadius; z <= SearchRadius; z++)
            {
                var column = anchor.AddCopy(x, 0, z);
                if (!regions.IsRaidTarget(uid, anchor, column) || !RustRaids.Loaded(blocks, column)) continue;
                for (int y = -4; y <= 4; y++)
                {
                    var target = column.UpCopy(y);
                    if (!regions.IsRaidTarget(uid, anchor, target) || !RustRaids.Loaded(blocks, target)) continue;
                    var block = blocks.GetBlock(target, BlockLayersAccess.Solid);
                    if (block.Id == 0 || Strongholds.PointOfInterest(block) == null ||
                        (saboteur && !RaidSabotage.CanBreak(entity, order, block))) continue;

                    if (saboteur && RaidSabotage.CanReach(world, origin, target))
                        return new Objective(entity.Pos.AsBlockPos, target, block.Id);

                    foreach (var face in BlockFacing.HORIZONTALS)
                    for (int offset = siege ? 2 : 1; offset <= (siege ? 4 : 2); offset++)
                    for (int dy = -2; dy <= 1; dy++)
                    {
                        var feet = target.AddCopy(face.Normali.X * offset, dy, face.Normali.Z * offset);
                        var position = RustRaids.Center(feet);
                        double distance = origin.SquareDistanceTo(position);
                        if (distance >= shortest || !Available(blocks, feet) ||
                            (saboteur && !RaidSabotage.CanReach(world, position, target))) continue;
                        shortest = distance;
                        best = new Objective(feet, target, block.Id);
                    }
                }
            }

            if (saboteur)
            {
                foreach (var animal in world.GetEntitiesAround(RustRaids.Center(anchor), SearchRadius, 6,
                    candidate => Strongholds.IsLivestock(candidate) && regions.IsRaidTarget(uid, anchor, candidate.Pos.AsBlockPos)))
                {
                    var feet = animal.Pos.AsBlockPos;
                    double distance = origin.SquareDistanceTo(animal.Pos.XYZ);
                    if (distance >= shortest || (!CanBite(animal) && !Available(blocks, feet))) continue;
                    shortest = distance;
                    best = new Objective(feet, Livestock: animal);
                }
            }
        }

        return best ?? FindEntrance(blocks, tamer);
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

    private bool CanBite(Entity animal) => entity.Pos.XYZ.SquareDistanceTo(animal.Pos.XYZ) <= LivestockReach * LivestockReach &&
        RaidSabotage.ClearStrike(world, entity.Pos.XYZ.AddCopy(0, .65, 0), animal.Pos.XYZ.AddCopy(0, .4, 0));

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
        if (current.Livestock is { } animal)
        {
            if (!animal.Alive || !regions.IsRaidTarget(uid, anchor, animal.Pos.AsBlockPos)) return false;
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
        if (!regions.IsRaidTarget(uid, anchor, target) || !RustRaids.Loaded(world.BlockAccessor, target) ||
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
