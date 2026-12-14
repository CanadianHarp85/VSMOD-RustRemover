using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class BlockEntityRotpile : BlockEntity
{
    internal static readonly AssetLocation Code = new("rustremover:rotpile");
    internal const string ClassCode = "RustRemoverRotpile";
    internal const double CompostHours = 18;
    private const int MaxWidth = 11;
    private static readonly BlockPos[] SpreadOffsets =
        (from x in Enumerable.Range(-3, 7)
         from y in Enumerable.Range(-3, 7)
         from z in Enumerable.Range(-3, 7)
         let d2 = x * x + y * y + z * z
         where d2 is > 0 and <= 9
         orderby d2, x, y, z
         select new BlockPos(x, y, z, 0)).ToArray();
    private double compostAt;
    private long signature;
    private double spreadAt;
    private double nextSpreadCheck;

    public override void Initialize(ICoreAPI api)
    {
        base.Initialize(api);
        if (api.Side == EnumAppSide.Server) RegisterGameTickListener(UpdatePile, 3000, api.World.Rand.Next(1500));
    }

    internal static void Place(IBlockAccessor blocks, BlockPos position, int id)
    {
        blocks.SetBlock(id, position);
        if (blocks.GetBlockEntity(position) == null) blocks.SpawnBlockEntity(ClassCode, position);
    }

    private void UpdatePile(float dt)
    {
        var world = Api.World;
        var blocks = world.BlockAccessor;
        if (blocks.GetBlock(Pos, BlockLayersAccess.Solid).Code != Code) return;
        var up = Pos.UpCopy();
        if (!RustRaids.Loaded(blocks, up)) return;
        double now = world.Calendar.TotalHours;
        if (IsWaterCap(blocks, up))
        {
            if (!TryReadPit(blocks, out var members, out var cap, out bool sealedPit)) return;
            if (!sealedPit || !cap!.Equals(Pos))
            {
                SetCompost(0, 0);
                return;
            }
            long fingerprint = Fingerprint(members);
            if (compostAt <= 0 || signature != fingerprint) SetCompost(now + CompostHours, fingerprint);
            else if (now >= compostAt) ConvertPit(world, members);
            return;
        }
        SetCompost(0, 0);
        ConvertFirewood(world);
        if (now < nextSpreadCheck) return;
        nextSpreadCheck = now + 1;
        SpreadMushroom(world, now);
    }

    private void ConvertFirewood(IWorldAccessor world)
    {
        var blocks = world.BlockAccessor;
        foreach (var face in BlockFacing.HORIZONTALS)
        {
            var adjacent = Pos.AddCopy(face);
            if (!RustRaids.Loaded(blocks, adjacent) || !BlockFirepit.IsFirewoodPile(world, adjacent)) return;
        }

        if (world.GetBlock(BlockRotwood.CodeLocation) is not { Id: > 0 } rotwood) return;
        foreach (var face in BlockFacing.HORIZONTALS)
            blocks.SetBlock(rotwood.Id, Pos.AddCopy(face));
    }

    private bool TryReadPit(IBlockAccessor blocks, out List<BlockPos> members, out BlockPos? cap, out bool sealedPit)
    {
        members = [Pos.Copy()];
        cap = null;
        sealedPit = true;
        var visited = new HashSet<BlockPos>(members);
        int minX = Pos.X, maxX = Pos.X, minY = Pos.Y, maxY = Pos.Y, minZ = Pos.Z, maxZ = Pos.Z;
        for (int i = 0; i < members.Count; i++)
        {
            var pile = members[i];
            foreach (var face in BlockFacing.ALLFACES)
            {
                var adjacent = pile.AddCopy(face);
                if (!RustRaids.Loaded(blocks, adjacent)) return false;
                var block = blocks.GetBlock(adjacent, BlockLayersAccess.Solid);
                if (block.Code == Code)
                {
                    if (!visited.Add(adjacent)) continue;
                    minX = Math.Min(minX, adjacent.X);
                    maxX = Math.Max(maxX, adjacent.X);
                    minY = Math.Min(minY, adjacent.Y);
                    maxY = Math.Max(maxY, adjacent.Y);
                    minZ = Math.Min(minZ, adjacent.Z);
                    maxZ = Math.Max(maxZ, adjacent.Z);
                    if (maxX - minX >= MaxWidth || maxY - minY >= MaxWidth || maxZ - minZ >= MaxWidth)
                    {
                        sealedPit = false;
                        return true;
                    }
                    members.Add(adjacent);
                }
                else if (face == BlockFacing.UP && IsWaterCap(blocks, adjacent))
                {
                    if (cap == null || Compare(pile, cap) < 0) cap = pile;
                }
                else if (!block.SideSolid[face.Opposite.Index]) sealedPit = false;
            }
        }
        sealedPit &= cap != null;
        return true;
    }

    internal static bool IsWaterCap(IBlockAccessor blocks, BlockPos at)
    {
        var water = blocks.GetBlock(at, BlockLayersAccess.Fluid);
        return water.Code is { Domain: "game" } code && code.Path.StartsWith("water-still-", StringComparison.Ordinal) &&
            water.LiquidLevel == 7 && blocks.GetBlock(at, BlockLayersAccess.Solid).Id == 0;
    }

    private static int Compare(BlockPos a, BlockPos b)
    {
        int byY = a.Y.CompareTo(b.Y);
        if (byY != 0) return byY;
        int byX = a.X.CompareTo(b.X);
        return byX != 0 ? byX : a.Z.CompareTo(b.Z);
    }

    private static long Fingerprint(List<BlockPos> members)
    {
        members.Sort(Compare);
        long hash = 17;
        foreach (var pos in members)
            hash = unchecked(((hash * 31 + pos.X) * 31 + pos.Y) * 31 + pos.Z);
        return hash;
    }

    internal static int SoilYield(int count, Random random) => count switch
    {
        <= 0 => 0,
        1 => random.NextDouble() < .25 + random.NextDouble() * .25 ? 1 : 0,
        _ => random.Next((count + 3) / 4, count / 2 + 1)
    };

    private static void ConvertPit(IWorldAccessor world, List<BlockPos> members)
    {
        var high = world.GetBlock(new AssetLocation("game:soil-compost-none"));
        var preta = world.GetBlock(new AssetLocation("game:soil-high-none"));
        if (high == null || preta == null) return;
        var blocks = world.BlockAccessor;
        int yield = SoilYield(members.Count, world.Rand);
        // Keep the remaining soil at the bottom of the pit after the organic matter collapses.
        var ordered = members.OrderBy(at => at.Y).ThenBy(_ => world.Rand.NextDouble()).ToArray();
        for (int i = ordered.Length - 1; i >= 0; i--)
        {
            int id = i >= yield ? 0 : world.Rand.NextDouble() < .05 ? preta.Id : high.Id;
            blocks.SetBlock(id, ordered[i]);
        }
    }

    private void SpreadMushroom(IWorldAccessor world, double now)
    {
        var blocks = world.BlockAccessor;
        var top = Pos.UpCopy();
        if (!Empty(blocks, top) && BlockFacing.HORIZONTALS.All(face => !Empty(blocks, Pos.AddCopy(face))))
        {
            SetSpread(0);
            return;
        }
        foreach (var offset in SpreadOffsets)
        {
            var source = Pos.AddCopy(offset.X, offset.Y, offset.Z);
            if (!RustRaids.Loaded(blocks, source) || blocks.GetBlock(source, BlockLayersAccess.Solid) is not BlockMushroom mushroom ||
                mushroom.Variant["state"] != "normal") continue;
            BlockPos? destination = null;
            Block? spread = mushroom;
            if (!mushroom.Variant.ContainsKey("side"))
            {
                if (Empty(blocks, top)) destination = top;
            }
            else
            {
                foreach (var face in BlockFacing.HORIZONTALS)
                {
                    var at = Pos.AddCopy(face);
                    if (!Empty(blocks, at)) continue;
                    spread = world.GetBlock(mushroom.CodeWithVariant("side", face.Code));
                    if (spread is not { Id: > 0 }) continue;
                    destination = at;
                    break;
                }
            }
            if (destination == null || spread == null) continue;
            if (spreadAt <= 0) SetSpread(now + 18);
            else if (now >= spreadAt)
            {
                blocks.SetBlock(spread.Id, destination);
                SetSpread(0);
            }
            return;
        }
        SetSpread(0);
    }

    private static bool Empty(IBlockAccessor blocks, BlockPos at) => RustRaids.Loaded(blocks, at) &&
        blocks.GetBlock(at, BlockLayersAccess.Solid).Id == 0 && blocks.GetBlock(at, BlockLayersAccess.Fluid).Id == 0;

    private void SetCompost(double finish, long fingerprint)
    {
        if (compostAt == finish && signature == fingerprint) return;
        compostAt = finish;
        signature = fingerprint;
        MarkDirty(true);
    }

    private void SetSpread(double finish)
    {
        if (spreadAt == finish) return;
        spreadAt = finish;
        MarkDirty(false);
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        tree.SetDouble("compostAt", compostAt);
        tree.SetLong("pit", signature);
        tree.SetDouble("spreadAt", spreadAt);
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldForResolving)
    {
        base.FromTreeAttributes(tree, worldForResolving);
        compostAt = tree.GetDouble("compostAt");
        signature = tree.GetLong("pit");
        spreadAt = tree.GetDouble("spreadAt");
    }

    public override void GetBlockInfo(IPlayer player, StringBuilder info)
    {
        base.GetBlockInfo(player, info);
        if (compostAt > 0)
            info.AppendLine(Lang.Get("rustremover:rotpile-composting", Math.Max(0, Math.Ceiling(compostAt - Api.World.Calendar.TotalHours))));
        else info.AppendLine(Lang.Get("rustremover:rotpile-instructions"));
    }
}
