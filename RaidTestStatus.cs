using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

internal readonly record struct RaidIntent(string Action, bool Moving = false, BlockPos? Block = null,
    Entity? Target = null, BlockPos? Waypoint = null, Vec3d? Destination = null);

internal sealed class RaidTestStatus
{
    private const string ReachedRegionKey = "rustremover.testReachedPlayerRegion";
    private const double MovementThresholdSquared = .25;
    private const long StallMilliseconds = 8000;
    private readonly ICoreServerAPI api;
    private readonly RustRaids raids;
    private readonly PlayerRegions regions;
    private readonly RaidSabotage sabotage;
    private readonly Infiltration infiltration;
    private readonly RaidTestHistory history;
    private readonly Dictionary<long, (Entity Actor, MotionSample Motion)> tracked = new();

    internal sealed class MotionSample
    {
        private Vec3d? lastProgress;
        private long sinceProgress;
        private int dimension;

        internal void Observe(Vec3d position, int currentDimension, long now, bool shouldMove)
        {
            if (!shouldMove)
            {
                lastProgress = null;
                return;
            }
            if (lastProgress == null || dimension != currentDimension ||
                lastProgress.SquareDistanceTo(position) >= MovementThresholdSquared)
            {
                lastProgress = position.Clone();
                sinceProgress = now;
                dimension = currentDimension;
            }
        }

        internal bool IsStalled(long now) => lastProgress != null && now - sinceProgress >= StallMilliseconds;
    }

    internal RaidTestStatus(ICoreServerAPI api, RustRaids raids, PlayerRegions regions)
    {
        this.api = api;
        this.raids = raids;
        this.regions = regions;
        sabotage = api.ModLoader.GetModSystem<RaidSabotage>();
        infiltration = api.ModLoader.GetModSystem<Infiltration>();
        history = api.ModLoader.GetModSystem<RaidTestHistory>();
        api.Event.OnEntitySpawn += Track;
        api.Event.OnEntityLoaded += Track;
        api.Event.OnEntityDespawn += (actor, _) => tracked.Remove(actor.EntityId);
        api.Event.RegisterGameTickListener(_ => Sample(), 750);
    }

    private void Track(Entity actor)
    {
        if (RustRaids.TestRaidOrder(actor) != null) tracked.TryAdd(actor.EntityId, (actor, new MotionSample()));
    }

    private void Sample()
    {
        long now = api.World.ElapsedMilliseconds;
        foreach (var (actor, motion) in tracked.Values)
        {
            if (!actor.Alive || RustRaids.TestRaidOrder(actor) is not { } order) continue;
            RecordArrival(actor, regions.Contains(order.GetString("target"), actor.Pos.AsBlockPos));
            motion.Observe(actor.Pos.XYZ, actor.Pos.Dimension, now, CurrentIntent(actor).Intent.Moving);
            history.ObserveArrival(actor);
            if (motion.IsStalled(now)) RaidTestHistory.PathProblemAt(actor, RaidTestHistory.StallProblem);
        }
    }

    internal static bool HasReached(Entity actor) => actor.Attributes.GetBool(ReachedRegionKey);

    private static bool RecordArrival(Entity actor, bool inside)
    {
        if (HasReached(actor)) return true;
        if (inside) actor.Attributes.SetBool(ReachedRegionKey, true);
        return inside;
    }

    internal string Report(string uid)
    {
        var actors = raids.TestRaiders(uid).OrderBy(actor => actor.EntityId).ToArray();
        if (actors.Length == 0) return "You have no loaded test raiders.";

        bool hasRegion = regions.HasSnapshot(uid);
        long now = api.World.ElapsedMilliseconds;
        int reached = 0;
        int inside = 0;
        var lines = new List<string>();
        foreach (var actor in actors)
        {
            var position = actor.Pos.AsBlockPos;
            bool inRegion = regions.Contains(uid, position);
            bool arrived = RecordArrival(actor, inRegion);
            if (arrived) reached++;
            if (inRegion) inside++;
            var (intent, failedAt) = CurrentIntent(actor);
            string regionStatus = inRegion ? "inside" : arrived ? "reached, now outside" : hasRegion ? "outside, entry not observed" : "region unknown";
            string movement = intent.Moving && tracked.TryGetValue(actor.EntityId, out var entry) && entry.Motion.IsStalled(now)
                ? "possibly stuck (no movement for 8 s)"
                : failedAt != null ? $"last path failed near {Coordinates(failedAt)}" : intent.Action;
            lines.Add($"{actor.Code?.Path ?? "raider"} #{actor.EntityId} at {Coordinates(position)} | {regionStatus} | {movement}{DescribeTarget(intent)}");
        }

        string summary = hasRegion
            ? $"Test raid: {reached}/{actors.Length} loaded raiders reached your PlayerRegion, {inside} inside now."
            : $"Test raid: {actors.Length} loaded raiders. Your PlayerRegion has no survey.";
        return summary + "\n" + string.Join("\n", lines);
    }

