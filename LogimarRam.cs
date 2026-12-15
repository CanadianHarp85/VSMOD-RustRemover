using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class AiTaskLogimar(EntityAgent actor, JsonObject taskConfig, JsonObject aiConfig)
    : AiTaskBase(actor, taskConfig, aiConfig)
{
    private const double MinimumRun = 12;
    private const double FullSpeedRun = 8;
    private const int RecoveryMs = 10_000;
    private static readonly double[] ImpactRows = [.25, 1.05, 1.7];
    private static readonly double[] ImpactColumns = [-1.25, 0, 1.25];
    private enum Phase { Reposition, Charge, Recover }
    private Phase phase;
    private EntityPlayer? target;
    private Vec3d? goal;
    private Vec3d? fallback;
    private Vec3d? start;
    private Vec3d? direction;
    private long phaseUntil;
    private long retreatUntil;
    private double retreatDistance;
    private bool finished;

    internal RaidIntent Intent => phase switch
    {
        Phase.Reposition => new("backing up for a charge", !finished, Destination: fallback),
        Phase.Charge => new("charging", !finished, Destination: goal),
        _ => new("recovering from a charge")
    };

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !entity.Alive || !entity.OnGround || entity.Swimming) return false;
        var raid = entity.Attributes.GetTreeAttribute(RustRaids.RaidKey);
        string? uid = raid?.GetString("target");
        target = world.GetNearestEntity(entity.Pos.XYZ, 32, 4, candidate =>
            candidate is EntityPlayer { Alive: true, Teleporting: false, Player: IServerPlayer player } &&
            candidate.Pos.Dimension == entity.Pos.Dimension && player.WorldData.CurrentGameMode == EnumGameMode.Survival &&
            (string.IsNullOrEmpty(uid) || player.PlayerUID == uid)) as EntityPlayer;
        var focus = world.Api.ModLoader.GetModSystem<RaidWaves>()?.PrimaryBlock(raid);
        goal = focus != null ? new Vec3d(focus.X + .5, entity.Pos.InternalY, focus.Z + .5) :
            raid != null && raid.GetInt("dimension") == entity.Pos.Dimension
            ? new Vec3d(raid.GetInt("x") + .5, entity.Pos.InternalY, raid.GetInt("z") + .5)
            : target?.Pos.XYZ;
        if (goal == null) return false;
        var forward = HorizontalDirection(entity.Pos.XYZ, goal);
        if (forward == null || entity.Pos.XYZ.HorizontalSquareDistanceTo(goal.X, goal.Z) > 34 * 34) return false;
        direction = forward;
        double open = AvailableRun(goal, forward);
        fallback = null;
        if (open >= MinimumRun) return true;

        var from = entity.Pos.AsBlockPos;
        double back = Math.Clamp(MinimumRun - open + 3, 3, 14);
        var behind = from.AddCopy((int)Math.Round(-forward.X * back), 0, (int)Math.Round(-forward.Z * back));
        fallback = Enumerable.Range(-1, 3).Select(y => behind.AddCopy(0, y, 0))
            .Where(at => EntityLogimar.Fits(world.BlockAccessor, at)).Select(RustRaids.Center).FirstOrDefault();
        return fallback != null;
    }

    public override void StartExecute()
    {
        timeout = TimeSpan.FromSeconds(30);
        base.StartExecute();
        pathTraverser.Stop();
        finished = false;
        if (fallback == null)
        {
            BeginCharge();
            return;
        }
        phase = Phase.Reposition;
        phaseUntil = world.ElapsedMilliseconds + 8500;
        finished = !pathTraverser.NavigateTo_Async(fallback, .028f, .65f, FinishReposition, Stop, Stop, 1100);
    }

    private void FinishReposition()
    {
        if (goal == null || HorizontalDirection(entity.Pos.XYZ, goal) is not { } forward || AvailableRun(goal, forward) < MinimumRun)
        {
            finished = true;
            return;
        }
        direction = forward;
        BeginCharge();
    }

    private void BeginCharge()
    {
        phase = Phase.Charge;
        start = entity.Pos.XYZ;
        phaseUntil = world.ElapsedMilliseconds + 7500;
        entity.Pos.Yaw = (float)Math.Atan2(direction!.X, direction.Z);
        entity.AnimManager?.StartAnimation("charge");
        Drive(direction, ChargeFactor(0));
    }

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || !entity.Alive || finished || timeoutExceeded()) return false;
        long now = world.ElapsedMilliseconds;
        if (now >= phaseUntil) return false;
        if (phase == Phase.Reposition) return true;

        var forward = direction!;
        if (phase == Phase.Recover)
        {
            if (now < retreatUntil && TravelSince(start!, forward) > -retreatDistance && entity.OnGround && !entity.Swimming)
            {
                if (Impact(forward * -1, 0) == null) Drive(forward * -1, .55);
                else { retreatUntil = 0; Halt(); }
            }
            else Halt();
            return true;
        }
        if (entity.Swimming || !RustRaids.Loaded(world.BlockAccessor, entity.Pos.AsBlockPos)) return false;
        double travelled = TravelSince(start!, forward);
        var impact = Impact(forward, .38);
        bool armed = CanRam(travelled);
        if (impact?.Position is { } point)
        {
            if (!armed) return false;
            RamLayer(point, impact.Face);
            Recover(now);
            return true;
        }
        if (target is { Alive: true, Teleporting: false } victim && victim.Pos.Dimension == entity.Pos.Dimension &&
            victim.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) <= 3.05 * 3.05 &&
            TravelSince(entity.Pos.XYZ, forward, victim.Pos.XYZ) >= 0 &&
            EntityLongInsect.ClearLine(world, entity.Pos.XYZ.AddCopy(0, .9, 0), victim.Pos.XYZ.AddCopy(0, .9, 0)))
        {
            if (!armed) return false;
            victim.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = entity,
                Type = EnumDamageType.BluntAttack, DamageTier = 3, KnockbackStrength = 1.4f }, 10);
            Recover(now);
            return true;
        }
        if (entity.CollidedHorizontally || travelled > 33) return false;
        Drive(forward, ChargeFactor(travelled));
        return true;
    }

    internal static bool CanRam(double blocks) => blocks >= MinimumRun;

    internal static double ChargeFactor(double blocks) => .45 + (3 - .45) * Math.Clamp(blocks / FullSpeedRun, 0, 1);

    private double TravelSince(Vec3d origin, Vec3d forward, Vec3d? position = null)
    {
        var delta = (position ?? entity.Pos.XYZ) - origin;
        return delta.X * forward.X + delta.Z * forward.Z;
    }

    private static Vec3d? HorizontalDirection(Vec3d from, Vec3d to)
    {
        var delta = to - from;
        double length = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        return length < .2 ? null : new Vec3d(delta.X / length, 0, delta.Z / length);
    }

    private double AvailableRun(Vec3d destination, Vec3d forward)
    {
        // Reserve room for the nose and the last simulation step before the first collision.
        double reach = Math.Sqrt(entity.Pos.XYZ.HorizontalSquareDistanceTo(destination.X, destination.Z));
        var obstacle = Impact(forward, reach - 2);
        if (obstacle != null)
            reach = Math.Min(reach, TravelSince(entity.Pos.XYZ, forward, RustRaids.Center(obstacle.Position)));
        return reach - 3;
    }

    private BlockSelection? Impact(Vec3d forward, double lead)
    {
        var center = entity.Pos.XYZ;
        double reach = Math.Max(2, Math.Abs(forward.X) * entity.CollisionBox.X2 + Math.Abs(forward.Z) * entity.CollisionBox.Z2);
        BlockSelection? first = null;
        double closest = double.PositiveInfinity;
        foreach (double side in ImpactColumns)
        foreach (double height in ImpactRows)
        {
            var origin = center.AddCopy(forward.Z * side, height, -forward.X * side);
            BlockSelection? hit = null;
            EntitySelection? ignored = null;
            world.RayTraceForSelection(origin, origin + forward * (reach + Math.Max(0, lead)), ref hit, ref ignored,
                (at, block) => block.GetCollisionBoxes(world.BlockAccessor, at) is { Length: > 0 }, _ => false);
            if (hit?.Position == null) continue;
            double rank = TravelSince(center, forward, RustRaids.Center(hit.Position));
            if (rank < closest) { closest = rank; first = hit; }
        }
        return first;
    }

    private void Drive(Vec3d forward, double factor)
    {
        double sprint = GlobalConstants.BaseMoveSpeed * GlobalConstants.SprintSpeedMultiplier *
            GlobalConstants.PhysicsFrameTime * GlobalConstants.OverallSpeedMultiplier;
        entity.Controls.Forward = true;
        entity.ServerControls.Forward = true;
        entity.Controls.WalkVector.Set(forward.X * sprint * factor, 0, forward.Z * sprint * factor);
    }

    private void Halt()
    {
        entity.Controls.Forward = entity.ServerControls.Forward = false;
        entity.Controls.WalkVector.Set(0, 0, 0);
        entity.Pos.Motion.X = entity.Pos.Motion.Z = 0;
    }

    private void Recover(long now)
    {
        phase = Phase.Recover;
        phaseUntil = now + RecoveryMs;
        start = entity.Pos.XYZ;
        retreatDistance = 2 + world.Rand.NextDouble() * 2;
        retreatUntil = world.Rand.Next(2) == 0 ? now + 4500 : 0;
        Halt();
        entity.AnimManager?.StopAnimation("charge");
        entity.AnimManager?.StartAnimation("stunned");
    }

    private void RamLayer(BlockPos impact, BlockFacing face)
    {
        var blocks = world.BlockAccessor;
        bool xPlane = face.Axis == EnumAxis.X || face.Axis == EnumAxis.Y && Math.Abs(direction!.X) > Math.Abs(direction.Z);
        int bottom = entity.Pos.AsBlockPos.Y;
        var grownTrees = new List<BlockPos>();
        var stone = new List<(BlockPos At, Block Original, Block Replacement)>();
        var cracked = new List<BlockPos>();
        for (int lateral = -2; lateral <= 2; lateral++)
        for (int y = 0; y < 5; y++)
        {
            var at = impact.AddCopy(xPlane ? 0 : lateral, bottom - impact.Y + y, xPlane ? lateral : 0);
            if (!RustRaids.Loaded(blocks, at) || blocks.GetBlockEntity(at) != null) continue;
            var block = blocks.GetBlock(at, BlockLayersAccess.Solid);
            if (block.Code is not { } code || block.Id == 0) continue;
            if (code.Path.StartsWith("log-grown-", StringComparison.Ordinal)) grownTrees.Add(at);
            else if (IsCrackedRock(block)) cracked.Add(at);
            else if (CrackedVariant(block) is { } variant && world.GetBlock(variant) is { Id: > 0 } replacement)
                stone.Add((at, block, replacement));
        }

        foreach (var site in cracked) RaidTestHistory.BreakBlock(entity, blocks, site, .2f);
        int breaks = world.Rand.Next(1, 5);
        foreach (var cell in stone.OrderBy(cell => cell.At.Equals(impact) ? -1 : world.Rand.NextDouble()))
        {
            if (blocks.GetBlock(cell.At, BlockLayersAccess.Solid).Id != cell.Original.Id) continue;
            if (breaks > 0)
            {
                RaidTestHistory.BreakBlock(entity, blocks, cell.At, .2f);
                breaks--;
            }
            else blocks.SetBlock(cell.Replacement.Id, cell.At);
        }

        if (grownTrees.Count == 0) return;
        var axe = world.Items.OfType<ItemAxe>().FirstOrDefault();
        foreach (var trunk in grownTrees.OrderBy(at => at.Y))
        {
            if (!blocks.GetBlock(trunk, BlockLayersAccess.Solid).Code.Path.StartsWith("log-grown-", StringComparison.Ordinal)) continue;
            var tree = axe?.FindTree(world, trunk, out _, out _);
            if (tree is not { Count: > 0 })
            {
                RaidTestHistory.BreakBlock(entity, blocks, trunk, .2f);
                continue;
            }
            foreach (var at in tree.Where(at => RustRaids.Loaded(blocks, at) && blocks.GetBlockEntity(at) == null)
                .OrderBy(at => blocks.GetBlock(at).BlockMaterial == EnumBlockMaterial.Leaves).ThenByDescending(at => at.Y).Take(768))
                RaidTestHistory.BreakBlock(entity, blocks, at, .2f);
        }
    }

    internal static bool IsCrackedRock(Block block) => block.Code is { Domain: "game" } code &&
        (code.Path.StartsWith("crackedrock-", StringComparison.Ordinal) || code.Path.StartsWith("crackedstonebricks-", StringComparison.Ordinal));

    internal static AssetLocation? CrackedVariant(Block block)
    {
        if (block.Code is not { Domain: "game" } code || block.BlockMaterial != EnumBlockMaterial.Stone ||
            block.Variant?.ContainsKey("ore") == true) return null;
        if (code.Path.StartsWith("rock-", StringComparison.Ordinal))
            return new AssetLocation("game", "crackedrock-" + code.Path["rock-".Length..]);
        if (code.Path.StartsWith("stonebricks-", StringComparison.Ordinal))
            return new AssetLocation("game", "crackedstonebricks-" + code.Path["stonebricks-".Length..]);
        return null;
    }

    private void Stop() => finished = true;

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
        Halt();
        entity.AnimManager?.StopAnimation("charge");
        entity.AnimManager?.StopAnimation("stunned");
        target = null;
        fallback = null;
    }
}
