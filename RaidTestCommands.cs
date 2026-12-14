using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class RaidTestCommands : ModSystem
{
    private const string FactionNames = "rust, machine, insect, fungal, haunting, temporal, or void";
    private static readonly Dictionary<string, RaidFaction> Factions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["rust"] = RaidFaction.Rust,
        ["machine"] = RaidFaction.Machine,
        ["insect"] = RaidFaction.Insect,
        ["fungal"] = RaidFaction.Fungal,
        ["haunting"] = RaidFaction.Haunted,
        ["haunted"] = RaidFaction.Haunted,
        ["temporal"] = RaidFaction.Temporal,
        ["void"] = RaidFaction.Void
    };

    private RustRaids raids = null!;
    private Strongholds strongholds = null!;
    private PlayerRegions regions = null!;
    private RaidTestStatus status = null!;
    private RaidTestHistory history = null!;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        // Let the standalone helper register the command in profiles that still have it enabled.
        if (api.ModLoader.IsModEnabled("rustremoverraidtest")) return;
        raids = api.ModLoader.GetModSystem<RustRaids>();
        strongholds = api.ModLoader.GetModSystem<Strongholds>();
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        history = api.ModLoader.GetModSystem<RaidTestHistory>();
        status = new RaidTestStatus(api, raids, regions);
        api.ChatCommands.Create("rrtestraid")
            .WithDescription("Start, inspect, report on, or clear a test raid")
            .RequiresPrivilege(Privilege.controlserver)
            .RequiresPlayer()
            .WithArgs(api.ChatCommands.Parsers.Word("faction-status-report-or-clear"),
                api.ChatCommands.Parsers.OptionalWord("report-faction-or-all"))
            .HandleWith(Execute);
    }

    private TextCommandResult Execute(TextCommandCallingArgs args)
    {
        string argument = (string)args[0];
        string? reportFaction = args.ArgCount > 1 ? args[1] as string : null;
        string uid = args.Caller.Player.PlayerUID;
        if (argument.Equals("report", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(reportFaction)) return TextCommandResult.Success(history.Report(uid));
            if (reportFaction.Equals("all", StringComparison.OrdinalIgnoreCase))
                return TextCommandResult.Success(history.ReportAll(uid));
            return Factions.TryGetValue(reportFaction, out var requested)
                ? TextCommandResult.Success(history.Report(uid, requested))
                : TextCommandResult.Error($"Choose a faction ({FactionNames}) or use /rrtestraid report all.");
        }
        if (!string.IsNullOrEmpty(reportFaction))
            return TextCommandResult.Error("Use the optional faction or all argument with /rrtestraid report.");
        if (argument.Equals("status", StringComparison.OrdinalIgnoreCase))
            return TextCommandResult.Success(status.Report(uid));
        if (argument.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            var members = raids.TestRaiders(uid).ToArray();
            foreach (var entity in members) entity.Die(EnumDespawnReason.Expire);
            history.Clear(uid);
            return TextCommandResult.Success($"Cleared {members.Length} loaded test raiders.");
        }
        if (!Factions.TryGetValue(argument, out var faction))
            return TextCommandResult.Error("Use /rrtestraid rust, machine, insect, fungal, haunting, temporal, void, status, report, or clear.");
        if (args.Caller.Player.Entity is not { Alive: true, Teleporting: false } player || player.Pos.Dimension != 0)
            return TextCommandResult.Error("Run this while alive in the Overworld.");
        if (strongholds.GetRaidAnchor(uid, player) is not { Dimension: 0 } site ||
            player.Pos.XYZ.SquareDistanceTo(site.X + .5, site.Y, site.Z + .5) > 24 * 24)
            return TextCommandResult.Error("Place a Home Beacon and stand within 24 blocks of it.");
        if (raids.TestRaiders(uid).Any() || history.IsActive(uid))
            return TextCommandResult.Error("Finish the current test wave or run /rrtestraid clear.");

        var anchor = site.Position();
        var sites = raids.FindGroup(anchor, player.Pos.XYZ, 5);
        if (sites.Count < 5)
            return TextCommandResult.Error("No suitable spawn site. Use a stronghold with flat open ground around it.");
        regions.Refresh(uid);
        return raids.SpawnTestRaid(sites, anchor, uid, faction)
            ? TextCommandResult.Success($"{faction} test raid started.")
            : TextCommandResult.Error("The raid roster could not spawn. Check that the required mods are loaded.");
    }
}
