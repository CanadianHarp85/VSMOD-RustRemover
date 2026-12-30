using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class DrifterHunting : ModSystem
{
    private static readonly AssetLocation Crunch = new("game:sounds/player/eat_crunchy");
    private TagSetFast mechanical;
    private bool hasMechanicalTag;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void Start(ICoreAPI api)
    {
        if (!AiTaskRegistry.TaskCodes.ContainsKey(typeof(AiTaskDrifterHunt)))
            AiTaskRegistry.Register<AiTaskDrifterHunt>("rustremover-drifter-hunt");
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        api.Event.ServerRunPhase(EnumServerRunPhase.RunGame, () =>
            hasMechanicalTag = api.EntityTagRegistry.TryCreateTagSet(out mechanical,
                (IEnumerable<string>)new[] { "mechanical" }) == TagRegistryError.None);
        api.Event.OnEntitySpawn += Attach;
        api.Event.OnEntityLoaded += Attach;
        api.Event.OnEntityDeath += OnDeath;
    }

    private void Attach(Entity actor)
    {
        if (actor is not EntityAgent agent || !IsDrifter(actor) ||
            agent.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is not { } manager ||
            manager.GetTask<AiTaskDrifterHunt>() != null) return;
        var hunt = new AiTaskDrifterHunt(agent, this);
        manager.AddTask(hunt);
        hunt.AfterInitialize();
        manager.OnShouldExecuteTask += _ => !hunt.Eating;
    }

    internal static bool IsDrifter(Entity actor) =>
        actor.Code is { Domain: "game" or "rustremover", Path: var path } &&
        path.StartsWith("drifter-", StringComparison.Ordinal);

    internal bool IsFood(Entity victim)
    {
        if (victim is not EntityAgent || victim is EntityPlayer || victim.Code is not { } code) return false;
        return code.Path.Split('-', 2)[0] is "chicken" or "robot" or "automaton" or "mechhelper" ||
            hasMechanicalTag && victim.Properties.Tags.Overlaps(mechanical) ||
            ThreatSystem.GetFaction(code) == RaidFaction.Machine;
    }

    internal static bool IsEating(Entity actor) => IsDrifter(actor) &&
        actor.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager?.GetTask<AiTaskDrifterHunt>()?.Eating == true;

    private void OnDeath(Entity victim, DamageSource source)
    {
        if (source?.GetCauseEntity() is not EntityAgent { Alive: true } hunter || !IsDrifter(hunter) ||
            !IsFood(victim) || hunter.Pos.Dimension != victim.Pos.Dimension ||
            hunter.GetBehavior<EntityBehaviorTaskAI>()?.TaskManager is not { } manager ||
            manager.GetTask<AiTaskDrifterHunt>() is not { } hunt || hunt.Eating) return;

        hunt.BeginMeal();
        // A lethal hit may be inside a task's ContinueExecute. Stop its manager after that call returns.
        hunter.World.Api.Event.EnqueueMainThreadTask(() =>
        {
            if (!hunter.Alive || !hunt.Eating) return;
            manager.StopTasks();
            Feed(hunter, hunt);
        }, "rustremover-drifter-meal");
    }

    private static void Feed(EntityAgent hunter, AiTaskDrifterHunt hunt)
    {
        if (!hunter.Alive || !hunt.Eating) return;
        hunter.World.PlaySoundAt(Crunch, hunter, null, true, 12, .8f);
        hunter.AnimManager?.StartAnimation("standattack");
        hunter.World.Api.Event.RegisterCallback(_ => Feed(hunter, hunt), 2500);
    }
}

internal sealed class AiTaskDrifterHunt : AiTaskBase
{
    private readonly DrifterHunting hunting;
    private Entity? prey;
    private Vec3d? destination;
    private bool stopped;
    private long nextBite;
    private long mealUntil;

    internal AiTaskDrifterHunt(EntityAgent agent, DrifterHunting hunting)
        : base(agent, JsonObject.FromJson("{}"), JsonObject.FromJson("{}"))
    {
        this.hunting = hunting;
        Id = "rustremover-drifter-hunt";
        Priority = 1.45f;
        Slot = 0;
        MinCooldownMs = 1000;
        MaxCooldownMs = 2000;
        timeout = TimeSpan.FromSeconds(20);
    }

    internal bool Eating => world.ElapsedMilliseconds < mealUntil;
    internal void BeginMeal() => mealUntil = world.ElapsedMilliseconds + 10_000;

    private bool CanHunt() => entity.Alive && !Eating &&
        !entity.Attributes.HasAttribute(RustRaids.RaidKey) && !entity.Attributes.HasAttribute(RustOutposts.OrderKey);

    public override bool ShouldExecute()
    {
        if (!CanHunt() || IsOnCooldown()) return false;
        prey = world.GetNearestEntity(entity.Pos.XYZ, 12, 4, other =>
            other.Alive && other.Pos.Dimension == entity.Pos.Dimension && hunting.IsFood(other));
        if (prey != null) return true;
        ResetCooldown();
        return false;
    }

    public override void StartExecute()
    {
        base.StartExecute();
        stopped = false;
        destination = null;
    }

    public override bool ContinueExecute(float dt)
    {
        if (!CanHunt() || prey is not { Alive: true } target || target.Pos.Dimension != entity.Pos.Dimension ||
            entity.Pos.XYZ.SquareDistanceTo(target.Pos.XYZ) > 16 * 16 || timeoutExceeded() || !base.ContinueExecute(dt))
            return false;

        if (CanBite(entity, target))
        {
            if (destination != null)
            {
                pathTraverser.Stop();
                entity.AnimManager?.StopAnimation("standrun");
                destination = null;
            }
            if (world.ElapsedMilliseconds < nextBite) return true;
            nextBite = world.ElapsedMilliseconds + 1500;
            entity.AnimManager?.StartAnimation("standattack");
            target.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = entity,
                Type = EnumDamageType.PiercingAttack }, 2.5f);
            return target.Alive;
        }

        if (destination == null || destination.SquareDistanceTo(target.Pos.XYZ) > 1)
        {
            destination = target.Pos.XYZ;
            entity.AnimManager?.StartAnimation("standrun");
            stopped = !pathTraverser.NavigateTo_Async(destination, .018f, 1.1f, Stop, Stop, Stop);
        }
        return !stopped;
    }

    private void Stop() => stopped = true;

    internal static bool CanBite(Entity hunter, Entity target) =>
        hunter.Pos.XYZ.SquareDistanceTo(target.Pos.XYZ) <= 1.8 * 1.8 &&
        RaidSabotage.ClearStrike(hunter.World, hunter.Pos.XYZ.AddCopy(0, .65, 0), target.Pos.XYZ.AddCopy(0, .4, 0));

    public override void FinishExecute(bool cancelled)
    {
        pathTraverser.Stop();
        entity.AnimManager?.StopAnimation("standrun");
        prey = null;
        base.FinishExecute(cancelled);
    }
}
