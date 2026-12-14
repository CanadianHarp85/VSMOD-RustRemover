using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class InfantryCompanions : ModSystem
{
    private const string PendingKey = "rustremover.infantry-companion-pending";
    private static readonly AssetLocation ScarabCode = new("retrotale:red-scarab");
    private static readonly Cuboidf Clearance = new(-1.1f, 0, -1.1f, 1.1f, .5f, 1.1f);
    private static readonly int[] VerticalOffsets = [0, -1, 1, -2, 2];
    private readonly Dictionary<long, Entity> pending = new();

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        api.Event.OnEntitySpawn += entity =>
        {
            if (!GetsCompanion(entity.Code) || entity.Attributes.HasAttribute(PendingKey)) return;
            entity.Attributes.SetBool(PendingKey, true);
            Pending(entity);
        };
        api.Event.OnEntityLoaded += Pending;
        api.Event.OnEntityDespawn += (entity, _) => pending.Remove(entity.EntityId);
        // Resolve after the parent and the rest of its spawn group enter the world.
        api.Event.RegisterGameTickListener(_ => SpawnPending(api.World), 1000);
    }

    internal static bool GetsCompanion(AssetLocation? code) =>
        code == EntityLogimar.CodeId || code == ScarabCode;

    private void Pending(Entity entity)
    {
        if (GetsCompanion(entity.Code) && entity.Attributes.GetBool(PendingKey))
            pending[entity.EntityId] = entity;
    }

    private void SpawnPending(IServerWorldAccessor world)
    {
        if (pending.Count == 0 || world.GetEntityType(EntityInfantrybug.CodeId) is not { } properties) return;
        foreach (var (id, parent) in pending.ToArray())
        {
            if (!parent.Alive || !parent.Attributes.GetBool(PendingKey))
            {
                pending.Remove(id);
                continue;
            }
            if (parent.State != EnumEntityState.Active || parent.Teleporting || FindSite(parent) is not { } site) continue;
            parent.Attributes.SetBool(PendingKey, false);
            pending.Remove(id);
            EntityInfantrybug.SpawnAlongside(parent, properties, site);
        }
    }

    private static Vec3d? FindSite(Entity parent)
    {
        var world = parent.World;
        var blocks = world.BlockAccessor;
        var origin = parent.Pos.AsBlockPos;
        bool airborne = parent.Code == ScarabCode;
        for (int radius = airborne ? 1 : 3; radius <= 5; radius++)
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(z)) != radius) continue;
            var candidate = origin.AddCopy(x, 0, z);
            if (!RustRaids.Loaded(blocks, candidate)) continue;
            foreach (int y in VerticalOffsets)
            {
                if (CanStand(parent, candidate.AddCopy(0, y, 0)) is { } near) return near;
            }
            if (!airborne) continue;
            candidate.Y = blocks.GetTerrainMapheightAt(candidate) + 1;
            if (candidate.Y <= origin.Y &&
                CanStand(parent, candidate) is { } below) return below;
        }
        return null;
    }

    private static Vec3d? CanStand(Entity parent, BlockPos feet)
    {
        var world = parent.World;
        var blocks = world.BlockAccessor;
        if (!RustRaids.Walkable(blocks, feet, false)) return null;
        for (int x = -1; x <= 1; x++)
        for (int z = -1; z <= 1; z++)
            if (!RustRaids.Loaded(blocks, feet.AddCopy(x, 0, z))) return null;

        var position = RustRaids.Center(feet);
        if (world.CollisionTester.IsColliding(blocks, Clearance, position, false) ||
            world.GetNearestEntity(position, 1.6f, 1.2f, candidate => candidate.Alive &&
                candidate.Pos.Dimension == feet.dimension && candidate.Pos.XYZ.SquareDistanceTo(position) < 1.6 * 1.6) != null)
            return null;
        return position;
    }
}
