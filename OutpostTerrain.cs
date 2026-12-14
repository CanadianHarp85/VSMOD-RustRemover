using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

internal sealed class OutpostTerrain(ICoreServerAPI api)
{
    internal const int Size = GlobalConstants.ChunkSize;
    private const string PlayerEditKey = "rustremover.outpost-player-edit";
    private IBlockAccessor Blocks => api.World.BlockAccessor;

    internal void RecordPlayerEdit(BlockPos? pos)
    {
        if (pos?.dimension != 0 || Blocks.GetChunkAtBlockPos(pos) is not IServerChunk chunk ||
            chunk.GetServerModdata(PlayerEditKey) != null) return;
        chunk.SetServerModdata(PlayerEditKey, [1]);
        chunk.MarkModified();
    }

    internal bool IsUntouched(int cx, int cz)
    {
        int x = cx * Size, z = cz * Size;
        var low = new BlockPos(x, 0, z, 0);
        var high = new BlockPos(x + Size - 1, Blocks.MapSizeY - 1, z + Size - 1, 0);
        if (!Blocks.IsValidPos(low) || !Blocks.IsValidPos(high) ||
            api.WorldManager.LandClaims.Any(claim => claim.Intersects(new Cuboidi(low, high)))) return false;
        for (int y = 0; y < Blocks.MapSizeY; y += Size)
        {
            var chunk = Blocks.GetChunkAtBlockPos(new BlockPos(x, y, z, 0));
            if (chunk is not IServerChunk { BlocksPlaced: 0, BlocksRemoved: 0 } serverChunk ||
                serverChunk.GetServerModdata(PlayerEditKey) != null) return false;
        }
        bool ruin = false;
        Blocks.WalkStructures(low, high, structure =>
        {
            if (!ruin && (structure.Code?.Contains("ruin", StringComparison.OrdinalIgnoreCase) == true ||
                structure.Group?.Contains("ruin", StringComparison.OrdinalIgnoreCase) == true))
                ruin = IsShallowRuin(structure.Location, x, z);
        });
        return !ruin;
    }

    private bool IsShallowRuin(Cuboidi ruin, int startX, int startZ)
    {
        for (int x = Math.Max(startX, ruin.X1); x <= Math.Min(startX + Size - 1, ruin.X2); x++)
        for (int z = Math.Max(startZ, ruin.Z1); z <= Math.Min(startZ + Size - 1, ruin.Z2); z++)
        {
            var sample = new BlockPos(x, 0, z, 0);
            if (ruin.Y2 >= Blocks.GetTerrainMapheightAt(sample) - 20) return true;
        }
        return false;
    }

    internal BlockPos? FindFoundation(int cx, int cz, RaidFaction faction)
    {
        if (!IsUntouched(cx, cz)) return null;
        var center = new BlockPos(cx * Size + Size / 2, 0, cz * Size + Size / 2, 0);
        center.Y = Blocks.GetTerrainMapheightAt(center);
        if (center.Y + 8 >= Blocks.MapSizeY || center.Y < 4) return null;
        int extent = faction == RaidFaction.Void ? 14 : 12;
        for (int x = -extent; x <= extent; x++)
        for (int z = -extent; z <= extent; z++)
        {
            var at = center.AddCopy(x, 0, z);
            at.Y = Blocks.GetTerrainMapheightAt(at);
            if (Math.Abs(at.Y - center.Y) > 3 || Blocks.GetBlock(at.UpCopy(), BlockLayersAccess.Fluid).Id != 0 ||
                faction == RaidFaction.Void && at.Y < VoidOutpostShafts.MinimumSurface)
                return null;
        }
        return center;
    }

