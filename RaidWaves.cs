using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class RaidWaves : ModSystem
{
    internal const string HudKey = "rustremover.raidprogress";
    private const string SaveKey = "rustremover.raid-waves";
    private const int ObjectiveRadius = 16;
    private ICoreServerAPI api = null!;
    private PlayerRegions regions = null!;
    private RaidTestCommands testCommands = null!;
    private Dictionary<string, Wave> waves = new();

    private enum MemberState { Fighting, Defeated, Removed }

    private sealed class Wave
    {
        public required string PlayerUid { get; init; }
        public required Strongholds.Site Anchor { get; init; }
        public RaidFaction Faction { get; init; }
        public int SequenceWave { get; set; }
        public long Deadline { get; init; }
        public Dictionary<long, MemberState> Members { get; init; } = new();
        public Strongholds.Site? Target { get; set; }
        public int TargetBlockId { get; set; }
        public long HideAt { get; set; }
        [JsonIgnore] public Dictionary<long, Entity> Loaded { get; } = new();
        [JsonIgnore] public HashSet<long> FailedApproaches { get; } = new();
        [JsonIgnore] public Dictionary<Strongholds.Site, long> Rejected { get; } = new();
        [JsonIgnore] public long NextSearch { get; set; }
    }

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI server)
    {
        api = server;
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        testCommands = api.ModLoader.GetModSystem<RaidTestCommands>();
        api.Event.SaveGameLoaded += Load;
        api.Event.GameWorldSave += () => api.WorldManager.SaveGame.StoreData(SaveKey, JsonSerializer.SerializeToUtf8Bytes(waves));
        api.Event.OnEntitySpawn += Track;
        api.Event.OnEntityLoaded += Track;
        api.Event.OnEntityDeath += (actor, _) => EndMember(actor, actor.DespawnReason?.Reason ?? EnumDespawnReason.Death);
        api.Event.OnEntityDespawn += (actor, data) => EndMember(actor, data.Reason);
        api.Event.RegisterGameTickListener(_ => Tick(), 500);
    }

    private void Load()
    {
        if (api.WorldManager.SaveGame.GetData(SaveKey) is not { } data) return;
        try { waves = JsonSerializer.Deserialize<Dictionary<string, Wave>>(data) ?? new(); }
        catch (JsonException error) { api.Logger.Warning("[rustremover] Could not load raid waves: {0}", error.Message); }
    }

    private static ITreeAttribute? Order(Entity actor) => actor.Attributes.GetTreeAttribute(RustRaids.RaidKey);

    private void Track(Entity actor)
    {
        if (!actor.Alive || Order(actor) is not { } order ||
            order.GetString("wave") is not { Length: > 0 } id ||
            order.GetString("target") is not { Length: > 0 } uid ||
            order.GetLong("until") <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) return;
        if (!waves.TryGetValue(id, out var wave))
            waves[id] = wave = new Wave
            {
                PlayerUid = uid, Faction = RustOutposts.ActorFaction(order), Deadline = order.GetLong("until"),
                Anchor = new Strongholds.Site(order.GetInt("x"), order.GetInt("y"), order.GetInt("z"), order.GetInt("dimension"))
            };
        if (wave.SequenceWave == 0 && RustRaids.TestRaidOrder(actor) != null)
        {
            int sequenceWave = order.GetInt(RustRaids.SequenceWaveKey, -1);
            // Older saves only keep the position in the command's sequence state.
            wave.SequenceWave = sequenceWave >= 0 ? sequenceWave :
                api.ModLoader.GetModSystem<RaidTestCommands>()?.SequenceWaveFor(uid, wave.Faction) ?? 0;
        }
        wave.Members.TryAdd(actor.EntityId, MemberState.Fighting);
        if (wave.Members[actor.EntityId] == MemberState.Fighting) wave.Loaded[actor.EntityId] = actor;
    }

    private Wave? Find(ITreeAttribute? order) =>
        order?.GetString("wave") is { Length: > 0 } id ? waves.GetValueOrDefault(id) : null;

    private void EndMember(Entity actor, EnumDespawnReason reason)
    {
        if (Find(Order(actor)) is not { } wave) return;
        wave.Loaded.Remove(actor.EntityId);
        if (reason != EnumDespawnReason.Unload && wave.Members.TryGetValue(actor.EntityId, out var state) &&
            state == MemberState.Fighting)
            wave.Members[actor.EntityId] = reason is EnumDespawnReason.Death or EnumDespawnReason.Combusted
                ? MemberState.Defeated : MemberState.Removed;
    }

    private void Tick()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var (id, wave) in waves.ToArray())
        {
            if (wave.HideAt != 0 && wave.HideAt <= now)
            {
                waves.Remove(id);
                continue;
            }
            if (wave.HideAt != 0) continue;
            if (wave.Deadline <= now)
                foreach (long member in wave.Members.Where(entry => entry.Value == MemberState.Fighting).Select(entry => entry.Key).ToArray())
                    wave.Members[member] = MemberState.Removed;
            if (!wave.Members.ContainsValue(MemberState.Fighting)) wave.HideAt = now + 4000;
        }

        foreach (var player in api.World.AllOnlinePlayers.OfType<IServerPlayer>())
        {
            if (player.ConnectionState != EnumClientState.Playing || player.Entity is not { } entity) continue;
            var wave = waves.Values.Where(w => w.PlayerUid == player.PlayerUID && w.Anchor.Dimension == entity.Pos.Dimension)
                .OrderBy(w => w.HideAt != 0).ThenBy(w => w.SequenceWave == 0).ThenBy(w => w.Deadline).FirstOrDefault();
            var attributes = entity.WatchedAttributes;
            var previous = attributes.GetTreeAttribute(HudKey);
            if (wave is not { HideAt: 0, SequenceWave: > 0 } && testCommands?.UpcomingWave(player.PlayerUID, entity) is { } next)
            {
                if (previous?.HasAttribute("countdown") == true &&
                    previous.GetInt(RustRaids.SequenceWaveKey) == next.Wave &&
                    previous.GetInt("faction") == (int)next.Faction && previous.GetInt("countdown") == next.Seconds &&
                    previous.GetInt("countdownLength") == next.BreakSeconds &&
                    previous.GetBool("countdownPaused") == next.Paused &&
                    previous.GetBool("countdownManuallyPaused") == next.ManuallyPaused) continue;
                var countdown = new TreeAttribute();
                countdown.SetInt("faction", (int)next.Faction);
                countdown.SetInt(RustRaids.SequenceWaveKey, next.Wave);
                countdown.SetInt("sequenceLength", RustOutposts.Factions.Length);
                countdown.SetInt("countdown", next.Seconds);
                countdown.SetInt("countdownLength", next.BreakSeconds);
                countdown.SetBool("countdownPaused", next.Paused);
                countdown.SetBool("countdownManuallyPaused", next.ManuallyPaused);
                attributes.SetAttribute(HudKey, countdown);
                attributes.MarkPathDirty(HudKey);
                continue;
            }
            if (wave == null)
            {
                if (previous != null)
                {
                    attributes.RemoveAttribute(HudKey);
                    attributes.MarkPathDirty(HudKey);
                }
                continue;
            }

            int remaining = wave.Members.Values.Count(state => state == MemberState.Fighting);
            int defeated = wave.Members.Values.Count(state => state == MemberState.Defeated);
            var target = PrimaryBlock(wave);
            string focus = target == null ? "" : api.World.BlockAccessor.GetBlock(target, BlockLayersAccess.Solid).Code?.ToString() ?? "";
            bool pursuing = focus.Length == 0 && Defender(wave.PlayerUid, wave.Anchor.Position(), entity) != null;
            if (previous != null && !previous.HasAttribute("countdown") && previous.GetInt("faction") == (int)wave.Faction &&
                previous.GetInt("remaining") == remaining && previous.GetInt("defeated") == defeated &&
                previous.GetInt("total") == wave.Members.Count && previous.GetString("focus") == focus &&
                previous.GetInt(RustRaids.SequenceWaveKey) == wave.SequenceWave &&
                previous.GetBool("pursuing") == pursuing) continue;
            var progress = new TreeAttribute();
            progress.SetInt("faction", (int)wave.Faction);
            progress.SetInt("remaining", remaining);
            progress.SetInt("defeated", defeated);
            progress.SetInt("total", wave.Members.Count);
            if (wave.SequenceWave > 0)
            {
                progress.SetInt(RustRaids.SequenceWaveKey, wave.SequenceWave);
                progress.SetInt("sequenceLength", RustOutposts.Factions.Length);
            }
            progress.SetString("focus", focus);
            progress.SetBool("pursuing", pursuing);
            attributes.SetAttribute(HudKey, progress);
            attributes.MarkPathDirty(HudKey);
        }
    }

    internal BlockPos? PrimaryBlock(ITreeAttribute? order) => Find(order) is { } wave ? PrimaryBlock(wave) : null;

    private BlockPos? PrimaryBlock(Wave wave)
    {
        if (wave.HideAt != 0 || wave.Loaded.Count == 0) return null;
        var blocks = api.World.BlockAccessor;
        var anchor = wave.Anchor.Position();
        long now = api.World.ElapsedMilliseconds;
        if (!wave.Loaded.Values.Any(actor => actor.Alive && actor.Pos.Dimension == anchor.dimension &&
            actor.WatchedAttributes.GetInt(RustRaids.UnitTierKey) >= 1))
        {
            wave.Target = null;
            return null;
        }
        if (wave.Target?.Position() is { } previous && RustRaids.Loaded(blocks, previous) &&
            blocks.GetBlock(previous, BlockLayersAccess.Solid) is { } current && current.Id == wave.TargetBlockId &&
            wave.Loaded.Values.Any(actor => CanSabotageInDimension(actor, anchor.dimension) &&
                RaidSabotage.CanBreak(actor, Order(actor)!, current)) &&
            regions.IsRaidTarget(wave.PlayerUid, anchor, previous)) return previous;
        wave.Target = null;
        if (now < wave.NextSearch) return null;
        wave.NextSearch = now + 1500;
        wave.FailedApproaches.Clear();
        foreach (var site in wave.Rejected.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToArray())
            wave.Rejected.Remove(site);

        var saboteurs = wave.Loaded.Values.Where(actor => CanSabotageInDimension(actor, anchor.dimension))
            .Select(actor => (Actor: actor, Order: Order(actor)!)).ToArray();
        if (saboteurs.Length == 0) return null;
        var groupCenter = new Vec3d(saboteurs.Average(pair => pair.Actor.Pos.X), saboteurs.Average(pair => pair.Actor.Pos.InternalY),
            saboteurs.Average(pair => pair.Actor.Pos.Z));
        double nearest = double.PositiveInfinity;
        for (int x = -ObjectiveRadius; x <= ObjectiveRadius; x++)
        for (int z = -ObjectiveRadius; z <= ObjectiveRadius; z++)
        {
            var column = anchor.AddCopy(x, 0, z);
            if (!regions.IsRaidTarget(wave.PlayerUid, anchor, column)) continue;
            for (int y = -4; y <= 4; y++)
            {
                var target = column.UpCopy(y);
                double distance = RustRaids.Center(target).SquareDistanceTo(groupCenter);
                if (distance >= nearest || !regions.IsRaidTarget(wave.PlayerUid, anchor, target) ||
                    !RustRaids.Loaded(blocks, target)) continue;
                var block = blocks.GetBlock(target, BlockLayersAccess.Solid);
                if (block.Id == 0 || Strongholds.PointOfInterest(block) == null ||
                    !saboteurs.Any(pair => RaidSabotage.CanBreak(pair.Actor, pair.Order, block))) continue;
                var site = new Strongholds.Site(target);
                if (wave.Rejected.ContainsKey(site) || !HasApproach(blocks, target)) continue;
                wave.Target = site;
                wave.TargetBlockId = block.Id;
                nearest = distance;
            }
        }
        return wave.Target?.Position();
    }

    private static bool CanSabotageInDimension(Entity actor, int dimension) =>
        actor.Alive && actor.Pos.Dimension == dimension && RaidSabotage.CanSabotage(actor) &&
        Order(actor) is { } order && !order.GetBool("wolf");

    private bool HasApproach(IBlockAccessor blocks, BlockPos target)
    {
        foreach (var face in BlockFacing.HORIZONTALS)
        for (int offset = 1; offset <= 2; offset++)
        for (int dy = -2; dy <= 1; dy++)
        {
            var feet = target.AddCopy(face.Normali.X * offset, dy, face.Normali.Z * offset);
            if (RustRaids.Walkable(blocks, feet, false) && RaidSabotage.CanReach(api.World, RustRaids.Center(feet), target))
                return true;
        }
        return false;
    }

    internal void RejectApproach(Entity actor, BlockPos target)
    {
        if (Find(Order(actor)) is not { Target: { } site } wave || site != new Strongholds.Site(target)) return;
        wave.FailedApproaches.Add(actor.EntityId);
        var block = api.World.BlockAccessor.GetBlock(target, BlockLayersAccess.Solid);
        int capable = wave.Loaded.Values.Count(other => CanSabotageInDimension(other, target.dimension) &&
            RaidSabotage.CanBreak(other, Order(other)!, block));
        if (wave.FailedApproaches.Count < Math.Min(2, capable)) return;
        wave.Rejected[site] = api.World.ElapsedMilliseconds + 30_000;
        wave.Target = null;
        wave.NextSearch = 0;
    }

    internal EntityPlayer? Defender(string uid, BlockPos anchor, Entity? player = null)
    {
        if (player == null) player = api.World.PlayerByUid(uid)?.Entity;
        return player is EntityPlayer { Alive: true, Teleporting: false, Player: IServerPlayer owner } defender &&
            owner.WorldData.CurrentGameMode == EnumGameMode.Survival && defender.Pos.Dimension == anchor.dimension &&
            defender.Pos.XYZ.SquareDistanceTo(RustRaids.Center(anchor)) <= 24 * 24 ? defender : null;
    }

    internal Entity? RallyAlly(Entity actor, BlockPos destination)
    {
        if (Find(Order(actor)) is not { } wave) return null;
        var position = actor.Pos.XYZ;
        var target = RustRaids.Center(destination);
        double distance = position.SquareDistanceTo(target);
        if (distance <= 10 * 10) return null;
        var allies = wave.Loaded.Values.Where(ally => ally != actor && ally.Alive &&
            ally.Pos.Dimension == actor.Pos.Dimension).ToArray();
        if (allies.Any(ally => ally.Pos.XYZ.SquareDistanceTo(position) <= 9 * 9)) return null;
        return allies.Where(ally => ally.Pos.XYZ.SquareDistanceTo(target) < distance &&
                ally.Pos.XYZ.SquareDistanceTo(position) <= 22 * 22)
            .MinBy(ally => ally.Pos.XYZ.SquareDistanceTo(position));
    }
}
