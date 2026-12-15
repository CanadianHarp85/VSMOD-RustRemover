using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace RustRemover;

public sealed class RaidTestCommands : ModSystem
{
    private const string FactionNames = "rust, machine, insect, fungal, haunting, temporal, or void";
    private const string SequenceSaveKey = "rustremover.test-raid-sequences";
    internal const int DefaultBreakSeconds = 15;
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
    private ICoreServerAPI server = null!;
    private Dictionary<string, Sequence> sequences = new();

    private sealed record Sequence(Strongholds.Site Anchor)
    {
        public int WavesStarted { get; set; }
        public int BreakSeconds { get; init; } = DefaultBreakSeconds;
        public int? BreakOverrideSeconds { get; set; }
        public long? RemainingBreakMs { get; set; }
        public bool ManuallyPaused { get; set; }
        [JsonIgnore]
        public long? BreakTickAt { get; set; }
        [JsonIgnore]
        public string? LastWaitMessage { get; set; }
    }

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Server;

    public override void StartServerSide(ICoreServerAPI api)
    {
        // Let the standalone helper register the command in profiles that still have it enabled.
        if (api.ModLoader.IsModEnabled("rustremoverraidtest")) return;
        server = api;
        raids = api.ModLoader.GetModSystem<RustRaids>();
        strongholds = api.ModLoader.GetModSystem<Strongholds>();
        regions = api.ModLoader.GetModSystem<PlayerRegions>();
        history = api.ModLoader.GetModSystem<RaidTestHistory>();
        status = new RaidTestStatus(api, raids, regions);
        api.Event.SaveGameLoaded += LoadSequences;
        api.Event.GameWorldSave += () =>
            api.WorldManager.SaveGame.StoreData(SequenceSaveKey, JsonSerializer.SerializeToUtf8Bytes(sequences));
        api.Event.RegisterGameTickListener(_ => AdvanceSequences(), 500);
        api.ChatCommands.Create("rrtestraid")
            .WithDescription("Start, inspect, report on, or clear a test raid")
            .RequiresPrivilege(Privilege.controlserver)
            .RequiresPlayer()
            .WithArgs(api.ChatCommands.Parsers.Word("faction-all-break-next-pause-resume-status-report-or-clear"),
                api.ChatCommands.Parsers.OptionalWord("break-seconds-or-report-selector"))
            .HandleWith(Execute);
    }

    private TextCommandResult Execute(TextCommandCallingArgs args)
    {
        string argument = (string)args[0];
        string? option = args.ArgCount > 1 ? args[1] as string : null;
        string uid = args.Caller.Player.PlayerUID;
        if (argument.Equals("report", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(option)) return TextCommandResult.Success(history.Report(uid));
            if (option.Equals("all", StringComparison.OrdinalIgnoreCase))
                return TextCommandResult.Success(history.ReportAll(uid));
            return Factions.TryGetValue(option, out var requested)
                ? TextCommandResult.Success(history.Report(uid, requested))
                : TextCommandResult.Error($"Choose a faction ({FactionNames}) or use /rrtestraid report all.");
        }
        bool runAll = argument.Equals("all", StringComparison.OrdinalIgnoreCase);
        bool setBreak = argument.Equals("break", StringComparison.OrdinalIgnoreCase);
        int breakSeconds = DefaultBreakSeconds;
        if (setBreak || !string.IsNullOrEmpty(option))
        {
            if (!runAll && !setBreak)
                return TextCommandResult.Error("Use the optional faction or all argument with /rrtestraid report. Set break seconds with /rrtestraid all or /rrtestraid break.");
            if (!int.TryParse(option, NumberStyles.None, CultureInfo.InvariantCulture, out breakSeconds))
                return TextCommandResult.Error($"Use /rrtestraid {(setBreak ? "break" : "all")} <seconds> with a whole number between 0 and 2147483647.");
        }
        if (setBreak)
            return SetBreakTime(uid, args.Caller.Player.Entity, breakSeconds);
        if (argument.Equals("next", StringComparison.OrdinalIgnoreCase))
            return SkipCountdown(uid, args.Caller.Player.Entity);
        if (argument.Equals("pause", StringComparison.OrdinalIgnoreCase))
            return SetCountdownPaused(uid, args.Caller.Player.Entity, true);
        if (argument.Equals("resume", StringComparison.OrdinalIgnoreCase))
            return SetCountdownPaused(uid, args.Caller.Player.Entity, false);
        if (argument.Equals("status", StringComparison.OrdinalIgnoreCase))
            return TextCommandResult.Success(status.Report(uid));
        if (argument.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            bool cancelled = sequences.Remove(uid);
            var members = raids.TestRaiders(uid).ToArray();
            foreach (var entity in members) entity.Die(EnumDespawnReason.Expire);
            history.Clear(uid);
            return TextCommandResult.Success($"Cleared {members.Length} loaded test raiders." +
                (cancelled ? " Cancelled the remaining waves." : ""));
        }
        if (!Factions.TryGetValue(argument, out var faction) && !runAll)
            return TextCommandResult.Error("Use /rrtestraid all [seconds], break <seconds>, a faction name, next, pause, resume, status, report, or clear.");
        if (args.Caller.Player.Entity is not { Alive: true, Teleporting: false } player || player.Pos.Dimension != 0)
            return TextCommandResult.Error("Run this while alive in the Overworld.");
        if (sequences.ContainsKey(uid) || IsWaveActive(uid))
            return TextCommandResult.Error("Finish the current test wave or run /rrtestraid clear.");

        var site = strongholds.GetRaidAnchor(uid, player);
        if (site == null || !NearAnchor(player, site)) site = new Strongholds.Site(player.Pos.AsBlockPos);
        if (runAll) faction = RustOutposts.Factions[0];
        if (StartWave(uid, player, site, faction, runAll ? 1 : 0) is { } error) return TextCommandResult.Error(error);
        if (!runAll) return TextCommandResult.Success($"{faction} test raid started.");
        sequences.Add(uid, new Sequence(site) { WavesStarted = 1, BreakSeconds = breakSeconds });
        return TextCommandResult.Success($"Wave 1/{RustOutposts.Factions.Length} started ({faction}). There is a {breakSeconds}-second break between waves.");
    }

