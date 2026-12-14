using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class ArchvalkoyevDamage : ModSystem
{
    private const string PatchId = "rustremover.archvalkoyevdamage";
    private Harmony? harmony;

    public override void StartServerSide(ICoreServerAPI api)
    {
        harmony = new Harmony(PatchId);
        var receiveDamage = AccessTools.DeclaredMethod(typeof(Entity), nameof(Entity.ReceiveDamage),
            [typeof(DamageSource), typeof(float)]);
        harmony.Patch(receiveDamage, prefix: new HarmonyMethod(typeof(ArchvalkoyevDamage), nameof(ApplyBonus)));
    }

    private static void ApplyBonus(Entity __instance, DamageSource? __0, ref float __1)
    {
        if (__instance.World.Side != EnumAppSide.Server || __1 <= 0 || __0 is null
            || __0.Type == EnumDamageType.Heal)
            return;

        Entity? attacker = __0.GetCauseEntity();
        if (attacker is EntityHighArchvalkoyev && __0.SourceEntity?.Code is { Domain: "retrotale", Path: "arch-spear" })
            __1 += 1;

        if (ThreatSystem.GetFaction(__instance.Code) is not (RaidFaction.Rust or RaidFaction.Machine or RaidFaction.Fungal))
            return;
        if (attacker?.Code?.Path is { } path &&
            (path.Equals("archvalkoyev", StringComparison.Ordinal) ||
                path.StartsWith("archvalkoyev-", StringComparison.Ordinal)))
            __1 *= 2;
    }

    public override void Dispose()
    {
        harmony?.UnpatchAll(PatchId);
        harmony = null;
    }
}