    internal bool Build(BlockPos center, int stage, RaidFaction faction)
    {
        int cx = center.X / Size, cz = center.Z / Size;
        if (!IsUntouched(cx, cz)) return false;
        bool machine = faction == RaidFaction.Machine;
        bool rust = faction == RaidFaction.Rust;
        bool insect = faction == RaidFaction.Insect;
        bool fungal = faction == RaidFaction.Fungal;
        bool haunting = faction == RaidFaction.Haunted;
        int light = Id(faction switch
        {
            RaidFaction.Machine => "outpost-iron-corroded",
            RaidFaction.Insect or RaidFaction.Fungal => "outpost-nest-earth",
            RaidFaction.Haunted => "outpost-duskwood-planks",
            RaidFaction.Temporal => "outpost-temporal-stone",
            RaidFaction.Void => "outpost-void-shale",
            _ => "outpost-timber"
        }, "rustremover");
        int reinforced = faction switch
        {
            RaidFaction.Machine => Id("outpost-iron-riveted", "rustremover"),
            RaidFaction.Insect or RaidFaction.Fungal => Id("outpost-nest-hardened", "rustremover"),
            RaidFaction.Haunted => Id("outpost-duskwood-timber", "rustremover"),
            RaidFaction.Temporal => Id("outpost-temporal-inlay", "rustremover"),
            RaidFaction.Void => Id("outpost-void-brick", "rustremover"),
            _ => light
        };
        int floor = rust || haunting ? Id("packeddirt") : light;
        int forestFloor = insect || fungal ? Id("outpost-nest-forestfloor", "rustremover") : 0;
        int leaves = insect ? Id("outpost-nest-leaves", "rustremover") : 0;
        int supports = insect ? Id("outpost-timber", "rustremover") : 0;
        if (floor == 0 || light == 0 || reinforced == 0 ||
            (insect || fungal) && forestFloor == 0 || insect && (leaves == 0 || supports == 0)) return false;
        int roof = insect || fungal ? forestFloor : faction == RaidFaction.Temporal ? reinforced : light;
        int surface = insect ? reinforced : floor;
        if (stage == 1)
        {
            Level(center, 5, floor, surface);
            Hut(center, 4, 3, light, roof);
            if (insect)
            {
                DressNest(center, 4, 3, supports, leaves);
                for (int x = -5; x <= 5; x++)
                for (int z = -5; z <= 5; z++)
                    if (Math.Abs(x) == 5 || Math.Abs(z) == 5) Set(center, x, 0, z, forestFloor);
            }
            if (rust) PlaceEntranceDefenses(center, 4);
        }
        else
        {
            int radius = stage == 2 ? 8 : 11;
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++)
            {
                if (Math.Abs(x) != radius && Math.Abs(z) != radius) continue;
                var at = center.AddCopy(x, 0, z);
                Level(at, 0, floor, surface);
                bool door = z == -radius && Math.Abs(x) <= 1;
                string side = Math.Abs(z) == radius ? (z < 0 ? "north" : "south") : (x < 0 ? "west" : "east");
                int lowerWall = rust ? Id("outpost-palisade-" + side, "rustremover") : stage == 2 || insect ? light : reinforced;
                int height = stage == 2 ? 2 : 4;
                for (int y = 1; y <= height; y++)
                {
                    int material = y == 1 ? lowerWall : stage == 2 ? light : reinforced;
                    if (insect)
                    {
                        bool post = Math.Abs(x) == radius && Math.Abs(z) == radius ||
                            z == -radius && Math.Abs(x) == 2;
                        material = post ? supports : y == height && (x + z) % 4 == 0 ? leaves
                            : y >= 3 ? reinforced : light;
                    }
                    Set(at, 0, y, 0, door && y <= 3 ? 0 : material);
                }
                if (insect) Set(at, 0, height + 1, 0, forestFloor);
            }
            if (rust) PlaceEntranceDefenses(center, radius);
            if (stage == 3)
            {
                // Leave the old fence as the internal line around the keep.
                foreach (int x in new[] { -7, 7 })
                foreach (int z in new[] { -6, 6 })
                {
                    var shed = center.AddCopy(x, 0, z);
                    Level(shed, 2, floor, surface);
                    Hut(shed, 2, 2, light, roof);
                    if (insect) DressNest(shed, 2, 2, supports, leaves);
                }
                Hut(center, 4, 4, insect ? light : reinforced, roof);
                if (machine) Level(center.AddCopy(0, 0, 6), 1, floor);
                else if (insect)
                {
                    DressNest(center, 4, 4, supports, leaves);
                    Level(center.AddCopy(0, 0, 7), 2, floor, forestFloor);
                }
            }
        }
        if (fungal) PlantFungalBeds(center, stage);
        if (faction == RaidFaction.Void && stage >= 2) VoidOutpostShafts.Excavate(api, center, stage, reinforced);
        return true;
    }

    private void PlantFungalBeds(BlockPos center, int stage)
    {
        int rotpile = Id("rotpile", "rustremover");
        if (rotpile == 0) return;
        int mushroom = Id("mushroom-blacktrumpet-normal");
        foreach (int x in new[] { -5, 5 })
        foreach (int z in stage switch { 1 => new[] { -2, 0, 2 }, 2 => new[] { 5, 7 }, _ => new[] { -3, 3 } })
        {
            var bed = center.AddCopy(x, 0, z);
            var above = bed.UpCopy();
            if (Blocks.GetBlockEntity(bed) != null || Blocks.GetBlock(above, BlockLayersAccess.Solid).Id != 0 ||
                Blocks.GetBlock(above, BlockLayersAccess.Fluid).Id != 0) continue;
            BlockEntityRotpile.Place(Blocks, bed, rotpile);
            if (mushroom > 0 && (z & 1) == (x > 0 ? 1 : 0)) Set(bed, 0, 1, 0, mushroom);
        }
    }

    private void DressNest(BlockPos center, int radius, int height, int supports, int leaves)
    {
        foreach (int x in new[] { -radius, radius })
        {
            for (int z = -radius + 1; z < radius; z += 2) Set(center, x, height, z, leaves);
            foreach (int z in new[] { -radius, radius })
            for (int y = 1; y <= height; y++) Set(center, x, y, z, supports);
        }
        for (int x = -radius + 1; x < radius; x += 2) Set(center, x, height, radius, leaves);
    }

    private void PlaceEntranceDefenses(BlockPos center, int radius)
    {
        int stakes = Id("outpost-stakes-north", "rustremover");
        int palisade = Id("outpost-palisade-north", "rustremover");
        foreach (int x in new[] { -3, -2, 2, 3 })
        {
            Set(center, x, 1, -radius, palisade);
            var outside = center.AddCopy(x, 0, -radius - 1);
            Set(outside, 0, 0, 0, Id("packeddirt"));
            Set(outside, 0, 1, 0, stakes);
        }
    }

    private void Level(BlockPos center, int radius, int floor, int surface = 0)
    {
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            for (int y = -2; y < 0; y++) Set(center, x, y, z, floor);
            Set(center, x, 0, z, surface == 0 ? floor : surface);
            for (int y = 1; y <= 6; y++) Set(center, x, y, z, 0);
        }
    }

    private void Hut(BlockPos center, int radius, int height, int wall, int roof)
    {
        for (int x = -radius; x <= radius; x++)
        for (int z = -radius; z <= radius; z++)
        {
            for (int y = 1; y <= height; y++)
            {
                bool rim = Math.Abs(x) == radius || Math.Abs(z) == radius;
                bool doorway = Math.Abs(x) <= (radius >= 4 ? 1 : 0) && z == -radius && y <= (height >= 4 ? 3 : 2);
                Set(center, x, y, z, rim && !doorway ? wall : 0);
            }
            Set(center, x, height + 1, z, roof);
        }
    }

    internal void ClearTreesAndCoverCaves(int cx, int cz, bool cover)
    {
        if (!IsUntouched(cx, cz)) return;
        int packed = Id("packeddirt");
        for (int x = cx * Size; x < (cx + 1) * Size; x++)
        for (int z = cz * Size; z < (cz + 1) * Size; z++)
        {
            var at = new BlockPos(x, 0, z, 0);
            int terrain = Blocks.GetTerrainMapheightAt(at);
            for (int y = Math.Max(0, terrain - 3); y < Blocks.MapSizeY; y++)
            {
                at.Y = y;
                var block = Blocks.GetBlock(at, BlockLayersAccess.Solid);
                if (block.Code?.Path is { } code && (code.StartsWith("log-", StringComparison.Ordinal) ||
                    code.StartsWith("leaves-", StringComparison.Ordinal) || code.StartsWith("leavesbranchy-", StringComparison.Ordinal)))
                    Blocks.SetBlock(0, at);
            }
            if (!cover || packed == 0 || terrain < 4 || terrain + 1 >= Blocks.MapSizeY) continue;
            // Darken exposed apertures while leaving their lower two blocks open.
            for (int y = Math.Max(1, terrain - 8); y <= terrain - 3; y++)
            {
                at.Y = y;
                if (Enumerable.Range(0, 3).Any(i => Blocks.GetBlock(at.UpCopy(i)).Id != 0 ||
                    Blocks.GetBlock(at.UpCopy(i), BlockLayersAccess.Fluid).Id != 0) ||
                    !Blocks.GetBlock(at.UpCopy(3)).SideSolid[BlockFacing.DOWN.Index]) continue;
                if (BlockFacing.HORIZONTALS.Any(face =>
                {
                    var opening = at.AddCopy(face);
                    return RustRaids.Loaded(Blocks, opening) && Blocks.GetRainMapHeightAt(opening) < opening.Y;
                })) Blocks.SetBlock(packed, at.UpCopy(2));
            }
        }
    }

    private int Id(string path, string domain = "game") => api.World.GetBlock(new AssetLocation(domain, path))?.Id ?? 0;
    private void Set(BlockPos pos, int x, int y, int z, int id) => Blocks.SetBlock(id, pos.AddCopy(x, y, z));
}