    private bool IsWaveActive(string uid) => history.IsActive(uid) || raids.TestRaiders(uid).Any();

    internal int SequenceWaveFor(string uid, RaidFaction faction) =>
        sequences.TryGetValue(uid, out var sequence) && sequence.WavesStarted > 0 &&
        sequence.WavesStarted <= RustOutposts.Factions.Length && RustOutposts.Factions[sequence.WavesStarted - 1] == faction
            ? sequence.WavesStarted : 0;

    private Sequence? PendingSequence(string uid) =>
        sequences.TryGetValue(uid, out var sequence) && sequence.WavesStarted > 0 &&
        sequence.WavesStarted < RustOutposts.Factions.Length ? sequence : null;

    internal (RaidFaction Faction, int Wave, int Seconds, bool Paused, bool ManuallyPaused, int BreakSeconds)? UpcomingWave(string uid, Entity player)
    {
        if (PendingSequence(uid) is not { RemainingBreakMs: long remaining } sequence) return null;
        return (RustOutposts.Factions[sequence.WavesStarted], sequence.WavesStarted + 1,
            (int)Math.Ceiling(remaining / 1000d), sequence.ManuallyPaused || !ReadyForWave(player, sequence.Anchor),
            sequence.ManuallyPaused, sequence.BreakOverrideSeconds ?? sequence.BreakSeconds);
    }

    private static bool NearAnchor(Entity player, Strongholds.Site site) =>
        player.Pos.Dimension == site.Dimension &&
        player.Pos.XYZ.SquareDistanceTo(site.X + .5, site.Y, site.Z + .5) <= 24 * 24;

    private static bool ReadyForWave(Entity? player, Strongholds.Site site) =>
        player is { Alive: true, Teleporting: false } && NearAnchor(player, site);

    private TextCommandResult SkipCountdown(string uid, Entity? player)
    {
        if (PendingSequence(uid) is not { } sequence)
            return TextCommandResult.Error("There is no next wave queued by /rrtestraid all.");
        if (IsWaveActive(uid))
            return TextCommandResult.Error("The current wave must end before starting the next one.");
        if (player == null || !ReadyForWave(player, sequence.Anchor))
            return TextCommandResult.Error("Return to the raid area while alive to start the next wave.");
        string? error = StartNextWave(uid, player, sequence, out var faction);
        return error == null
            ? TextCommandResult.Success(WaveStartedMessage(sequence, faction))
            : TextCommandResult.Error(error);
    }

    private TextCommandResult SetCountdownPaused(string uid, Entity? player, bool paused)
    {
        if (PendingSequence(uid) is not { } sequence)
            return TextCommandResult.Error("There is no next wave queued by /rrtestraid all.");
        if (IsWaveActive(uid))
            return TextCommandResult.Error("Pause and resume are available between waves.");
        if (sequence.ManuallyPaused == paused)
            return TextCommandResult.Error(paused ? "The countdown is already manually paused." : "The countdown is not manually paused.");

        bool ready = ReadyForWave(player, sequence.Anchor);
        long now = server.World.ElapsedMilliseconds;
        sequence.RemainingBreakMs ??= sequence.BreakSeconds * 1000L;
        if (paused && ready) UpdateCountdown(sequence, now);
        sequence.ManuallyPaused = paused;
        sequence.BreakTickAt = !paused && ready ? now : null;
        sequence.LastWaitMessage = null;
        if (paused) return TextCommandResult.Success("Countdown paused. Use /rrtestraid resume when you're ready.");
        return TextCommandResult.Success(ready ? "Countdown resumed." : "Countdown will resume when you return to the raid area.");
    }

