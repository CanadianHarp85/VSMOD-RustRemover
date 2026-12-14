using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace RustRemover;

internal static class RaidTestBombs
{
    private const string PatchId = "rustremover.test-raid-bombs";
    private static readonly ConditionalWeakTable<BlockEntityBomb, Entity> Owners = new();

    private sealed record Snapshot(Entity Raider, IBlockAccessor Blocks, List<(BlockPos Pos, Block Original)> Solids);

    internal static Harmony? Patch(ILogger logger)
    {
        var combust = AccessTools.DeclaredMethod(typeof(BlockEntityBomb), "Combust", [typeof(float)]);
        if (combust == null)
        {
            logger.Warning("[rustremover] Could not locate the rock bomb explosion method for test raid reports.");
            return null;
        }
        var harmony = new Harmony(PatchId);
        harmony.Patch(combust, prefix: new HarmonyMethod(typeof(RaidTestBombs), nameof(BeforeExplosion)),
            postfix: new HarmonyMethod(typeof(RaidTestBombs), nameof(AfterExplosion)));
        return harmony;
    }

    internal static void Track(BlockEntityBomb bomb, Entity raider)
    {
        if (RustRaids.TestRaidOrder(raider) != null) Owners.AddOrUpdate(bomb, raider);
    }

    private static void BeforeExplosion(BlockEntityBomb __instance, out Snapshot? __state)
    {
        __state = null;
        if (!Owners.TryGetValue(__instance, out var raider) || !__instance.HasPermissionToUse()) return;
        var blocks = raider.World.BlockAccessor;
        var center = __instance.Pos;
        int radius = Math.Clamp((int)Math.Ceiling(__instance.BlastRadius * 2), 1, 16);
        var solids = new List<(BlockPos, Block)>();
        for (int x = -radius; x <= radius; x++)
        for (int y = -radius; y <= radius; y++)
        for (int z = -radius; z <= radius; z++)
        {
            if (x == 0 && y == 0 && z == 0) continue;
            var at = center.AddCopy(x, y, z);
            if (RustRaids.Loaded(blocks, at) && blocks.GetBlock(at, BlockLayersAccess.Solid) is { Id: > 0 } original)
                solids.Add((at, original));
        }
        __state = new Snapshot(raider, blocks, solids);
    }

    private static void AfterExplosion(BlockEntityBomb __instance, Snapshot? __state)
    {
        if (__state == null) return;
        Owners.Remove(__instance);
        foreach (var (at, original) in __state.Solids)
            if (__state.Blocks.GetBlock(at, BlockLayersAccess.Solid).Id == 0)
                RaidTestHistory.RecordBroken(__state.Raider, __state.Blocks, at, original);
    }
}
