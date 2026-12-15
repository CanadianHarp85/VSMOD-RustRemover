using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RadopoRegistration : ModSystem
{
    public override void Start(ICoreAPI api)
    {
        api.RegisterEntity("RustRemoverRadopo", typeof(EntityRadopo));
        if (api.Side == EnumAppSide.Server && !AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskRadopo)))
            AiTaskRegistry.Register<AiTaskRadopo>("rustremover-radopo");
    }
}

public sealed class EntityRadopo : EntityAgent
{
    internal static readonly AssetLocation CodeId = new("rustremover:radopo");

    public override bool ReceiveDamage(DamageSource damageSource, float damage)
    {
        if (World.Side == EnumAppSide.Server && damage > 0 && damageSource.Type != EnumDamageType.Heal &&
            damageSource.GetCauseEntity() != null && IsBellyHit(damageSource.HitPosition))
            damage *= 3;
        return base.ReceiveDamage(damageSource, damage);
    }

    internal static bool IsBellyHit(Vec3d? hit) => hit is { Y: >= 0 and <= .8 } &&
        Math.Abs(hit.X) <= 1.3 && Math.Abs(hit.Z) <= 1.3 &&
        Math.Min(Math.Abs(hit.X), Math.Abs(hit.Z)) <= .58;

    internal static bool Fits(IBlockAccessor blocks, BlockPos feet)
    {
        if (!RustRaids.Walkable(blocks, feet, false)) return false;
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
        for (int y = 0; y < 3; y++)
        {
            var at = feet.AddCopy(x, y, z);
            if (!RustRaids.Loaded(blocks, at) || blocks.GetBlock(at, BlockLayersAccess.Fluid).Id != 0 ||
                blocks.GetBlock(at, BlockLayersAccess.Solid).GetCollisionBoxes(blocks, at) is { Length: > 0 })
                return false;
        }
        return true;
    }
}

