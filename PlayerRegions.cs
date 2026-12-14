using System.Text.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class PlayerRegions : ModSystem
{
    private const string SaveKey = "rustremover.player-regions";
    private const double SecondsPerDay = 86_400;
    private readonly Queue<(string Uid, double Due)> refreshes = new();
    private Dictionary<string, List<Survey>> surveys = new();
    private readonly Dictionary<string, HashSet<Column>> regions = new();
    private readonly Dictionary<Column, int> occupancy = new();
    private ICoreServerAPI api = null!;
    private Strongholds strongholds = null!;
    private RoomRegistry? rooms;
    private ModSystemRifts? rifts;
    private long? lastNoon;

    public readonly record struct Column(int X, int Z, int Dimension)
    {
        internal Column(BlockPos pos) : this(pos.X, pos.Z, pos.dimension) { }
    }

    private sealed record Survey(Strongholds.Site Origin, Column[] Footprint);

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        strongholds = api.ModLoader.GetModSystem<Strongholds>();
        rooms = api.ModLoader.GetModSystem<RoomRegistry>();
        rifts = api.ModLoader.GetModSystem<ModSystemRifts>();
        if (rifts != null) rifts.OnTrySpawnRift += PreventNaturalRift;
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += Save;
        api.Event.RegisterGameTickListener(_ => UpdateSchedule(api.World.Calendar.TotalDays), 50);
    }

    // Optional integration for other mods. Only call this when selecting a natural spawn site.
    public bool BlocksNaturalRift(BlockPos pos) => occupancy.ContainsKey(new Column(pos));

    internal bool HasSnapshot(string uid) => regions.ContainsKey(uid);

    internal double DistanceToRegionInChunks(string uid, int cx, int cz, int dimension)
    {
        if (!regions.TryGetValue(uid, out var region)) return double.PositiveInfinity;
        return Math.Sqrt(region.Where(column => column.Dimension == dimension).Select(column =>
        {
            double dx = column.X / Vintagestory.API.Config.GlobalConstants.ChunkSize - cx;
            double dz = column.Z / Vintagestory.API.Config.GlobalConstants.ChunkSize - cz;
            return dx * dx + dz * dz;
        }).DefaultIfEmpty(double.PositiveInfinity).Min());
    }

    internal bool Contains(string uid, BlockPos pos) =>
        regions.TryGetValue(uid, out var region) && region.Contains(new Column(pos));

    internal bool IsRaidTarget(string uid, BlockPos anchor, BlockPos pos) =>
        pos.dimension == anchor.dimension && (regions.TryGetValue(uid, out var region)
            ? region.Contains(new Column(pos))
            : Math.Abs(pos.X - anchor.X) <= 7 && Math.Abs(pos.Z - anchor.Z) <= 7 &&
              Math.Abs(pos.Y - anchor.Y) <= 2);

    private void PreventNaturalRift(BlockPos pos, ref EnumHandling handling)
    {
        if (BlocksNaturalRift(pos)) handling = EnumHandling.PreventSubsequent;
    }

    private void UpdateSchedule(double days)
    {
        long noon = (long)Math.Floor(days - .5);
        if (lastNoon == null) lastNoon = noon - (days - (noon + .5) <= 2 / SecondsPerDay ? 1 : 0);
        if (noon != lastNoon)
        {
            lastNoon = noon;
            refreshes.Clear();
            double due = (noon + .5) * SecondsPerDay;
            foreach (string uid in strongholds.KnownPlayers.Concat(api.World.AllOnlinePlayers.Select(player => player.PlayerUID))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                refreshes.Enqueue((uid, due));
                due += 2;
            }
        }
        double now = days * SecondsPerDay;
        while (refreshes.TryPeek(out var next) && next.Due <= now)
        {
            refreshes.Dequeue();
            Refresh(next.Uid);
        }
    }

    internal void Refresh(string uid) =>
        RefreshSurveys(uid, api.ModLoader.GetModSystem<RaidTestHistory>()?.ActiveAnchor(uid));

    internal void RefreshForTest(string uid, Strongholds.Site anchor) => RefreshSurveys(uid, anchor);

    private void RefreshSurveys(string uid, Strongholds.Site? testAnchor)
    {
        var previous = surveys.GetValueOrDefault(uid)?.ToDictionary(survey => survey.Origin);
        var next = new List<Survey>();
        var origins = strongholds.RegionSites(uid);
        if (testAnchor != null) origins = origins.Append(testAnchor).Distinct();
        foreach (var site in origins)
        {
            var origin = site.Position();
            if (RustRaids.Loaded(api.World.BlockAccessor, origin))
            {
                var footprint = Scan(origin);
                if (site == testAnchor) footprint.Add(new Column(origin));
                next.Add(new Survey(site, footprint.ToArray()));
            }
            else if (previous?.TryGetValue(site, out var unchanged) == true)
                next.Add(unchanged);
        }
        if (next.Count == 0) surveys.Remove(uid);
        else surveys[uid] = next;
        Replace(uid, Expand(next.SelectMany(survey => survey.Footprint)));
    }

    private HashSet<Column> Scan(BlockPos origin)
    {
        var result = new HashSet<Column>();
        var seenRooms = new HashSet<Room>();
        var blocks = api.World.BlockAccessor;
        AddRoom(origin);
        for (int x = -5; x <= 5; x++)
        for (int z = -5; z <= 5; z++)
        for (int y = -2; y <= 2; y++)
        {
            var at = origin.AddCopy(x, y, z);
            if (!RustRaids.Loaded(blocks, at) || Strongholds.PointOfInterest(blocks.GetBlock(at)) is not
                ("bed" or "anvil" or "bloomery" or "resonator" or "vessel" or "chest" or "trunk" or "beacon"
                 or "quern" or "forge" or "oven" or "fruitpress" or "armorstand")) continue;
            result.Add(new Column(at));
            AddRoom(at);
        }
        foreach (var stand in api.World.GetEntitiesAround(RustRaids.Center(origin), 8, 3,
            entity => entity.Pos.Dimension == origin.dimension && Strongholds.IsArmorStand(entity)))
        {
            var at = stand.Pos.AsBlockPos;
            if (Math.Abs(at.X - origin.X) > 5 || Math.Abs(at.Z - origin.Z) > 5 ||
                Math.Abs(at.Y - origin.Y) > 2 || !RustRaids.Loaded(blocks, at)) continue;
            result.Add(new Column(at));
            AddRoom(at);
        }
        return result;

        void AddRoom(BlockPos at)
        {
            var air = blocks.GetBlock(at, BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index] ? at.UpCopy() : at;
            if (!RustRaids.Loaded(blocks, air) ||
                rooms?.GetRoomForPosition(air) is not { ExitCount: 0, AnyChunkUnloaded: 0 } room ||
                !seenRooms.Add(room)) return;
            var box = room.Location;
            var cell = air.Copy();
            for (int x = box.X1; x <= box.X2; x++)
            for (int z = box.Z1; z <= box.Z2; z++)
            for (int y = box.Y1; y <= box.Y2; y++)
            {
                cell.Set(x, y, z);
                if (!room.Contains(cell)) continue;
                result.Add(new Column(cell));
                break;
            }
        }
    }

    private static HashSet<Column> Expand(IEnumerable<Column> footprint)
    {
        var result = new HashSet<Column>();
        foreach (var column in footprint.Distinct())
        for (int x = -5; x <= 5; x++)
        for (int z = -5; z <= 5; z++)
            if (x * x + z * z <= 25)
                result.Add(new Column(column.X + x, column.Z + z, column.Dimension));
        return result;
    }

    private void Replace(string uid, HashSet<Column> next)
    {
        if (regions.TryGetValue(uid, out var prior))
            foreach (var column in prior)
            {
                if (occupancy[column] == 1) occupancy.Remove(column);
                else occupancy[column]--;
            }
        regions[uid] = next;
        foreach (var column in next) occupancy[column] = occupancy.GetValueOrDefault(column) + 1;
    }

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } bytes) return;
        try { surveys = JsonSerializer.Deserialize<Dictionary<string, List<Survey>>>(bytes) ?? new(); }
        catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load PlayerRegions: {0}", error.Message); }
        foreach (var (uid, entries) in surveys) Replace(uid, Expand(entries.SelectMany(entry => entry.Footprint)));
    }

    private void Save() => api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(surveys));

    public override void Dispose()
    {
        if (rifts != null) rifts.OnTrySpawnRift -= PreventNaturalRift;
    }
}
