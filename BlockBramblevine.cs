using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class BlockBramblevine : BlockVines
{
    private static readonly AssetLocation DropCode = new("rustremover", "bramblevine-section-north");
    private IWorldAccessor world = null!;

    public override void OnLoaded(ICoreAPI api)
    {
        base.OnLoaded(api);
        world = api.World;
    }

    public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neighbor)
    {
        string side = Code.Path[(Code.Path.LastIndexOf('-') + 1)..];
        if (SupportsHanging(world.BlockAccessor.GetBlock(pos.UpCopy()).Code, side)) return;
        base.OnNeighbourBlockChange(world, pos, neighbor);
    }

    internal static bool SupportsHanging(AssetLocation? code, string? side) =>
        code is { Domain: "game" } && code.Path.StartsWith("leavesbranchy-", StringComparison.Ordinal) &&
        code.Path.EndsWith("-duskwood", StringComparison.Ordinal) ||
        side != null && code is { Domain: "rustremover" } && code.Path == $"bramblevine-section-{side}";

    public override ItemStack[] GetDrops(IWorldAccessor world, BlockPos pos, IPlayer? player, float dropQuantityMultiplier = 1)
        => world.GetBlock(DropCode) is { } block ? [new ItemStack(block)] : [];

    public override BlockDropItemStack[] GetDropsForHandbook(ItemStack handbookStack, IPlayer? player)
        => world.GetBlock(DropCode) is { } block
            ? [new BlockDropItemStack
            {
                Code = DropCode.Clone(),
                Type = EnumItemClass.Block,
                Quantity = NatFloat.createUniform(1, 0),
                ResolvedItemstack = new ItemStack(block)
            }]
            : [];
}

public sealed class BramblevineRegistration : ModSystem
{
    public override void Start(ICoreAPI api) => api.RegisterBlockClass("RustRemoverBramblevine", typeof(BlockBramblevine));
}
