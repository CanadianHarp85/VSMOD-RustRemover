using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace RustRemover;

public sealed class RaidProgressHud : ModSystem
{
    private ICoreClientAPI? client;
    private RaidHud? hud;
    private long listener;

    public override bool ShouldLoad(EnumAppSide side) => side == EnumAppSide.Client;

    public override void StartClientSide(ICoreClientAPI api)
    {
        client = api;
        hud = new RaidHud(api);
        listener = api.Event.RegisterGameTickListener(_ => hud?.Update(), 250);
    }

    public override void Dispose()
    {
        if (client != null) client.Event.UnregisterGameTickListener(listener);
        hud?.Dispose();
        hud = null;
    }

    private sealed class RaidHud(ICoreClientAPI api) : HudElement(api)
    {
        private sealed record View(RaidFaction Faction, int Remaining, int Defeated, int Total, string Focus, bool Pursuing,
            int SequenceWave, int SequenceLength, int? Countdown, int CountdownLength, bool CountdownPaused, bool CountdownManuallyPaused);
        private View? previous;

        internal void Update()
        {
            var progress = capi.World.Player?.Entity?.WatchedAttributes.GetTreeAttribute(RaidWaves.HudKey);
            if (progress == null)
            {
                if (IsOpened()) TryClose();
                previous = null;
                return;
            }
            var view = new View((RaidFaction)progress.GetInt("faction"), progress.GetInt("remaining"), progress.GetInt("defeated"),
                progress.GetInt("total"), progress.GetString("focus", ""), progress.GetBool("pursuing"),
                progress.GetInt(RustRaids.SequenceWaveKey), progress.GetInt("sequenceLength"),
                progress.HasAttribute("countdown") ? progress.GetInt("countdown") : null,
                progress.GetInt("countdownLength", RaidTestCommands.DefaultBreakSeconds), progress.GetBool("countdownPaused"),
                progress.GetBool("countdownManuallyPaused"));
            if (view == previous && IsOpened()) return;
            previous = view;
            string faction = Lang.Get($"rustremover:faction-{view.Faction.ToString().ToLowerInvariant()}");
            string title = view.Countdown != null
                ? Lang.Get("rustremover:raid-hud-next-wave", view.SequenceWave, view.SequenceLength, faction)
                : view.SequenceWave > 0 && view.SequenceWave <= view.SequenceLength
                ? Lang.Get("rustremover:raid-hud-sequence-title", view.SequenceWave, view.SequenceLength, faction, view.Remaining, view.Total)
                : Lang.Get("rustremover:raid-hud-title", faction, view.Remaining, view.Total);
            string objective = Objective(view);
            if (SingleComposer == null)
            {
                var bounds = ElementBounds.FixedSize(EnumDialogArea.CenterTop, 330, 68).WithFixedAlignmentOffset(0, 76);
                SingleComposer = capi.Gui.CreateCompo("rustremover-raid-progress", bounds)
                    .AddShadedDialogBG(ElementBounds.Fixed(0, 0, 330, 68), false, 4)
                    .AddDynamicText(title, CairoFont.WhiteSmallText(), ElementBounds.Fixed(12, 7, 306, 20), "title")
                    .AddStatbar(ElementBounds.Fixed(12, 29, 306, 9), [0.87, 0.55, 0.22, 1], "progress")
                    .AddDynamicText(objective, CairoFont.WhiteDetailText(), ElementBounds.Fixed(12, 44, 306, 20), "objective")
                    .Compose();
            }
            else
            {
                SingleComposer.GetDynamicText("title").SetNewText(title);
                SingleComposer.GetDynamicText("objective").SetNewText(objective);
            }
            if (view.Countdown is int seconds)
                SingleComposer.GetStatbar("progress").SetValues(seconds, 0, Math.Max(1, view.CountdownLength));
            else SingleComposer.GetStatbar("progress").SetValues(view.Defeated, 0, Math.Max(1, view.Total));
            if (!IsOpened()) TryOpen(false);
        }

        private static string Objective(View view)
        {
            if (view.Countdown is int seconds)
            {
                if (view.CountdownManuallyPaused) return Lang.Get("rustremover:raid-hud-countdown-manually-paused", seconds);
                if (view.CountdownPaused) return Lang.Get("rustremover:raid-hud-countdown-paused", seconds);
                return seconds > 0 ? Lang.Get("rustremover:raid-hud-countdown", seconds) : Lang.Get("rustremover:raid-hud-waiting");
            }
            if (view.Remaining == 0)
                return Lang.Get(view.Defeated == view.Total ? "rustremover:raid-hud-cleared" : "rustremover:raid-hud-ended");
            if (view.Focus.Length == 0)
                return Lang.Get(view.Pursuing ? "rustremover:raid-hud-defender" : "rustremover:raid-hud-stronghold");
            var code = new AssetLocation(view.Focus);
            string name = Lang.GetIfExists($"{code.Domain}:block-{code.Path}") ?? code.Path.Replace('-', ' ');
            return Lang.Get("rustremover:raid-hud-target", name);
        }
    }
}