    private (RaidIntent Intent, BlockPos? FailedAt) CurrentIntent(Entity actor)
    {
        var ai = actor.GetBehavior<EntityBehaviorTaskAI>();
        var manager = ai?.TaskManager;
        var active = manager?.ActiveTasksBySlot?.FirstOrDefault(task => task != null);
        var raid = manager?.GetTask<AiTaskRaidStronghold>();
        if (DrifterHunting.IsEating(actor)) return (new RaidIntent("feeding after a kill"), null);
        if (sabotage.ActiveTarget(actor.EntityId) is { } block)
            return (new RaidIntent("sabotaging", Block: block), null);
        if (infiltration.TestIntent(actor.EntityId, (active as AiTaskInfiltrationMove)?.Intent) is { } mission)
            return (mission, null);

        bool moving = active != null && ai?.PathTraverser is { } path && (path.Active || !path.Ready);
        if (active is AiTaskRaidWolf wolf) return (new RaidIntent("pursuing", moving, Target: wolf.Target), null);
        if (active is AiTaskBaseTargetable { TargetEntity: { Alive: true } target })
            return (new RaidIntent(moving ? "pursuing" : "engaging", moving, Target: target), null);

        RaidIntent? task = active switch
        {
            AiTaskRaidStronghold route => route.Intent,
            AiTaskRadopo radopo => radopo.Intent,
            AiTaskLogimar beetle => beetle.Intent,
            AiTaskRustmooseRam moose => moose.Intent,
            AiTaskInfiltrationMove infiltrationMove => infiltrationMove.Intent,
            AiTaskInfantryBite bite => bite.Intent,
            _ => null
        };
        if (task is { } objective)
            return (objective, active is AiTaskRaidStronghold && !objective.Moving ? raid?.RecentPathFailure : null);
        if (raid?.RecentPathFailure is { } failedAt) return (new RaidIntent("looking for another route"), failedAt);
        if (raid?.HoldingAfterKill == true) return (new RaidIntent("pausing after a kill"), null);
        if (moving)
            return (new RaidIntent("moving", true, Destination: ai?.PathTraverser?.CurrentTarget), null);
        return (new RaidIntent(active != null && AiTaskRegistry.TaskCodes.TryGetValue(active.GetType(), out string? code)
            ? $"running {code}"
            : "waiting for an objective"), null);
    }

    private string DescribeTarget(RaidIntent intent)
    {
        if (intent.Target is { } target)
        {
            string name = target is EntityPlayer { Player: { } player } ? player.PlayerName : target.Code?.Path ?? "entity";
            return $" | target {name} #{target.EntityId}";
        }
        if (intent.Block is { } block)
        {
            var blocks = api.World.BlockAccessor;
            string? name = RustRaids.Loaded(blocks, block) ? blocks.GetBlock(block, BlockLayersAccess.Solid).Code?.Path : null;
            return $" | target {name ?? "block"} at {Coordinates(block)}";
        }
        if (intent.Waypoint is { } waypoint) return $" | waypoint {Coordinates(waypoint)}";
        if (intent.Destination is { } destination)
            return $" | waypoint {Math.Floor(destination.X)}, {Math.Floor(destination.Y)}, {Math.Floor(destination.Z)}";
        return "";
    }

    private static string Coordinates(BlockPos at) => $"{at.X}, {at.Y}, {at.Z}";
}