public sealed class AiTaskRadopo(EntityAgent agent, JsonObject taskConfig, JsonObject aiConfig)
    : AiTaskBase(agent, taskConfig, aiConfig)
{
    private enum ActionMode { None, Heal, Burst, Approach, Breach, Ramp }
    private sealed record Layer(BlockPos Impact, (BlockPos At, int Id)[] Blocks, int Seconds);
    private const float CrawlSpeed = .016f;
    private ActionMode mode;
    private Layer? layer;
    private BlockPos? wall;
    private BlockFacing? front;
    private Vec3d? approach;
    private long end;
    private long nextHeal;
    private long nextBurst;
    private long nextRamp;
    private long nextPulse;
    private bool finished;
    private EntityAgent? climber;

    internal RaidIntent Intent => mode switch
    {
        ActionMode.Approach => new("approaching wall", !finished, Block: wall),
        ActionMode.Breach => new("breaching wall", Block: wall),
        ActionMode.Ramp => new("helping an ally climb", Block: wall, Target: climber),
        ActionMode.Heal => new("hunkered down to heal"),
        ActionMode.Burst => new("bursting fire"),
        _ => new("idle")
    };

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !entity.Alive || !entity.OnGround || entity.Swimming) return false;
        mode = ActionMode.None;
        long now = world.ElapsedMilliseconds;
        var target = NearbyPlayer();
        if (now >= nextHeal && entity.GetBehavior<EntityBehaviorHealth>() is { } health && health.Health <= health.MaxHealth * .62f)
            mode = ActionMode.Heal;
        else if (now >= nextBurst && target != null &&
            target.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) <= 5 * 5 &&
            Trace(entity.Pos.XYZ.AddCopy(0, 1.25, 0), TargetChest(target)) == null)
            mode = ActionMode.Burst;
        else
            ChooseWall(target, now);
        return mode != ActionMode.None;
    }

    private EntityPlayer? NearbyPlayer()
    {
        string? uid = entity.Attributes.GetTreeAttribute(RustRaids.RaidKey)?.GetString("target");
        return world.GetEntitiesAround(entity.Pos.XYZ, 20, 5, candidate =>
            candidate is EntityPlayer { Alive: true, Teleporting: false, Player: IServerPlayer player } &&
            player.WorldData.CurrentGameMode == EnumGameMode.Survival && candidate.Pos.Dimension == entity.Pos.Dimension &&
            (string.IsNullOrEmpty(uid) || player.PlayerUID == uid)).OfType<EntityPlayer>()
            .MinBy(candidate => candidate.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ));
    }

    private static Vec3d TargetChest(Entity target) => target.Pos.XYZ.AddCopy(0, 1, 0);

    private void ChooseWall(EntityPlayer? target, long now)
    {
        var order = entity.Attributes.GetTreeAttribute(RustRaids.RaidKey);
        var from = entity.Pos.XYZ.AddCopy(0, 1.15, 0);
        var focus = world.Api.ModLoader.GetModSystem<RaidWaves>()?.PrimaryBlock(order);
        var toward = focus != null ? new Vec3d(focus.X + .5, from.Y, focus.Z + .5) :
            order != null && order.GetInt("dimension") == entity.Pos.Dimension
            ? new Vec3d(order.GetInt("x") + .5, from.Y, order.GetInt("z") + .5)
            : target != null ? TargetChest(target) : null;
        if (toward == null || toward.SquareDistanceTo(from) > 22 * 22) return;
        var hit = Trace(from, toward);
        if (hit?.Position is not { } impact || hit.Face.Axis == EnumAxis.Y) return;
        front = hit.Face.Opposite;
        wall = impact.Copy();
        var hitPoint = RustRaids.Center(impact).Add(0, .5, 0);
        bool inReach = hitPoint.SquareDistanceTo(from) <= 3.5 * 3.5;
        if (inReach && now >= nextRamp && order != null && FindClimber(order) is { } ally &&
            RampLanding() != null)
        {
            climber = ally;
            mode = ActionMode.Ramp;
            return;
        }

        layer = PlanLayer(world.BlockAccessor, impact, entity.Pos.AsBlockPos.Y, front);
        if (layer == null) return;
        if (inReach)
        {
            mode = ActionMode.Breach;
            return;
        }

        var stand = impact.AddCopy(hit.Face).Add(hit.Face);
        approach = Enumerable.Range(-2, 5).Select(y => stand.AddCopy(0, y, 0))
            .Where(at => EntityRadopo.Fits(world.BlockAccessor, at))
            .OrderBy(at => Math.Abs(at.Y - entity.Pos.Y)).Select(RustRaids.Center).FirstOrDefault();
        if (approach != null) mode = ActionMode.Approach;
    }

    public override void StartExecute()
    {
        timeout = TimeSpan.FromSeconds(65);
        base.StartExecute();
        pathTraverser.Stop();
        finished = false;
        long now = world.ElapsedMilliseconds;
        nextPulse = now;
        if ((mode is ActionMode.Approach or ActionMode.Breach or ActionMode.Ramp) && front != null)
            entity.Pos.Yaw = (float)Math.Atan2(front.Normali.X, front.Normali.Z);
        switch (mode)
        {
            case ActionMode.Heal:
                end = now + 8000;
                nextHeal = now + 27_000;
                entity.AnimManager?.StartAnimation("hunker");
                break;
            case ActionMode.Burst:
                end = now + 950;
                nextBurst = now + 11_000;
                entity.AnimManager?.StartAnimation("burst");
                break;
            case ActionMode.Approach:
                end = now + 14_000;
                finished = !pathTraverser.NavigateTo_Async(approach, CrawlSpeed, .55f, Stop, Stop, Stop, 1600);
                break;
            case ActionMode.Breach:
                end = now + layer!.Seconds * 1000;
                break;
            case ActionMode.Ramp:
                end = now + 3800;
                nextRamp = now + 14_000;
                entity.AnimManager?.StartAnimation("ramp");
                break;
        }
    }

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || finished || !entity.Alive || entity.Swimming || timeoutExceeded()) return false;
        long now = world.ElapsedMilliseconds;
        if (mode != ActionMode.Approach && (!entity.OnGround || entity.Pos.Motion.Y > .06)) return false;
        switch (mode)
        {
            case ActionMode.Heal:
                if (now >= end || entity.GetBehavior<EntityBehaviorHealth>() is not { } health || health.Health >= health.MaxHealth) return false;
                if (now >= nextPulse)
                {
                    nextPulse = now + 1000;
                    entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Heal }, 6);
                }
                return true;
            case ActionMode.Burst:
                if (now < end) return true;
                Burst();
                return false;
            case ActionMode.Breach:
                if (layer == null || !LayerIntact(layer) ||
                    RustRaids.Center(layer.Impact).SquareDistanceTo(entity.Pos.XYZ.AddCopy(0, 1, 0)) > 4 * 4) return false;
                if (now >= end)
                {
                    foreach (var cell in layer.Blocks) RaidTestHistory.BreakBlock(entity, world.BlockAccessor, cell.At);
                    return false;
                }
                if (now >= nextPulse)
                {
                    nextPulse = now + 1400;
                    entity.AnimManager?.StopAnimation("ram");
                    entity.AnimManager?.StartAnimation("ram");
                }
                return true;
            case ActionMode.Ramp:
                if (now >= end || RampLanding() is not { } landing || climber is not { Alive: true } ally) return false;
                AssistClimber(ally, landing, now);
                return true;
            default:
                return now < end;
        }
    }

    internal static int SecondsFor(Block block)
    {
        if (block.Code is not { Domain: "game" } code || block.Id == 0 || block.Resistance <= 0 ||
            block.Variant?.ContainsKey("ore") == true) return 0;
        string path = code.Path;
        if (block.BlockMaterial == EnumBlockMaterial.Stone && path.StartsWith("rock-", StringComparison.Ordinal)) return 30;
        if (block.BlockMaterial == EnumBlockMaterial.Stone &&
            (path.StartsWith("cobblestone-", StringComparison.Ordinal) || path.StartsWith("mossycobble", StringComparison.Ordinal) ||
             path.StartsWith("lichencobble", StringComparison.Ordinal))) return 40;
        return (path.StartsWith("stonebricks-", StringComparison.Ordinal) ||
            path.StartsWith("agedstonebricks-", StringComparison.Ordinal) ||
            path.StartsWith("crackedstonebricks-", StringComparison.Ordinal) ||
            path.StartsWith("mossybrick-", StringComparison.Ordinal) ||
            path.StartsWith("lichenbrick-", StringComparison.Ordinal) ||
            path.StartsWith("claybricks-", StringComparison.Ordinal) ||
            path.StartsWith("refractorybricks-", StringComparison.Ordinal)) ? 60 : 0;
    }

    private static Layer? PlanLayer(IBlockAccessor blocks, BlockPos impact, int feetY, BlockFacing toward)
    {
        if (!RustRaids.Loaded(blocks, impact) || blocks.GetBlockEntity(impact) != null ||
            SecondsFor(blocks.GetBlock(impact, BlockLayersAccess.Solid)) == 0) return null;

        var cells = new List<(BlockPos, int)>();
        int time = 0;
        int bottom = Math.Min(impact.Y, Math.Max(impact.Y - 2, feetY));
        for (int lateral = -1; lateral <= 1; lateral++)
        for (int y = 0; y < 3; y++)
        {
            var cell = impact.AddCopy(toward.Axis == EnumAxis.Z ? lateral : 0, bottom - impact.Y + y,
                toward.Axis == EnumAxis.X ? lateral : 0);
            if (!RustRaids.Loaded(blocks, cell) || blocks.GetBlockEntity(cell) != null) continue;
            var block = blocks.GetBlock(cell, BlockLayersAccess.Solid);
            int seconds = SecondsFor(block);
            if (seconds == 0) continue;
            cells.Add((cell, block.Id));
            time = Math.Max(time, seconds);
        }
        return cells.Count == 0 ? null : new Layer(impact.Copy(), cells.ToArray(), time);
    }

    private bool LayerIntact(Layer active) => active.Blocks.All(cell =>
        RustRaids.Loaded(world.BlockAccessor, cell.At) && world.BlockAccessor.GetBlockEntity(cell.At) == null &&
        world.BlockAccessor.GetBlock(cell.At, BlockLayersAccess.Solid).Id == cell.Id);

    private BlockSelection? Trace(Vec3d from, Vec3d to)
    {
        BlockSelection? hit = null;
        EntitySelection? ignored = null;
        world.RayTraceForSelection(from, to, ref hit, ref ignored,
            (at, block) => block.GetCollisionBoxes(world.BlockAccessor, at) is { Length: > 0 }, _ => false);
        return hit;
    }

    private void Burst()
    {
        var center = entity.Pos.XYZ.AddCopy(0, 1.15, 0);
        for (int i = 0; i < 12; i++)
        {
            double angle = Math.Tau * i / 12;
            float x = (float)Math.Cos(angle), z = (float)Math.Sin(angle);
            var joint = center.AddCopy(x * 1.1, i % 2 == 0 ? -.45 : .25, z * 1.1);
            world.SpawnParticles(10, ColorUtil.ToRgba(255, 255, i % 2 == 0 ? 78 : 144, 14),
                joint, joint.AddCopy(.14, .12, .14), new Vec3f(x * 3, .1f, z * 3),
                new Vec3f(x * 3, 1.4f, z * 3), .55f, -.1f, .18f, EnumParticleModel.Quad);
        }
        foreach (var other in world.GetEntitiesAround(center, 5, 3, candidate =>
            candidate is EntityAgent { Alive: true } && candidate != entity && candidate.Pos.Dimension == entity.Pos.Dimension &&
            ThreatSystem.GetFaction(candidate.Code) != RaidFaction.Machine &&
            (candidate is not EntityPlayer || candidate is EntityPlayer { Player: IServerPlayer server } &&
             server.WorldData.CurrentGameMode == EnumGameMode.Survival)))
        {
            var chest = TargetChest(other);
            if (center.SquareDistanceTo(chest) > 25 || Trace(center, chest) != null) continue;
            if (other.ReceiveDamage(new DamageSource
                {
                    Source = EnumDamageSource.Entity, SourceEntity = entity, Type = EnumDamageType.Fire, DamageTier = 2
                }, 7)) other.Ignite();
        }
    }

    private EntityAgent? FindClimber(ITreeAttribute order)
    {
        var normal = front!.Normali;
        var center = entity.Pos.XYZ;
        return world.GetEntitiesAround(center, 4, 2, candidate =>
            candidate is EntityAgent { Alive: true, OnGround: true } && candidate.Code != EntityRadopo.CodeId &&
            candidate.Pos.Dimension == entity.Pos.Dimension && candidate.Attributes.GetTreeAttribute(RustRaids.RaidKey) is { } other &&
            other.GetString("wave") == order.GetString("wave") &&
            (candidate.Pos.X - center.X) * normal.X + (candidate.Pos.Z - center.Z) * normal.Z < -.9)
            .OfType<EntityAgent>().MinBy(candidate => candidate.Pos.XYZ.SquareDistanceTo(center));
    }

    private BlockPos? RampLanding()
    {
        if (wall == null || front == null) return null;
        int feetY = entity.Pos.AsBlockPos.Y;
        return Enumerable.Range(1, 3).Select(height => wall.AddCopy(0, feetY + height - wall.Y, 0))
            .FirstOrDefault(at => RustRaids.Walkable(world.BlockAccessor, at, false));
    }

    private void AssistClimber(EntityAgent ally, BlockPos landing, long now)
    {
        if (now < nextPulse || ally.Pos.Dimension != entity.Pos.Dimension ||
            ally.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) > 5 * 5) return;
        var target = RustRaids.Center(landing);
        var delta = target - ally.Pos.XYZ;
        if (delta.Y < -.35 || Math.Abs(delta.X) + Math.Abs(delta.Z) < .3) return;
        // Lift vertically until the ally is above the lip, then drive it forward.
        var motion = ally.Pos.Motion;
        if (delta.Y > -.1)
        {
            motion.Y = Math.Max(motion.Y, .11);
            return;
        }
        motion.X = GameMath.Clamp(delta.X * .14, -.18, .18);
        motion.Z = GameMath.Clamp(delta.Z * .14, -.18, .18);
        if (delta.HorizontalSquareDistanceTo(0, 0) < .8 * .8) nextPulse = now + 4000;
    }

    private void Stop() => finished = true;

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
        foreach (string animation in new[] { "hunker", "burst", "ram", "ramp" })
            entity.AnimManager?.StopAnimation(animation);
        layer = null;
        wall = null;
        climber = null;
        approach = null;
    }
}
