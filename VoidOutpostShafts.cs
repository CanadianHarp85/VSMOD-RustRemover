using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

internal static class VoidOutpostShafts
{
    internal const int Depth = 30;
    private const int BedrockClearance = 2;
    internal const int MinimumSurface = Depth + BedrockClearance;

    internal static int Bottom(int surface) => Math.Max(BedrockClearance, surface - Depth);

    internal static IEnumerable<(int X, int Z)[]> Plan(int stage)
    {
        if (stage is not (2 or 3)) yield break;
        int firstRow = stage == 2 ? 10 : 13;
        int rows = stage == 2 ? 1 : 2;
        int spread = stage == 2 ? 6 : 8;
        foreach (var side in BlockFacing.HORIZONTALS)
        foreach (int center in new[] { -spread, 0, spread })
        {
            if (side == BlockFacing.NORTH && center == 0) continue;
            var footprint = new (int X, int Z)[rows * 3];
            for (int row = 0; row < rows; row++)
            for (int along = -1; along <= 1; along++)
            {
                int lateral = center + along;
                int normal = firstRow + row;
                footprint[row * 3 + along + 1] = (
                    side.Normali.X * normal + (side.Axis == EnumAxis.Z ? lateral : 0),
                    side.Normali.Z * normal + (side.Axis == EnumAxis.X ? lateral : 0));
            }
            yield return footprint;
        }
    }

    internal static void Excavate(ICoreServerAPI api, BlockPos center, int stage, int lining)
    {
        var blocks = api.World.BlockAccessor;
        var excavation = api.World.GetBlockAccessorBulkUpdate(synchronize: true, relight: true, debug: false);
        foreach (var footprint in Plan(stage))
        {
            var columns = footprint.Select(offset => center.AddCopy(offset.X, 0, offset.Z)).ToArray();
            foreach (var column in columns) column.Y = blocks.GetTerrainMapheightAt(column);
            if (columns.Any(column => !CanExcavate(blocks, column))) continue;

            foreach (var column in columns)
            {
                var at = column.Copy();
                int bottom = Bottom(column.Y);
                for (int y = column.Y; y > bottom; y--)
                {
                    at.Y = y;
                    if (blocks.GetBlock(at, BlockLayersAccess.Solid).Id != 0)
                        excavation.SetBlock(0, at.Copy(), BlockLayersAccess.Solid);
                }
                // Seal the base at the intended depth when natural caves intersect it.
                at.Y = bottom;
                if (!blocks.GetBlock(at, BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index])
                    excavation.SetBlock(lining, at.Copy(), BlockLayersAccess.Solid);
            }
        }
        excavation.Commit();
    }

    private static bool CanExcavate(IBlockAccessor blocks, BlockPos surface)
    {
        if (surface.Y < MinimumSurface) return false;
        var at = surface.Copy();
        for (int y = surface.Y; y >= Bottom(surface.Y); y--)
        {
            at.Y = y;
            if (!RustRaids.Loaded(blocks, at) || blocks.GetBlock(at, BlockLayersAccess.Fluid).Id != 0 ||
                blocks.GetBlockEntity(at) != null) return false;
            var block = blocks.GetBlock(at, BlockLayersAccess.Solid);
            if (block.Resistance < 0 || block.Code?.Path.StartsWith("bedrock", StringComparison.Ordinal) == true) return false;
        }
        return true;
    }
}
