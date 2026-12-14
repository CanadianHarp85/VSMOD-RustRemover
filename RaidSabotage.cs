using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class RaidSabotage : ModSystem
{
    private const int Reach = 3;
    private readonly Dictionary<long, Attempt> attempts = new();
    private readonly Dictionary<long, Entity> raiders = new();

    private sealed record Attempt(BlockPos Target, int BlockId, long Started);

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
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
        if (entity.Code != RustRaids.TamerCode && entity.Code != EntityRustmoose.CodeId && entity.Code != EntityRadopo.CodeId && entity.Code != EntityLogimar.CodeId &&
            entity.Code != PriestRifts.PriestCode && entity.Code != Infiltration.Code &&
            entity.Attributes.GetTreeAttribute(RustRaids.RaidKey) is { } order && !order.GetBool("wolf"))
            raiders[entity.EntityId] = entity;
    }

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

        int tier = entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey);
        var wave = order.GetString("wave");
        bool supported = tier == 0 && !string.IsNullOrEmpty(wave) &&
            entity.World.GetEntitiesAround(entity.Pos.XYZ, Reach, Reach, ally =>
                ally.Alive && ally.Pos.Dimension == entity.Pos.Dimension &&
                ally.WatchedAttributes.GetInt(RustRaids.UnitTierKey) >= 1 &&
                ally.Attributes.GetTreeAttribute(RustRaids.RaidKey) is { } allyOrder &&
                allyOrder.GetLong("until") > unix && allyOrder.GetString("wave") == wave &&
                ally.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ) <= Reach * Reach).Length > 0;

        var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), entity.Pos.Dimension);
        var target = FindTarget(entity, anchor, tier, order.GetBool("breakWood"), supported);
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

    private static BlockPos? FindTarget(Entity entity, BlockPos anchor, int tier, bool breakWood, bool supported)
    {
        if (tier == 0 && !supported) return null;
        var origin = entity.Pos.AsBlockPos;
        var blocks = entity.World.BlockAccessor;
        BlockPos? best = null;
        double nearest = Reach * Reach;
        for (int x = -Reach; x <= Reach; x++)
        for (int z = -Reach; z <= Reach; z++)
        for (int y = -Reach; y <= Reach; y++)
        {
            var pos = origin.AddCopy(x, y, z);
            if (Math.Abs(pos.X - anchor.X) > 7 || Math.Abs(pos.Z - anchor.Z) > 7 ||
                Math.Abs(pos.Y - anchor.Y) > 2 || !RustRaids.Loaded(blocks, pos)) continue;
            double distance = entity.Pos.XYZ.SquareDistanceTo(pos.X + .5, pos.InternalY + .5, pos.Z + .5);
            if (distance > nearest || !CanBreak(blocks.GetBlock(pos, BlockLayersAccess.Solid), tier, breakWood, supported))
                continue;
            best = pos;
            nearest = distance;
        }
        return best;
    }

    private static bool CanBreak(Block block, int tier, bool breakWood, bool supported)
    {
        string? point = Strongholds.PointOfInterest(block);
        if (tier == 0) return supported && block.LightHsv[2] > 0;
        if (point == "bloomery") return true;
        return breakWood && (block.BlockMaterial == EnumBlockMaterial.Wood || point == "trunk");
    }

    private static void BreakTarget(Entity attacker, IBlockAccessor blocks, BlockPos target, int blockId)
    {
        var block = blocks.GetBlock(target, BlockLayersAccess.Solid);
        bool litBloomery = blocks.GetBlockEntity(target) is BlockEntityBloomery { IsBurning: true } ||
            (block.Code?.Path.StartsWith("bloomerychimney-", StringComparison.Ordinal) == true &&
                blocks.GetBlockEntity(target.DownCopy()) is BlockEntityBloomery { IsBurning: true });
        blocks.BreakBlock(target, null);
        if (litBloomery && blocks.GetBlock(target, BlockLayersAccess.Solid).Id != blockId)
            attacker.Ignite();
    }
}
