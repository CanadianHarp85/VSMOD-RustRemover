using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class PalisadeLearning : ModSystem
{
    private const string PatchId = "rustremover.palisade-learning";
    private const string CooldownKey = "rustremover.palisade-contact";
    private static readonly Type[] CollisionArgs =
        [typeof(IWorldAccessor), typeof(Entity), typeof(BlockPos), typeof(BlockFacing), typeof(Vec3d), typeof(bool)];
    private Harmony? harmony;

    public override void StartServerSide(ICoreServerAPI api)
    {
        harmony = new Harmony(PatchId);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Block), nameof(Block.OnEntityCollide), CollisionArgs),
            postfix: new HarmonyMethod(typeof(PalisadeLearning), nameof(PalisadeContact)));
        var spikeCollision = AccessTools.DeclaredMethod(typeof(BlockDamageOnTouch), nameof(Block.OnEntityCollide), CollisionArgs);
        if (spikeCollision != null)
            harmony.Patch(spikeCollision, prefix: new HarmonyMethod(typeof(PalisadeLearning), nameof(AllowSpikeContact)));
    }

    private static bool IsDrifter(Entity entity) =>
        entity.Code is { Domain: "game" or "rustremover" } code &&
        code.Path.StartsWith("drifter-", StringComparison.Ordinal);

    private static bool KnowsDefenses(Entity entity)
    {
        if (entity.Attributes.GetTreeAttribute(RustOutposts.OrderKey) is { } duty &&
            RustOutposts.ActorFaction(duty) == RaidFaction.Rust) return true;
        if (!IsDrifter(entity)) return false;
        if (entity.Attributes.GetTreeAttribute(RustRaids.RaidKey)?.GetInt("threatTier") >= 1 ||
            entity.WatchedAttributes.GetInt(RustRaids.UnitTierKey) >= 1) return true;

        var player = entity.World.GetEntitiesAround(entity.Pos.XYZ, 32, 16, candidate =>
                candidate is EntityPlayer { Alive: true, Player: IServerPlayer server } &&
                server.WorldData.CurrentGameMode == EnumGameMode.Survival && candidate.Pos.Dimension == entity.Pos.Dimension)
            .OfType<EntityPlayer>().MinBy(candidate => candidate.Pos.XYZ.SquareDistanceTo(entity.Pos.XYZ));
        return player != null && entity.World.Api.ModLoader.GetModSystem<ThreatSystem>().GetTier(player.PlayerUID, RaidFaction.Rust) >= 1;
    }

    private static bool AllowSpikeContact(Block __instance, IWorldAccessor __0, Entity __1) =>
        __0.Side != EnumAppSide.Server || __instance.Code is not { Domain: "game" } code ||
        !code.Path.StartsWith("locustnest-metalspike-", StringComparison.Ordinal) || !KnowsDefenses(__1);

    private static void PalisadeContact(Block __instance, IWorldAccessor __0, Entity __1, BlockPos __2)
    {
        if (__0.Side != EnumAppSide.Server || !__1.Alive || __instance.Code is not { } code) return;
        bool outpost = code.Domain == "rustremover" && (code.Path.StartsWith("outpost-palisade-", StringComparison.Ordinal) ||
            code.Path.StartsWith("outpost-stakes-", StringComparison.Ordinal));
        bool vanilla = code.Domain == "game" && (code.Path.StartsWith("palisadewall-", StringComparison.Ordinal) ||
            code.Path.StartsWith("palisadestakes-", StringComparison.Ordinal));
        if ((!outpost && (!vanilla || !IsDrifter(__1))) || KnowsDefenses(__1)) return;
        if (__1 is EntityPlayer { Player: IServerPlayer server } && server.WorldData.CurrentGameMode != EnumGameMode.Survival) return;
        long now = __0.ElapsedMilliseconds;
        long last = __1.Attributes.GetLong(CooldownKey);
        if (last > 0 && now >= last && now - last < 1000) return;
        __1.Attributes.SetLong(CooldownKey, now);
        __1.ReceiveDamage(new DamageSource
        {
            Source = EnumDamageSource.Block, SourceBlock = __instance, SourcePos = __2.ToVec3d(),
            Type = EnumDamageType.PiercingAttack, KnockbackStrength = 0
        }, 1);
    }

    public override void Dispose() => harmony?.UnpatchAll(PatchId);
}
