using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class HauntedTrees : ModSystem
{
    private ICoreServerAPI api = null!;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        server.RegisterTreeGenerator(new AssetLocation("game:reachingpine"), new TreeGenerator(GrowReachingPine));
        server.RegisterTreeGenerator(new AssetLocation("game:weepingduskwood"), new TreeGenerator(GrowWeepingDuskwood));
    }

    private void GrowReachingPine(IBlockAccessor blocks, BlockPos origin, TreeGenParams parameters, IRandom random)
    {
        int height = Math.Max(12, (int)((36 + random.NextInt(7)) * parameters.size));
        int trunk = BlockId("rustremover:reachingpinelog");
        int needles = BlockId("game:leaves-grown-reachingpine");
        int branchy = BlockId("game:leavesbranchy-grown-reachingpine");
        if (!TryGrowTrunk(blocks, origin, height, height, trunk, "reachingpine"))
            return;

        int crownBase = height / 2;
        for (int y = crownBase; y <= height; y++)
        {
            int radius = Math.Clamp((height - y) / 5 + (y % 3 == 0 ? 1 : 0), 0, 4);
            for (int x = -radius; x <= radius; x++)
            for (int z = -radius; z <= radius; z++)
            {
                if (Math.Abs(x) + Math.Abs(z) <= radius + 1)
                    Place(blocks, origin.AddCopy(x, y, z), y % 3 == 0 ? branchy : needles);
            }
        }
    }

    private void GrowWeepingDuskwood(IBlockAccessor blocks, BlockPos origin, TreeGenParams parameters, IRandom random)
    {
        int height = Math.Max(6, (int)((8 + random.NextInt(3)) * parameters.size));
        int trunk = BlockId("game:log-grown-duskwood-ud");
        int branchX = BlockId("game:log-grown-duskwood-we");
        int branchZ = BlockId("game:log-grown-duskwood-ns");
        int canopy = BlockId("game:leavesbranchy-grown-duskwood");
        int vine = BlockId("rustremover:bramblevine-section-north");
        int vineEnd = BlockId("rustremover:bramblevine-end-north");
        if (!TryGrowTrunk(blocks, origin, height, height + 1, trunk, "duskwood"))
            return;

        int radius = Math.Clamp((int)(4 * parameters.size), 2, 6);
        int crownBase = height - 3;
        for (int offset = 1; offset < radius; offset++)
        {
            Place(blocks, origin.AddCopy(offset, crownBase, 0), branchX);
            Place(blocks, origin.AddCopy(-offset, crownBase, 0), branchX);
            Place(blocks, origin.AddCopy(0, crownBase, offset), branchZ);
            Place(blocks, origin.AddCopy(0, crownBase, -offset), branchZ);
        }

        BlockPos? fallback = null;
        bool grewVines = false;
        for (int y = crownBase; y <= height + 1; y++)
        {
            int layerRadius = radius - (y >= height ? y - height + 1 : 0);
            for (int x = -layerRadius; x <= layerRadius; x++)
            for (int z = -layerRadius; z <= layerRadius; z++)
            {
                int distance = x * x + z * z;
                if (distance > layerRadius * layerRadius + 1)
                    continue;

                var pos = origin.AddCopy(x, y, z);
                if (!Place(blocks, pos, canopy) || y != crownBase || distance < radius * radius / 2 ||
                    !CanPlace(blocks, pos.DownCopy())) continue;

                fallback ??= pos;
                if (random.NextInt(4) == 0)
                    grewVines |= GrowVine(blocks, pos, 1 + random.NextInt(3), vine, vineEnd);
            }
        }

        if (!grewVines && fallback != null)
            GrowVine(blocks, fallback, 1, vine, vineEnd);
    }

    private static bool GrowVine(IBlockAccessor blocks, BlockPos leaf, int length, int vine, int vineEnd)
    {
        var segment = leaf.DownCopy();
        if (!CanPlace(blocks, segment)) return false;
        for (int down = 1; down <= length; down++, segment.Y--)
        {
            bool isEnd = down == length || !CanPlace(blocks, segment.DownCopy());
            blocks.SetBlock(isEnd ? vineEnd : vine, segment);
            if (isEnd) break;
        }
        return true;
    }

    private int BlockId(string code) => api.World.GetBlock(new AssetLocation(code))?.Id
        ?? throw new InvalidOperationException($"Missing Haunted tree block: {code}");

    private sealed class TreeGenerator(Action<IBlockAccessor, BlockPos, TreeGenParams, IRandom> grow) : ITreeGenerator
    {
        public void GrowTree(IBlockAccessor blocks, BlockPos origin, TreeGenParams parameters, IRandom random) =>
            grow(blocks, origin, parameters, random);
    }

    private static bool TryGrowTrunk(IBlockAccessor blocks, BlockPos origin, int height, int crownTop, int trunk, string wood)
    {
        if (origin.Y < 0 || (long)origin.Y + crownTop >= blocks.MapSizeY ||
            !blocks.IsValidPos(origin) || !blocks.IsValidPos(origin.UpCopy(crownTop)) ||
            blocks.GetBlock(origin, BlockLayersAccess.Fluid).Id != 0)
            return false;

        Block baseBlock = blocks.GetBlock(origin);
        if (baseBlock.Replaceable < 6000 &&
            (baseBlock.Code.Domain != "game" || !baseBlock.Code.Path.StartsWith($"sapling-{wood}-", StringComparison.Ordinal)))
            return false;

        for (int y = 1; y < height; y++)
        {
            if (!CanPlace(blocks, origin.AddCopy(0, y, 0)))
                return false;
        }
        for (int y = 0; y < height; y++)
            blocks.SetBlock(trunk, origin.AddCopy(0, y, 0));
        return true;
    }

    private static bool CanPlace(IBlockAccessor blocks, BlockPos pos) =>
        blocks.IsValidPos(pos) && blocks.GetBlock(pos, BlockLayersAccess.Fluid).Id == 0 &&
        blocks.GetBlock(pos).Replaceable >= 6000;

    private static bool Place(IBlockAccessor blocks, BlockPos pos, int blockId)
    {
        if (!CanPlace(blocks, pos))
            return false;
        blocks.SetBlock(blockId, pos);
        return true;
    }
}

