using System.Reflection;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class RotpileRegistration : ModSystem
{
    private const string PatchId = "rustremover.rotpile-worldgen";
    private sealed record MycodomAccess(PropertyInfo Blocks, PropertyInfo ChunkX, PropertyInfo ChunkZ,
        PropertyInfo Dimension, MethodInfo DryFloor, int OriginX, int OriginZ, int BaseY);
    private static MycodomAccess? mycodom;
    private static ICoreServerAPI? server;
    private Harmony? harmony;

    public override void Start(ICoreAPI api)
    {
        api.RegisterBlockEntityClass(BlockEntityRotpile.ClassCode, typeof(BlockEntityRotpile));
        api.RegisterBlockClass("RustRemoverRotwood", typeof(BlockRotwood));
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        var type = AccessTools.TypeByName("RetroTale.Mycodom");
        var township = AccessTools.TypeByName("RetroTale.Township");
        var column = type == null ? null : AccessTools.DeclaredMethod(type, "GenerateColumn");
        var context = column?.GetParameters().SingleOrDefault()?.ParameterType;
        var dryFloor = type == null ? null : AccessTools.DeclaredMethod(type, "DryFloor", [typeof(int), typeof(int)]);
        if (column == null || context == null || dryFloor == null ||
            FindProperty(context, "BlockAccessor") is not { } blocks || FindProperty(context, "ChunkX") is not { } x ||
            FindProperty(context, "ChunkZ") is not { } z || FindProperty(context, "DimensionId") is not { } dimension ||
            township?.GetField("X", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetRawConstantValue() is not int originX ||
            township.GetField("Z", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetRawConstantValue() is not int originZ ||
            township.GetField("Floor", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetRawConstantValue() is not int baseY)
        {
            api.Logger.Warning("[rustremover] Mycodom terrain hook unavailable. Rotpiles can still be crafted and used in outposts.");
            return;
        }

        mycodom = new MycodomAccess(blocks, x, z, dimension, dryFloor, originX, originZ, baseY);
        server = api;
        harmony = new Harmony(PatchId);
        harmony.Patch(column, postfix: new HarmonyMethod(typeof(RotpileRegistration), nameof(DecorateMycodom)));
    }

    private static PropertyInfo? FindProperty(Type type, string name) =>
        type.GetProperty(name) ?? type.GetInterfaces().Select(contract => contract.GetProperty(name)).FirstOrDefault(property => property != null);

    private static void DecorateMycodom(object __instance, object __0)
    {
        if (mycodom is not { } access || server?.World.GetBlock(BlockEntityRotpile.Code) is not { Id: > 0 } rotpile ||
            access.Blocks.GetValue(__0) is not IBlockAccessor blocks ||
            access.ChunkX.GetValue(__0) is not int chunkX || access.ChunkZ.GetValue(__0) is not int chunkZ ||
            access.Dimension.GetValue(__0) is not int dimension) return;

        var floorAt = (System.Func<int, int, int>)access.DryFloor.CreateDelegate(typeof(System.Func<int, int, int>), __instance);
        for (int x = chunkX * OutpostTerrain.Size; x < (chunkX + 1) * OutpostTerrain.Size; x++)
        for (int z = chunkZ * OutpostTerrain.Size; z < (chunkZ + 1) * OutpostTerrain.Size; z++)
        {
            int dx = x - access.OriginX, dz = z - access.OriginZ;
            if (Math.Abs(dx) <= 5 && Math.Abs(dz) <= 5 ||
                unchecked((uint)((dx * 73856093) ^ (dz * 19349663))) % 39 != 0) continue;
            var floor = new BlockPos(x, access.BaseY + floorAt(dx, dz), z, dimension);
            var top = floor.UpCopy();
            var ground = blocks.GetBlock(floor, BlockLayersAccess.Solid);
            var above = blocks.GetBlock(top, BlockLayersAccess.Solid);
            if (ground.Code is not { Domain: "retrotale" } code ||
                !code.Path.StartsWith("mycodom-surface-", StringComparison.Ordinal) ||
                blocks.GetBlock(top, BlockLayersAccess.Fluid).Id != 0 ||
                above.Id != 0 && above is not Vintagestory.GameContent.BlockMushroom ||
                blocks.GetBlockEntity(floor) != null) continue;
            BlockEntityRotpile.Place(blocks, floor, rotpile.Id);
        }
    }

    public override void Dispose()
    {
        harmony?.UnpatchAll(PatchId);
        mycodom = null;
        server = null;
    }
}
