using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class Strongholds : ModSystem
{
    private const string SaveKey = "rustremover.strongholds";
    private const int BeaconRadius = 16;
    private static readonly AssetLocation BeaconCode = new("rustremover:homebeacon");
    private readonly Dictionary<string, Dwell> dwell = new();
    private Dictionary<string, Home> homes = new();
    private ICoreServerAPI api = null!;
    private RoomRegistry? rooms;

    public sealed record Site(int X, int Y, int Z, int Dimension)
    {
        internal Site(BlockPos pos) : this(pos.X, pos.Y, pos.Z, pos.dimension) { }
        internal BlockPos Position() => new(X, Y, Z, Dimension);
    }

    public sealed record Evidence(Site Site, bool EnclosedRoom, bool NearbyTrunk, string[]? NearbyPoints = null);
    public sealed record Home(List<Evidence> Beacons, Evidence? Sleep = null, Evidence? Activity = null);
    private sealed record Dwell(Site Origin, long Started, bool Recorded = false);

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        rooms = api.ModLoader.GetModSystem<RoomRegistry>();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
        api.Event.DidPlaceBlock += OnPlace;
        api.Event.PlayerDisconnect += player => dwell.Remove(player.PlayerUID);
        api.Event.RegisterGameTickListener(Tick, 1000);
    }

    private void Load()
    {
        var data = api.WorldManager.SaveGame.GetData(SaveKey);
        if (data == null) return;
        try { homes = JsonSerializer.Deserialize<Dictionary<string, Home>>(data) ?? new(); }
        catch (JsonException exception)
        {
            api.Logger.Warning("[rustremover] Could not read stronghold data: {0}", exception.Message);
        }
    }

    private void Save() => api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(homes));

    private Home GetHome(string uid) => homes.TryGetValue(uid, out var home) ? home : homes[uid] = new Home([]);

    internal IEnumerable<string> KnownPlayers => homes.Keys;

    internal IEnumerable<Site> RegionSites(string uid)
    {
        if (!homes.TryGetValue(uid, out var home)) yield break;
        GetAnchor(uid); // Drop beacons whose loaded blocks have been removed.
        var sites = home.Beacons.Select(entry => entry.Site).Append(home.Sleep?.Site).Append(home.Activity?.Site);
        foreach (var site in sites.OfType<Site>().Distinct()) yield return site;
    }

    private void OnPlace(IServerPlayer player, int oldId, BlockSelection selection, ItemStack stack)
    {
        if (stack?.Collectible.Code == BeaconCode && selection?.Position is { } pos)
            RecordBeacon(player.PlayerUID, pos);
    }

    private void RecordBeacon(string uid, BlockPos pos)
    {
        if (api.World.BlockAccessor.GetBlock(pos).Code != BeaconCode) return;
        var site = new Site(pos);
        foreach (var home in homes.Values) home.Beacons.RemoveAll(entry => entry.Site == site);
        GetHome(uid).Beacons.Add(Inspect(pos));
    }

    internal Evidence? GetAnchor(string uid)
    {
        if (!homes.TryGetValue(uid, out var home)) return null;
        var blocks = api.World.BlockAccessor;
        home.Beacons.RemoveAll(entry =>
        {
            var pos = entry.Site.Position();
            return blocks.GetChunkAtBlockPos(pos) != null && blocks.GetBlock(pos).Code != BeaconCode;
        });
        return home.Beacons.LastOrDefault() ?? home.Sleep ?? home.Activity;
    }

    internal Site? GetRaidAnchor(string uid, Entity player) =>
        RegionSites(uid).Where(site => site.Dimension == player.Pos.Dimension)
            .MinBy(site => player.Pos.XYZ.SquareDistanceTo(site.X + .5, site.Y, site.Z + .5));

    private void Tick(float dt)
    {
        long now = api.World.ElapsedMilliseconds;
        foreach (var player in api.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            string uid = player.PlayerUID;
            if (player.ConnectionState != EnumClientState.Playing || player.WorldData.CurrentGameMode != EnumGameMode.Survival ||
                player.Entity is not { Alive: true, Teleporting: false } entity)
            {
                dwell.Remove(uid);
                continue;
            }
            if (entity.MountedOn is BlockEntityBed bed)
            {
                var home = GetHome(uid);
                if (home.Sleep?.Site != new Site(bed.Pos))
                    homes[uid] = home with { Sleep = Inspect(bed.Pos) };
                if (HasNearbyBeacon(bed.Pos))
                    entity.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Heal }, .1f * dt);
            }
            SampleActivity(uid, new Site(entity.Pos.AsBlockPos), now);
        }
    }

    private bool HasNearbyBeacon(BlockPos bed)
    {
        var blocks = api.World.BlockAccessor;
        foreach (var entry in homes.Values.SelectMany(home => home.Beacons))
        {
            var site = entry.Site;
            if (site.Dimension != bed.dimension) continue;
            double x = site.X - (double)bed.X, y = site.Y - (double)bed.Y, z = site.Z - (double)bed.Z;
            if (x * x + y * y + z * z > BeaconRadius * BeaconRadius) continue;
            var pos = site.Position();
            if (blocks.GetChunkAtBlockPos(pos) != null && blocks.GetBlock(pos).Code == BeaconCode) return true;
        }
        return false;
    }

    private void SampleActivity(string uid, Site site, long now)
    {
        if (!dwell.TryGetValue(uid, out var visit) || !InActivityArea(visit.Origin, site))
        {
            dwell[uid] = new Dwell(site, now);
            return;
        }
        if (visit.Recorded || now - visit.Started <= 180_000) return;
        dwell[uid] = visit with { Recorded = true };
        homes[uid] = GetHome(uid) with { Activity = Inspect(site.Position()) };
    }

    private static bool InActivityArea(Site origin, Site site) =>
        origin.Dimension == site.Dimension && site.X - (long)origin.X is >= -5 and < 5 &&
        site.Z - (long)origin.Z is >= -5 and < 5 && Math.Abs(site.Y - (long)origin.Y) <= 8;

    private Evidence Inspect(BlockPos pos)
    {
        var blocks = api.World.BlockAccessor;
        var points = new HashSet<string>(StringComparer.Ordinal);
        for (int x = -5; x <= 5; x++)
        for (int z = -5; z <= 5; z++)
        for (int y = -2; y <= 2; y++)
        {
            var at = pos.AddCopy(x, y, z);
            if (RustRaids.Loaded(blocks, at) && PointOfInterest(blocks.GetBlock(at)) is { } point)
                points.Add(point);
        }
        var roomPos = blocks.GetBlock(pos, BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index] ? pos.UpCopy() : pos;
        var room = roomPos.Y < blocks.MapSizeY ? rooms?.GetRoomForPosition(roomPos) : null;
        return new Evidence(new Site(pos), room is { ExitCount: 0, AnyChunkUnloaded: 0 },
            points.Contains("trunk"), points.Order(StringComparer.Ordinal).ToArray());
    }

    internal static string? PointOfInterest(Block block)
    {
        if (block.Code == BeaconCode) return "beacon";
        string path = block.Code?.Path ?? "";
        if (path.StartsWith("watermill", StringComparison.Ordinal)) return "mill";
        if (path.StartsWith("waterwheel", StringComparison.Ordinal)) return "waterwheel";
        if (path.StartsWith("bloomery", StringComparison.Ordinal)) return "bloomery";
        if (path.StartsWith("chest-trunk", StringComparison.Ordinal)) return "trunk";
        int separator = path.IndexOf('-');
        var family = separator < 0 ? path.AsSpan() : path.AsSpan(0, separator);
        return family switch
        {
            "resonator" => "resonator",
            "quern" => "quern",
            "forge" => "forge",
            "clayoven" or "oven" or "stove" => "oven",
            "fruitpress" or "fruitpresstop" => "fruitpress",
            "armorstand" or "armourstand" => "armorstand",
            "bed" => "bed",
            "door" or "irondoor" or "metaldoor" => "door",
            "trunk" => "trunk",
            "anvil" => "anvil",
            "storagevessel" => "vessel",
            "chest" or "labeledchest" or "reedchest" or "stationarybasket" => "chest",
            "crate" or "woodencrate" => "crate",
            _ => block.LightHsv[2] > 0 ? "light" : null
        };
    }

    internal static bool IsLivestock(Entity entity) =>
        entity.Alive && entity.Code is { Domain: "game" } code &&
        code.Path.Split('-', 2)[0] is "chicken" or "sheep" or "bighorn" or "pig" or "goat" or "cattle" or "cow";

    internal static bool IsArmorStand(Entity entity) => entity is EntityArmorStand;
}
