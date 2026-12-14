using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace RustRemover;

public sealed class BlockRotwood : Block
{
    internal static readonly AssetLocation CodeLocation = new("rustremover:rotwood");
    private static readonly AssetLocation Grub = new("game:insect-grub");
    private static readonly AssetLocation Termite = new("game:insect-termite");
    private static readonly AssetLocation Worm = new("game:creature-earthworm-dead");

    public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer byPlayer, float dropQuantityMultiplier = 1)
    {
        var code = world.Rand.Next(100) switch
        {
            < 75 => Grub,
            < 95 => Termite,
            _ => Worm
        };
        return world.GetItem(code) is { } item ? [new ItemStack(item)] : [];
    }
}
