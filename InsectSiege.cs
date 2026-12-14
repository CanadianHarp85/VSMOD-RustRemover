using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class InsectSiegeRegistration : ModSystem
{
    public override void Start(ICoreAPI api)
    {
        api.RegisterEntity("RustRemoverLogimar", typeof(EntityLogimar));
        api.RegisterEntity("RustRemoverInfantrybug", typeof(EntityInfantrybug));
        api.RegisterEntity("RustRemoverBroodmother", typeof(EntityBroodmother));
        if (api.Side != EnumAppSide.Server) return;
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskLogimar)))
            AiTaskRegistry.Register<AiTaskLogimar>("rustremover-logimar");
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskInfantryBite)))
            AiTaskRegistry.Register<AiTaskInfantryBite>("rustremover-infantry-bite");
    }
}

public abstract class EntityLongInsect : EntityAgent
{
    protected abstract float HalfWidth { get; }
    protected abstract float HalfLength { get; }

    public override void Initialize(EntityProperties properties, ICoreAPI api, long chunkIndex)
    {
        base.Initialize(properties, api, chunkIndex);
        SetBodyBounds();
    }

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        SetBodyBounds();
    }

    private void SetBodyBounds()
    {
        float sin = Math.Abs(MathF.Sin(Pos.Yaw)), cos = Math.Abs(MathF.Cos(Pos.Yaw));
        float x = HalfWidth * cos + HalfLength * sin;
        float z = HalfLength * cos + HalfWidth * sin;
        SetHorizontalBounds(OriginCollisionBox, x, z);
        SetHorizontalBounds(CollisionBox, x, z);
        SetHorizontalBounds(OriginSelectionBox, x, z);
        SetHorizontalBounds(SelectionBox, x, z);
    }

    private static void SetHorizontalBounds(Cuboidf? box, float x, float z)
    {
        if (box == null) return;
        box.X1 = -x;
        box.X2 = x;
        box.Z1 = -z;
        box.Z2 = z;
    }

    internal static bool ClearLine(IWorldAccessor world, Vec3d from, Vec3d to)
    {
        BlockSelection? hit = null;
        EntitySelection? ignored = null;
        world.RayTraceForSelection(from, to, ref hit, ref ignored,
            (at, block) => block.GetCollisionBoxes(world.BlockAccessor, at) is { Length: > 0 }, _ => false);
        return hit == null;
    }
}

public sealed class EntityLogimar : EntityLongInsect
{
    internal static readonly AssetLocation CodeId = new("rustremover:logimar-beetle");
    protected override float HalfWidth => 1.5f;
    protected override float HalfLength => 2;

    internal static bool Fits(IBlockAccessor blocks, BlockPos feet)
    {
        if (!RustRaids.Walkable(blocks, feet, false)) return false;
        for (int x = -2; x <= 2; x++)
        for (int z = -2; z <= 2; z++)
        for (int y = 0; y < 2; y++)
        {
            var at = feet.AddCopy(x, y, z);
            if (!RustRaids.Loaded(blocks, at) || blocks.GetBlock(at, BlockLayersAccess.Fluid).Id != 0 ||
                blocks.GetBlock(at, BlockLayersAccess.Solid).GetCollisionBoxes(blocks, at) is { Length: > 0 })
                return false;
        }
        return true;
    }
}

public sealed class EntityInfantrybug : EntityLongInsect
{
    internal static readonly AssetLocation CodeId = new("rustremover:infantrybug");
    protected override float HalfWidth => .43f;
    protected override float HalfLength => 1;

    internal static void SpawnAlongside(Entity parent, EntityProperties properties, Vec3d position)
    {
        var bug = parent.World.ClassRegistry.CreateEntity(properties);
        bug.Pos.SetPosWithDimension(position);
        bug.WatchedAttributes.SetInt(RustRaids.UnitTierKey, 1);
        if (parent.Attributes.GetTreeAttribute(RustOutposts.OrderKey)?.Clone() is ITreeAttribute outpost)
        {
            outpost.SetString("role", "infantry");
            bug.Attributes.SetAttribute(RustOutposts.OrderKey, outpost);
        }
        if (parent.Attributes.GetTreeAttribute(RustRaids.RaidKey)?.Clone() is ITreeAttribute raid)
        {
            raid.SetBool("breakWood", false);
            bug.Attributes.SetAttribute(RustRaids.RaidKey, raid);
        }
        parent.World.SpawnEntity(bug);
    }

    public override bool ReceiveDamage(DamageSource damageSource, float damage)
    {
        if (World.Side != EnumAppSide.Server || damageSource.Type != EnumDamageType.Fire || damage <= 0)
            return base.ReceiveDamage(damageSource, damage);
        bool hit = base.ReceiveDamage(damageSource, damage * 2);
        if (hit && Alive && !IsOnFire) Ignite();
        return hit;
    }
}

public sealed class EntityBroodmother : EntityAgent
{
    private const string BroodKey = "rustremover.infantry-remaining";
    private const int BroodSize = 10;
    private long nextBroodCheck;

