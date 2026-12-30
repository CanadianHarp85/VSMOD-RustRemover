using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RaidSabotage : ModSystem
{
    internal const int Reach = 3;
    private readonly Dictionary<long, Attempt> attempts = new();
    private readonly Dictionary<long, Entity> raiders = new();
    private PlayerRegions regions = null!;
    private RaidWaves waves = null!;

    private sealed record Attempt(BlockPos Target, int BlockId, long Started);

    internal BlockPos? ActiveTarget(long entityId) =>
        attempts.TryGetValue(entityId, out var attempt) ? attempt.Target : null;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        waves = api.ModLoader.GetModSystem<RaidWaves>();
        api.Event.OnEntitySpawn += Track;
        api.Event.OnEntityLoaded += Track;
        api.Event.OnEntityDespawn += (entity, _) =>
        {
            attempts.Remove(entity.EntityId);
            raiders.Remove(entity.EntityId);
        };
        api.Event.RegisterGameTickListener(_ =>
        {
            long now = api.World.ElapsedMilliseconds;
            long unix = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var entity in raiders.Values.ToArray())
                UpdateRaider(entity, now, unix);
        }, 250);
    }

    private void Track(Entity entity)
    {
        if (CanSabotage(entity) && entity.Attributes.GetTreeAttribute(RustRaids.RaidKey) is { } order && !order.GetBool("wolf"))
            raiders[entity.EntityId] = entity;
    }

    internal static bool CanSabotage(Entity entity) =>
        entity.Code != RustRaids.TamerCode && entity.Code != EntityRustmoose.CodeId &&
        entity.Code != EntityRadopo.CodeId && entity.Code != EntityLogimar.CodeId &&
        entity.Code != PriestRifts.PriestCode && entity.Code != Infiltration.Code;

    private void UpdateRaider(Entity entity, long now, long unix)
    {
        var order = entity.Attributes.GetTreeAttribute(RustRaids.RaidKey);
        if (!entity.Alive || order == null || order.GetLong("until") <= unix ||
            order.GetInt("dimension") != entity.Pos.Dimension)
        {
            attempts.Remove(entity.EntityId);
            raiders.Remove(entity.EntityId);
            return;
        }

        if (DrifterHunting.IsEating(entity))
        {
            attempts.Remove(entity.EntityId);
            return;
        }
        int tier = entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey);
        var wave = order.GetString("wave");
        bool supported = tier > 0 || !string.IsNullOrEmpty(wave) &&
            entity.World.GetEntitiesAround(entity.Pos.XYZ, Reach, Reach, ally =>
                ally.Alive && ally.Pos.Dimension == entity.Pos.Dimension &&
                ally.WatchedAttributes.GetInt(RustRaids.UnitTierKey) >= 1 &&
                ally.Attributes.GetTreeAttribute(RustRaids.RaidKey) is { } allyOrder &&
                allyOrder.GetLong("until") > unix && allyOrder.GetString("wave") == wave &&
                ally.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) <= Reach * Reach).Length > 0;

        var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), entity.Pos.Dimension);
        var target = supported ? FindTarget(entity, anchor, order) : null;
        if (target == null)
        {
            attempts.Remove(entity.EntityId);
            return;
        }
        var blocks = entity.World.BlockAccessor;
        int blockId = blocks.GetBlock(target, BlockLayersAccess.Solid).Id;
        if (!attempts.TryGetValue(entity.EntityId, out var existing) ||
            !existing.Target.Equals(target) || existing.BlockId != blockId)
        {
            attempts[entity.EntityId] = new Attempt(target, blockId, now);
            return;
        }
        if (now - existing.Started <= 4000) return;
        attempts.Remove(entity.EntityId);
        BreakTarget(entity, blocks, target, blockId);
    }

    private BlockPos? FindTarget(Entity entity, BlockPos anchor, ITreeAttribute order)
    {
        var origin = entity.Pos.AsBlockPos;
        var blocks = entity.World.BlockAccessor;
        string uid = order.GetString("target");
        var focus = waves.PrimaryBlock(order);
        if (focus != null && CanBreak(entity, order, blocks.GetBlock(focus, BlockLayersAccess.Solid)) &&
            CanReach(entity.World, entity.Pos.XYZ, focus)) return focus;
        BlockPos? best = null;
        double nearest = Reach * Reach;
        for (int x = -Reach; x <= Reach; x++)
        for (int z = -Reach; z <= Reach; z++)
        for (int y = -Reach; y <= Reach; y++)
        {
            var pos = origin.AddCopy(x, y, z);
            if (!regions.IsRaidTarget(uid, anchor, pos) || !RustRaids.Loaded(blocks, pos)) continue;
            double distance = entity.Pos.XYZ.SquareDistanceTo(pos.X + .5, pos.InternalY + .5, pos.Z + .5);
            if (distance > nearest) continue;
            var block = blocks.GetBlock(pos, BlockLayersAccess.Solid);
            if (focus != null && entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey) > 0 &&
                Strongholds.PointOfInterest(block) is not (null or "door")) continue;
            if (!CanBreak(entity, order, block) ||
                !CanReach(entity.World, entity.Pos.XYZ, pos))
                continue;
            best = pos;
            nearest = distance;
        }
        return best;
    }

    internal static bool CanBreak(Entity entity, ITreeAttribute order, Block block) =>
        CanBreak(block, entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey),
            RustOutposts.ActorFaction(order), order.GetBool("breakWood"));

    internal static bool CanBreak(Block block, int tier, RaidFaction faction, bool breakWood)
    {
        if (block.Id == 0 || block.Resistance < 0) return false;
        string? point = Strongholds.PointOfInterest(block);
        if (tier == 0) return block.LightHsv[2] > 0;
        if (faction != RaidFaction.Rust) return point != null;
        if (block.BlockMaterial == EnumBlockMaterial.Wood || point == "trunk") return breakWood;
        return point is not (null or "door" or "light");
    }

    internal static bool CanReach(IWorldAccessor world, Vec3d feet, BlockPos target)
    {
        var aim = RustRaids.Center(target).AddCopy(0, .5, 0);
        return feet.SquareDistanceTo(aim) <= Reach * Reach &&
            ClearStrike(world, feet.AddCopy(0, .65, 0), aim, target);
    }

    internal static bool ClearStrike(IWorldAccessor world, Vec3d from, Vec3d to, BlockPos? target = null)
    {
        BlockSelection? hit = null;
        EntitySelection? ignored = null;
        var blocks = world.BlockAccessor;
        world.RayTraceForSelection(from, to, ref hit, ref ignored,
            (at, block) => block.GetCollisionBoxes(blocks, at) is { Length: > 0 }, _ => false);
        return hit == null || target != null && hit.Position.Equals(target);
    }

    private static void BreakTarget(Entity attacker, IBlockAccessor blocks, BlockPos target, int blockId)
    {
        var block = blocks.GetBlock(target, BlockLayersAccess.Solid);
        bool litBloomery = blocks.GetBlockEntity(target) is BlockEntityBloomery { IsBurning: true } ||
            (block.Code?.Path.StartsWith("bloomerychimney-", StringComparison.Ordinal) == true &&
                blocks.GetBlockEntity(target.DownCopy()) is BlockEntityBloomery { IsBurning: true });
        RaidTestHistory.BreakBlock(attacker, blocks, target);
        if (litBloomery && blocks.GetBlock(target, BlockLayersAccess.Solid).Id != blockId)
            attacker.Ignite();
    }
}
