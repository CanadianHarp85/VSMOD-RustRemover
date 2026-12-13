using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class PriestRifts : ModSystem
{
    internal static readonly AssetLocation PriestCode = new("rustremover:drifter-priest");
    private const string SaveKey = "rustremover.priest-rifts";
    private const long SpawnCooldown = 12 * 60_000;
    private const int RiftCap = 2;
    private ICoreServerAPI api = null!;
    private ModSystemRifts? rifts;
    private State state = new(0, []);

    private sealed record Portal(int Id, double X, double Y, double Z, double Opened);
    private sealed record State(long LastSpawn, List<Portal> Portals);

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        rifts = api.ModLoader.GetModSystem<ModSystemRifts>();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
    }

    internal bool CanSpawn(int tier, long now) =>
        tier >= 4 && rifts?.riftsById != null && now - state.LastSpawn >= SpawnCooldown && ActiveCount() < RiftCap;

    internal void RecordSpawn(long now) => state = state with { LastSpawn = now };

    internal bool TrySacrifice(Entity priest, long now)
    {
        if (priest.Code != PriestCode || !priest.Alive ||
            priest.Attributes.GetTreeAttribute(RustRaids.RaidKey) is not { } order ||
            order.GetLong("until") <= now || order.GetInt("dimension") != priest.Pos.Dimension ||
            rifts?.riftsById == null || ActiveCount() >= RiftCap) return false;

        var anchor = new BlockPos(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), priest.Pos.Dimension);
        var at = priest.Pos.AsBlockPos;
        if (priest.Pos.XYZ.SquareDistanceTo(RustRaids.Center(anchor)) > 16 ||
            !RustRaids.Walkable(api.World.BlockAccessor, at, false)) return false;

        double opened = api.World.Calendar.TotalHours;
        int id;
        do id = rifts.NextRiftId;
        while (rifts.riftsById.ContainsKey(id));
        var position = priest.Pos.XYZ.AddCopy(0, 1.3, 0);
        var rift = new Rift
        {
            RiftId = id,
            Position = position,
            Size = 2.3f,
            Visible = true,
            SpawnedTotalHours = opened,
            DieAtTotalHours = opened + 2
        };
        rifts.riftsById.Add(id, rift);
        state.Portals.Add(new Portal(id, position.X, position.Y, position.Z, opened));
        priest.Die(EnumDespawnReason.Death);
        rifts.BroadCastRifts();
        api.World.PlaySoundAt(new AssetLocation("game:sounds/effect/translocate-breakdimension"),
            position.X, position.Y, position.Z, null, false, 32, 1);
        api.World.SpawnParticles(new SimpleParticleProperties(24, 40, ColorUtil.ToRgba(255, 175, 56, 39),
            position.AddCopy(-.3, -.5, -.3), position.AddCopy(.3, .35, .3), new Vec3f(-2, .4f, -2),
            new Vec3f(2, 3, 2), .6f, .25f, .11f, .22f, EnumParticleModel.Quad));
        return true;
    }

    private int ActiveCount()
    {
        if (rifts?.riftsById == null) return 0;
        double now = api.World.Calendar.TotalHours;
        state.Portals.RemoveAll(portal => !rifts.riftsById.TryGetValue(portal.Id, out var live) ||
            live.Size <= 0 || live.DieAtTotalHours <= now || live.SpawnedTotalHours != portal.Opened ||
            live.Position is not { } pos || pos.X != portal.X || pos.Y != portal.Y || pos.Z != portal.Z);
        return state.Portals.Count;
    }

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } bytes) return;
        try
        {
            if (JsonSerializer.Deserialize<State>(bytes) is { Portals: not null } saved) state = saved;
        }
        catch (JsonException error)
        {
            api.Logger.Warning("[rustremover] Could not load Priest rift state: {0}", error.Message);
        }
    }

    private void Save() => api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(state));
}
