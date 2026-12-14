using System.Reflection;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace RustRemover;

public sealed class HighArchvalkoyevRegistration : ModSystem
{
    public override void Start(ICoreAPI api) => api.RegisterEntity("RustRemoverHighArchvalkoyev", typeof(EntityHighArchvalkoyev));
}

public sealed class EntityHighArchvalkoyev : EntityAgent
{
    private const double Range = 24;
    internal const int SmiteBeams = 6;
    internal const int SmiteDurationMs = 2000;
    private static readonly AssetLocation SpearCode = new("retrotale:arch-spear");
    private Vec3d? smiteCenter;
    private long smiteStarted;
    private long nextPulse;
    private long nextAttack;
    private int attackIndex;
    private bool warnedAboutSpear;

    public override void OnGameTick(float dt)
    {
        base.OnGameTick(dt);
        if (World.Side != EnumAppSide.Server || !Alive) return;
        long now = World.ElapsedMilliseconds;
        if (smiteCenter != null)
        {
            if (now - smiteStarted >= SmiteDurationMs) smiteCenter = null;
            else if (now >= nextPulse)
            {
                PulseSmite(smiteCenter, (now - smiteStarted) / 1000d);
                nextPulse = now + 250;
            }
            return;
        }
        if (now < nextAttack) return;
        var origin = Pos.XYZ;
        var target = World.GetEntitiesAround(origin, (float)Range, 8, other =>
                IsHostile(other) && origin.SquareDistanceTo(other.Pos.XYZ) <= Range * Range)
            .OrderBy(other => origin.SquareDistanceTo(other.Pos.XYZ))
            .FirstOrDefault(other => EntityLongInsect.ClearLine(World, origin.AddCopy(0, 1.7, 0), other.Pos.XYZ.AddCopy(0, 1, 0)));
        nextAttack = now + (target == null ? 500 : 5000);
        if (target == null) return;

        var delta = target.Pos.XYZ - origin;
        Pos.Yaw = (float)Math.Atan2(delta.X, delta.Z);
        AnimManager?.StartAnimation("attack");
        switch (attackIndex++ % 4)
        {
            case 0:
                if (!ThrowSpear(target)) Strike(target, 11);
                break;
            case 1:
                Strike(target, 11);
                break;
            case 2:
                if (target.GetBehavior<EntityBehaviorHealth>() is { Health: > 1 } health)
                    Strike(target, Math.Min(health.Health - 1, health.Health * .5f + 1));
                break;
            case 3:
                smiteCenter = target.Pos.XYZ.Clone();
                smiteStarted = nextPulse = now;
                break;
        }
    }

    private bool IsHostile(Entity other)
    {
        if (other is not EntityAgent { Alive: true, Teleporting: false } || other == this || other.Pos.Dimension != Pos.Dimension)
            return false;
        if (other is EntityPlayer { Player: IServerPlayer player })
        {
            string? uid = Attributes.GetTreeAttribute(RustOutposts.OrderKey)?.GetString("uid");
            return player.WorldData.CurrentGameMode == EnumGameMode.Survival &&
                (string.IsNullOrEmpty(uid) || uid == player.PlayerUID);
        }
        return ThreatSystem.GetFaction(other.Code) is RaidFaction.Rust or RaidFaction.Machine or RaidFaction.Fungal;
    }

    private bool ThrowSpear(Entity victim)
    {
        if (World.GetEntityType(SpearCode) is { } props && World.ClassRegistry.CreateEntity(props) is { } spear &&
            spear.GetType().GetMethod("SetFlight", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                [typeof(Entity), typeof(Entity)]) is { } setup)
        {
            setup.Invoke(spear, [this, victim]);
            World.SpawnEntity(spear);
            return true;
        }
        if (!warnedAboutSpear)
        {
            warnedAboutSpear = true;
            World.Logger.Warning("[rustremover] High Archvalkoyev is using lightning because the RetroTale returning spear is unavailable.");
        }
        return false;
    }

    internal static Vec3d BeamOffset(int index, double elapsed)
    {
        if (index == 0) return new Vec3d();
        double angle = Math.Tau * (index - 1) / (SmiteBeams - 1) + elapsed * 2.6;
        return new Vec3d(Math.Cos(angle) * 2.65, 0, Math.Sin(angle) * 2.65);
    }

    private void PulseSmite(Vec3d center, double elapsed)
    {
        var struck = new HashSet<long>();
        for (int i = 0; i < SmiteBeams; i++)
        {
            var foot = center + BeamOffset(i, elapsed);
            float width = i == 0 ? 1.1f : .48f;
            var sky = foot.AddCopy(0, 15, 0);
            var color = Code.Path switch
            {
                "archvalkoyev-life" => ColorUtil.ToRgba(245, 138, 252, 160),
                "archvalkoyev-time" => ColorUtil.ToRgba(245, 162, 173, 255),
                _ => ColorUtil.ToRgba(245, 113, 250, 239)
            };
            for (int y = 0; y < 15; y += 3)
            {
                var point = foot.AddCopy(0, y, 0);
                World.SpawnParticles(new SimpleParticleProperties(i == 0 ? 11 : 5, i == 0 ? 14 : 7, color,
                    point.AddCopy(-width * .48, 0, -width * .48), point.AddCopy(width * .48, 3, width * .48),
                    new Vec3f(0, -4, 0), new Vec3f(0, -2, 0), .24f, 0, width * .38f, width * .62f, EnumParticleModel.Quad)
                { LightEmission = color });
            }
            foreach (var other in World.GetEntitiesAround(foot.AddCopy(0, 6, 0), width, 9, IsHostile))
            {
                var chest = other.Pos.XYZ.AddCopy(0, 1, 0);
                if (chest.Y < foot.Y - .75 || chest.Y > sky.Y ||
                    foot.HorizontalSquareDistanceTo(chest.X, chest.Z) > width * width ||
                    !EntityLongInsect.ClearLine(World, chest.AddCopy(0, .1, 0), chest.AddCopy(0, 1.6, 0)) ||
                    !struck.Add(other.EntityId)) continue;
                Strike(other, i == 0 ? 12 : 9);
            }
        }
    }

    private void Strike(Entity victim, float damage)
    {
        victim.ReceiveDamage(new DamageSource
        {
            Source = EnumDamageSource.Entity, SourceEntity = this, Type = EnumDamageType.Electricity,
            DamageTier = 3, KnockbackStrength = .2f
        }, damage);
    }
}