    private TextCommandResult SetBreakTime(string uid, Entity? player, int seconds)
    {
        if (PendingSequence(uid) is not { } sequence)
            return TextCommandResult.Error("There is no next wave queued by /rrtestraid all.");
        if (IsWaveActive(uid))
            return TextCommandResult.Error("The break time can only be changed between waves.");

        bool paused = sequence.ManuallyPaused || !ReadyForWave(player, sequence.Anchor);
        sequence.BreakOverrideSeconds = seconds;
        sequence.RemainingBreakMs = seconds * 1000L;
        sequence.BreakTickAt = paused ? null : server.World.ElapsedMilliseconds;
        return TextCommandResult.Success($"Set the current break to {seconds}s." + (paused ? " The countdown is still paused." : ""));
    }

    private static void UpdateCountdown(Sequence sequence, long now)
    {
        if (sequence.BreakTickAt is long previousTick && sequence.RemainingBreakMs is long remaining)
            sequence.RemainingBreakMs = Math.Max(0, remaining - Math.Max(0, now - previousTick));
        sequence.BreakTickAt = now;
    }

    private string? StartNextWave(string uid, Entity player, Sequence sequence, out RaidFaction faction)
    {
        faction = RustOutposts.Factions[sequence.WavesStarted];
        if (StartWave(uid, player, sequence.Anchor, faction, sequence.WavesStarted + 1) is { } error) return error;
        sequence.LastWaitMessage = null;
        sequence.BreakOverrideSeconds = null;
        sequence.RemainingBreakMs = null;
        sequence.ManuallyPaused = false;
        sequence.BreakTickAt = null;
        sequence.WavesStarted++;
        return null;
    }

    private static string WaveStartedMessage(Sequence sequence, RaidFaction faction) =>
        $"Wave {sequence.WavesStarted}/{RustOutposts.Factions.Length} started ({faction}).";

    private string? StartWave(string uid, Entity player, Strongholds.Site site, RaidFaction faction, int sequenceWave)
    {
        var anchor = site.Position();
        var sites = raids.FindGroup(anchor, player.Pos.XYZ, 5);
        if (sites.Count < 5) return "No suitable spawn site. Use an area with flat open ground around the target.";
        regions.RefreshForTest(uid, site);
        return raids.SpawnTestRaid(sites, anchor, uid, faction, sequenceWave) ? null :
            "The raid roster could not spawn. Check that the required mods are loaded.";
    }

    private void AdvanceSequences()
    {
        foreach (var (uid, sequence) in sequences.ToArray())
        {
            if (IsWaveActive(uid)) continue;
            if (server.World.PlayerByUid(uid) is not IServerPlayer { ConnectionState: EnumClientState.Playing } player)
            {
                sequence.BreakTickAt = null;
                continue;
            }
            if (sequence.WavesStarted >= RustOutposts.Factions.Length)
            {
                sequences.Remove(uid);
                Notify(player, history.ReportAll(uid));
                continue;
            }
            sequence.RemainingBreakMs ??= sequence.BreakSeconds * 1000L;
            if (sequence.ManuallyPaused) continue;
            if (!ReadyForWave(player.Entity, sequence.Anchor))
            {
                sequence.BreakTickAt = null;
                const string returnMessage = "Return within 24 blocks of the original raid target to resume the countdown.";
                if (player.Entity is { Alive: true, Teleporting: false } && sequence.LastWaitMessage != returnMessage)
                    Notify(player, returnMessage);
                sequence.LastWaitMessage = returnMessage;
                continue;
            }
            UpdateCountdown(sequence, server.World.ElapsedMilliseconds);
            if (sequence.RemainingBreakMs > 0)
            {
                sequence.LastWaitMessage = null;
                continue;
            }
            string? wait = StartNextWave(uid, player.Entity, sequence, out var faction);
            if (wait != null)
            {
                if (wait != sequence.LastWaitMessage) Notify(player, $"Waiting to start the {faction} wave. {wait}");
                sequence.LastWaitMessage = wait;
                continue;
            }
            Notify(player, WaveStartedMessage(sequence, faction));
        }
    }

    private void LoadSequences()
    {
        if (server.WorldManager.SaveGame.GetData(SequenceSaveKey) is not { } data) return;
        try { sequences = JsonSerializer.Deserialize<Dictionary<string, Sequence>>(data) ?? new(); }
        catch (JsonException error) { server.Logger.Warning("[rustremover] Could not load test raid sequences: {0}", error.Message); }
    }

    private static void Notify(IServerPlayer player, string message) =>
        player.SendMessage(GlobalConstants.GeneralChatGroup, message, EnumChatType.Notification);
}