    public override bool ReceiveDamage(DamageSource damageSource, float damage)
    {
        bool hit = base.ReceiveDamage(damageSource, damage);
        if (World.Side == EnumAppSide.Server && Alive && hit && damage > 0 && damageSource.Type != EnumDamageType.Heal &&
            damageSource.GetCauseEntity() is EntityPlayer { Player: IServerPlayer player } &&
            player.WorldData.CurrentGameMode == EnumGameMode.Survival)
            ArmBrood();
        return hit;
    }

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        if (World.Side != EnumAppSide.Server || !Alive || World.ElapsedMilliseconds < nextBroodCheck) return;
        nextBroodCheck = World.ElapsedMilliseconds + 750;
        if (!Attributes.HasAttribute(BroodKey))
        {
            var intruder = World.GetNearestEntity(Pos.XYZ, 10, 4, candidate =>
                candidate is EntityPlayer { Alive: true, Player: IServerPlayer player } &&
                player.WorldData.CurrentGameMode == EnumGameMode.Survival && candidate.Pos.Dimension == Pos.Dimension &&
                EntityLongInsect.ClearLine(World, Pos.XYZ.AddCopy(0, 1.1, 0), candidate.Pos.XYZ.AddCopy(0, 1, 0)));
            if (intruder == null) return;
            ArmBrood();
        }

        int remaining = Attributes.GetInt(BroodKey);
        if (remaining <= 0 || World.GetEntityType(EntityInfantrybug.CodeId) is not { } properties) return;
        var center = Pos.AsBlockPos;
        for (int radius = 2; radius <= 5 && remaining > 0; radius++)
        for (int x = -radius; x <= radius && remaining > 0; x++)
        for (int z = -radius; z <= radius && remaining > 0; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var feet = center.AddCopy(x, 0, z);
            if (!RustRaids.Walkable(World.BlockAccessor, feet, false)) continue;
            var position = RustRaids.Center(feet);
            if (!EntityLongInsect.ClearLine(World, Pos.XYZ.AddCopy(0, .65, 0), position.AddCopy(0, .65, 0)) ||
                World.GetNearestEntity(position, 1.55f, 1.2f, candidate => candidate.Alive &&
                    candidate.Pos.Dimension == Pos.Dimension && candidate.Pos.XYZ.SquareDistanceTo(position) < 1.55 * 1.55) != null)
                continue;
            EntityInfantrybug.SpawnAlongside(this, properties, position);
            Attributes.SetInt(BroodKey, --remaining);
        }
    }

    private void ArmBrood()
    {
        if (!Attributes.HasAttribute(BroodKey)) Attributes.SetInt(BroodKey, BroodSize);
    }
}

public sealed class AiTaskInfantryBite(EntityAgent actor, JsonObject taskConfig, JsonObject aiConfig)
    : AiTaskBase(actor, taskConfig, aiConfig)
{
    private EntityPlayer? victim;
    private long fleeUntil;
    private bool finished;

    internal RaidIntent Intent => new("retreating after a bite", !finished, Target: victim);

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !entity.Alive) return false;
        victim = world.GetNearestEntity(entity.Pos.XYZ, 1.85f, 1.15f, candidate =>
            candidate is EntityPlayer { Alive: true, Teleporting: false, Player: IServerPlayer player } &&
            candidate.Pos.Dimension == entity.Pos.Dimension && player.WorldData.CurrentGameMode == EnumGameMode.Survival &&
            EntityLongInsect.ClearLine(world, entity.Pos.XYZ.AddCopy(0, .25, 0), candidate.Pos.XYZ.AddCopy(0, .55, 0))) as EntityPlayer;
        return victim != null;
    }

    public override void StartExecute()
    {
        timeout = TimeSpan.FromSeconds(5);
        base.StartExecute();
        var target = victim!;
        entity.AnimManager?.StartAnimation("bite");
        target.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = entity, Type = EnumDamageType.PiercingAttack }, 2);
        fleeUntil = world.ElapsedMilliseconds + 4000;
        finished = false;
        var delta = entity.Pos.XYZ - target.Pos.XYZ;
        double away = delta.X == 0 && delta.Z == 0 ? entity.Pos.Yaw + Math.PI : Math.Atan2(delta.X, delta.Z);
        var origin = entity.Pos.AsBlockPos;
        foreach (double offset in new[] { 0d, .55, -.55, 1.05, -1.05 })
        {
            var goal = origin.AddCopy((int)Math.Round(7 * Math.Sin(away + offset)), 0,
                (int)Math.Round(7 * Math.Cos(away + offset)));
            for (int y = 0; y >= -1; y--)
            {
                var landing = goal.AddCopy(0, y, 0);
                if (RustRaids.Walkable(world.BlockAccessor, landing, false) &&
                    pathTraverser.NavigateTo(RustRaids.Center(landing), .052f, .6f, Stop, Stop, null, true, 240))
                    return;
            }
        }
        finished = true;
    }

    public override bool ContinueExecute(float dt) => base.ContinueExecute(dt) && !finished && world.ElapsedMilliseconds < fleeUntil;

    private void Stop() => finished = true;

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
        victim = null;
    }
}
