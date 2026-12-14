using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RustmooseRegistration : ModSystem
{
    public override void Start(ICoreAPI api)
    {
        api.RegisterEntity("RustRemoverRustmoose", typeof(EntityRustmoose));
        if (api.Side == EnumAppSide.Server && !AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskRustmooseRam)))
            AiTaskRegistry.Register<AiTaskRustmooseRam>("rustremover-rustmoose-ram");
    }
}

public sealed class EntityRustmoose : EntityAgent
{
    internal static readonly AssetLocation CodeId = new("rustremover:rustmoose");

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        if (World.Side == EnumAppSide.Client) RenderColor = ColorUtil.ToRgba(255, 211, 149, 117);
    }
}

public sealed class AiTaskRustmooseRam(EntityAgent agent, JsonObject taskConfig, JsonObject aiConfig)
    : AiTaskBase(agent, taskConfig, aiConfig)
{
    private EntityPlayer? target;
    private Vec3d? start;
    private Vec3d? direction;
    private bool finished;
    private int tier;

    internal RaidIntent Intent => new("charging", !finished, Target: target);

    public override bool ShouldExecute()
    {
        if (IsOnCooldown() || !entity.Alive || !entity.OnGround || entity.Swimming) return false;
        string? raidTarget = entity.Attributes.GetTreeAttribute(RustRaids.RaidKey)?.GetString("target");
        target = world.GetEntitiesAround(entity.Pos.XYZ, 24, 4, candidate =>
            candidate is EntityPlayer { Alive: true, Teleporting: false, Player: IServerPlayer player } &&
            candidate.Pos.Dimension == entity.Pos.Dimension &&
            player.WorldData.CurrentGameMode == EnumGameMode.Survival &&
            (string.IsNullOrEmpty(raidTarget) || player.PlayerUID == raidTarget) &&
            candidate.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) >= 9 * 9)
            .OfType<EntityPlayer>().MinBy(candidate => candidate.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ));
        return target != null;
    }

    public override void StartExecute()
    {
        timeout = TimeSpan.FromSeconds(8);
        base.StartExecute();
        start = entity.Pos.XYZ;
        var delta = target!.Pos.XYZ - start;
        double length = Math.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        direction = new Vec3d(delta.X / length, 0, delta.Z / length);
        tier = world.Api.ModLoader.GetModSystem<ThreatSystem>().GetTier(target.PlayerUID, RaidFaction.Rust);
        finished = !pathTraverser.WalkTowards(start + direction * 25, .075f, 1, Stop, Stop, EnumAICreatureType.Default);
    }

    public override bool ContinueExecute(float dt)
    {
        if (!base.ContinueExecute(dt) || finished || timeoutExceeded() || target is not { Alive: true, Teleporting: false } ||
            entity.Pos.Dimension != target.Pos.Dimension || entity.Swimming) return false;
        var position = entity.Pos.XYZ;
        var traveled = position - start!;
        double runup = traveled.X * direction!.X + traveled.Z * direction.Z;
        if (!HasRunup(runup)) return true;

        // Inspect the first physical obstruction at body height. The ray extends only slightly past the moose's hitbox.
        var from = position.AddCopy(0, .75, 0);
        BlockSelection? hit = null;
        EntitySelection? ignored = null;
        double front = Math.Max(entity.CollisionBox.X2, entity.CollisionBox.Z2) *
            (Math.Abs(direction.X) + Math.Abs(direction.Z));
        world.RayTraceForSelection(from, from + direction * (front + .35), ref hit, ref ignored,
            (at, block) => block.GetCollisionBoxes(world.BlockAccessor, at) is { Length: > 0 }, _ => false);
        if (hit?.Position is not { } at || !RustRaids.Loaded(world.BlockAccessor, at)) return true;
        var original = RaidTestHistory.BeforeBreak(entity, world.BlockAccessor, at);
        if (TryRam(world.BlockAccessor, at, tier, runup))
            RaidTestHistory.RecordBroken(entity, world.BlockAccessor, at, original);
        return false;
    }

    internal static bool HasRunup(double blocks) => blocks >= 7;

    internal static bool TryRam(IBlockAccessor blocks, BlockPos site, int tier, double runup)
    {
        if (!HasRunup(runup) || !RustRaids.Loaded(blocks, site) ||
            !CanRam(blocks.GetBlock(site, BlockLayersAccess.Solid), tier)) return false;
        int id = blocks.GetBlock(site, BlockLayersAccess.Solid).Id;
        blocks.BreakBlock(site, null);
        return blocks.GetBlock(site, BlockLayersAccess.Solid).Id != id;
    }

    internal static bool CanRam(Block block, int tier)
    {
        string path = block.Code?.Path ?? "";
        if (block.Id == 0 || block.Variant?.ContainsKey("ore") == true ||
            block.GetType().Name.Contains("Ore", StringComparison.OrdinalIgnoreCase) ||
            path.Split('-').Any(part => part is "ore" or "ores" or "nativeore") ||
            path == "crackedrock-kimberlite") return false;
        if (block.BlockMaterial is EnumBlockMaterial.Soil or EnumBlockMaterial.Wood ||
            path.StartsWith("packeddirt", StringComparison.Ordinal) || path.StartsWith("rammed-", StringComparison.Ordinal))
            return true;
        if (tier < 3) return false;
        if (path.StartsWith("cobble", StringComparison.Ordinal) ||
            path.StartsWith("mossycobble", StringComparison.Ordinal) ||
            path.StartsWith("lichencobble", StringComparison.Ordinal) ||
            path.StartsWith("crackedrock-", StringComparison.Ordinal)) return true;
        return tier >= 5 && block.BlockMaterial == EnumBlockMaterial.Stone;
    }

    private void Stop() => finished = true;

    public override void FinishExecute(bool cancelled)
    {
        base.FinishExecute(cancelled);
        pathTraverser.Stop();
        target = null;
    }
}
