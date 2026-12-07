using System;
using System.Linq;
using ClassicUO.Common;
using ClassicUO.Common.Enums;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Processes;
using ClassicUO.Game.UI.MyraWindows.Options;
using ClassicUO.Game.UI.MyraWindows.Options.Tabs;
using ClassicUO.Game.UI.MyraWindows.Theme;
using ClassicUO.Game.UI.MyraWindows.Widgets.Assistant.Agents;
using ClassicUO.Game.UI.MyraWindows.Widgets.Search;
using Myra.Graphics2D;
using Myra.Graphics2D.UI;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Assistant;

public static class GeneralTabContent
{
    private const int RECONNECT_INDENT = 18;

    public static Widget Build() => Build(AgentPageInteraction.InGame);

    internal static Widget Build(AgentPageInteraction interaction)
    {
        Profile profile = ProfileManager.CurrentProfile;
        float gameScale = Client.Game.RenderScale;

        var highlight = MiscTab.HoverHighlightOptions(profile, TazLang.Get("assistant_highlightgameobjects")).Render();
        var cooldowns = BuildConsumableCooldownOptions(profile, interaction.IsDesktop);
        var nameplates = MyraCheckButton.CreateWithCallback(profile.NameOverheadToggled,
            b => profile.NameOverheadToggled = b, TazLang.Get("assistant_shownameplates"));
        var petScaling = MyraCheckButton.CreateWithCallback(profile.EnablePetScaling, b =>
        {
            profile.EnablePetScaling = b;
            if (World.Instance is not { } world)
                return;
            foreach (Mobile mobile in world.Mobiles.Values)
                if (mobile is { IsRenamable: true })
                    mobile.Scale = b ? 0.6f : 1f;
        }, TazLang.Get("assistant_petscaling"), TazLang.Get("assistant_petscaling_tooltip"));
        var outline = MyraCheckButton.CreateWithCallback(profile.OutlineMobilesNotoriety,
            b => profile.OutlineMobilesNotoriety = b, TazLang.Get("assistant_outlinemobiles"));
        var dragDistance = LabeledHorizontalSlider.CreateSliderWithCallback(0, 20, profile.MinGumpMoveDistance,
            v => profile.MinGumpMoveDistance = (int)v);
        var scale = LabeledHorizontalSlider.CreateSliderWithCallback(Constants.MIN_GAME_SCALE * 100, Constants.MAX_GAME_SCALE * 100,
            gameScale * 100, v => gameScale = Math.Clamp(v / 100, Constants.MIN_GAME_SCALE, Constants.MAX_GAME_SCALE), valueSuffix: "%");
        scale.Tooltip = TazLang.Get("assistant_gamescale_tooltip");
        var applyScale = interaction.IsDesktop
            ? DesktopAssistantTheme.ActionButton(TazLang.Get("assistant_apply_scale"), ApplyScale, primary: true)
            : new MyraButton(TazLang.Get("assistant_apply_scale"), ApplyScale);

        var objectDelay = LabeledHorizontalSlider.CreateSliderWithCallback(0, 3000, profile.MoveMultiObjectDelay,
            v => profile.MoveMultiObjectDelay = (int)v, valueSuffix: " ms");
        objectDelay.Tooltip = TazLang.Get("assistant_general_movement_delay_tooltip");
        var autoLootDelay = LabeledHorizontalSlider.CreateSliderWithCallback(0, 3000,
            profile.AutoLootItemMoveDelay ?? profile.MoveMultiObjectDelay,
            v => profile.AutoLootItemMoveDelay = (int)v, valueSuffix: " ms");
        autoLootDelay.Tooltip = TazLang.Get("assistant_autoloot_pickup_delay_tooltip");
        var checkDelay = new MyraButton(TazLang.Get("assistant_autodelaychecker"),
            () => interaction.RunInGame(() => AutomatedObjectDelay.Begin(() => objectDelay.Value = profile.MoveMultiObjectDelay)))
        { Tooltip = TazLang.Get("assistant_autodelaychecker_tooltip") };

        var queueMoves = MyraCheckButton.CreateWithCallback(profile.QueueManualItemMoves, b => profile.QueueManualItemMoves = b,
            TazLang.Get("assistant_queueitemmoves"), TazLang.Get("assistant_queueitemmoves_tooltip"));
        var queueUses = MyraCheckButton.CreateWithCallback(profile.QueueManualItemUses, b => profile.QueueManualItemUses = b,
            TazLang.Get("assistant_queueobjectuses"), TazLang.Get("assistant_queueobjectuses_tooltip"));
        var ownCorpse = MyraCheckButton.CreateWithCallback(profile.AutoOpenOwnCorpse, b => profile.AutoOpenOwnCorpse = b,
            TazLang.Get("assistant_autoopenowncorpse"), TazLang.Get("assistant_autoopenowncorpse_tooltip"));
        var unequipForSpells = MyraCheckButton.CreateWithCallback(profile.AutoUnequipForSpellCasting, b => profile.AutoUnequipForSpellCasting = b,
            TazLang.Get("assistant_autounequipforspellcasting"), TazLang.Get("assistant_autounequipforspellcasting_tooltip"));
        var unequipForPotions = MyraCheckButton.CreateWithCallback(profile.AutoUnequipForPotions, b => profile.AutoUnequipForPotions = b,
            TazLang.Get("assistant_autounequipforpotions"), TazLang.Get("assistant_autounequipforpotions_tooltip"));
        var weather = MyraCheckButton.CreateWithCallback(profile.DisableWeather, b =>
        {
            profile.DisableWeather = b;
            if (b)
                World.Instance?.Weather.Reset();
        }, TazLang.Get("assistant_disableweather"), TazLang.Get("assistant_disableweather_tooltip"));
        var quickHeal = BuildQuickActionCombo(profile.QuickHealAction, a => profile.QuickHealAction = a);
        var quickCure = BuildQuickActionCombo(profile.QuickCureAction, a => profile.QuickCureAction = a);
        var setLastTarget = MyraCheckButton.CreateWithCallback(profile.SingleClickMobileSetsLastTarget,
            b => profile.SingleClickMobileSetsLastTarget = b, TazLang.Get("assistant_singleclicklasttarg"));

        string dragDistanceLabel = TazLang.Get("assistant_mingumpdragdist");
        string scaleLabel = TazLang.Get("assistant_gamescale");
        string delayLabel = TazLang.Get("assistant_general_movement_delay");
        string lootDelayLabel = TazLang.Get("assistant_autoloot_pickup_delay");
        string healLabel = TazLang.Get("assistant_quickhealspell");
        string cureLabel = TazLang.Get("assistant_quickcurespell");

        if (interaction.IsDesktop)
        {
            var desktop = new VerticalStackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Top };
            var startup = DesktopAssistantTheme.Group(TazLang.Get("assistant_loginstartup"),
                [DesktopAssistantForm.Fields(new DesktopAssistantForm.Field(TazLang.Get("assistant_startup_action"),
                    ScriptExecutorTab.BuildAutorunPicker())), .. BuildReconnectRows()]);
            var map = DesktopAssistantTheme.Group(TazLang.Get("world_map"), DesktopAssistantForm.Actions(
                DesktopAssistantTheme.ActionButton(TazLang.Get("assistant_open_detached_map"), DetachedWorldMapWindow.Show, primary: true)));
            desktop.Widgets.Add(new DesktopAssistantForm.SectionPair(startup, map));

            var display = DesktopAssistantTheme.Group(TazLang.Get("assistant_desktop_visuals"),
                DesktopAssistantForm.Fields(new(dragDistanceLabel, dragDistance), new(scaleLabel, scale)),
                DesktopAssistantForm.Actions(applyScale),
                nameplates, petScaling, outline, weather);
            var combat = DesktopAssistantTheme.Group(TazLang.Get("assistant_desktop_combat"),
                DesktopAssistantForm.Fields(new(healLabel, quickHeal), new(cureLabel, quickCure)),
                setLastTarget, unequipForSpells, unequipForPotions);
            desktop.Widgets.Add(new DesktopAssistantForm.SectionPair(display, combat));
            desktop.Widgets.Add(DesktopAssistantTheme.Group(AutoStatLockOptions.Title, AutoStatLockOptions.Build()));

            var highlighting = DesktopAssistantTheme.Group(TazLang.Get("assistant_desktop_highlighting"), highlight);
            var timing = DesktopAssistantTheme.Group(TazLang.Get("assistant_desktop_object_timing"),
                DesktopAssistantForm.Fields(new(delayLabel, objectDelay), new(lootDelayLabel, autoLootDelay)),
                DesktopAssistantForm.Actions(checkDelay), queueMoves, queueUses, ownCorpse);
            desktop.Widgets.Add(new DesktopAssistantForm.SectionPair(highlighting, timing));
            desktop.Widgets.Add(DesktopAssistantTheme.Group(TazLang.Get("assistant_desktop_consumables"), cooldowns));
            return desktop;
        }

        var game = new HorizontalStackPanel { Spacing = MyraStyle.STANDARD_SPACING };
        var left = new VerticalStackPanel { Spacing = MyraStyle.STANDARD_SPACING };
        var right = new VerticalStackPanel { Spacing = MyraStyle.STANDARD_SPACING };
        game.Widgets.Add(left);
        game.Widgets.Add(right);
        left.Widgets.Add(new MyraLabel(TazLang.Get("assistant_visualconfig"), MyraLabel.TextStyle.H2));
        foreach (Widget toggle in new Widget[] { highlight, cooldowns, nameplates, petScaling, outline })
            left.Widgets.Add(toggle);
        left.Widgets.Add(GameSliderRow(dragDistanceLabel, dragDistance));
        left.Widgets.Add(GameSliderRow(scaleLabel, scale));
        left.Widgets.Add(applyScale);
        right.Widgets.Add(new MyraLabel(TazLang.Get("assistant_delayconfig"), MyraLabel.TextStyle.H2));
        right.Widgets.Add(GameSliderRow(delayLabel, objectDelay));
        right.Widgets.Add(GameSliderRow(lootDelayLabel, autoLootDelay));
        right.Widgets.Add(checkDelay);
        right.Widgets.Add(new MyraSpacer(20, 15));
        right.Widgets.Add(new MyraLabel(TazLang.Get("assistant_misc"), MyraLabel.TextStyle.H2));
        foreach (Widget toggle in new Widget[] { queueMoves, queueUses, ownCorpse, unequipForSpells, unequipForPotions, weather })
            right.Widgets.Add(toggle);
        right.Widgets.Add(new MyraLabel(healLabel, MyraLabel.TextStyle.P).PlaceBefore(quickHeal));
        right.Widgets.Add(new MyraLabel(cureLabel, MyraLabel.TextStyle.P).PlaceBefore(quickCure));
        right.Widgets.Add(setLastTarget);
        right.Widgets.Add(new MyraSpacer(20, 15));
        right.Widgets.Add(new MyraLabel(AutoStatLockOptions.Title, MyraLabel.TextStyle.H2));
        right.Widgets.Add(AutoStatLockOptions.Build());
        right.Widgets.Add(new MyraSpacer(20, 15));
        right.Widgets.Add(new MyraLabel(TazLang.Get("assistant_loginstartup"), MyraLabel.TextStyle.H2));
        foreach (Widget row in BuildReconnectRows())
            right.Widgets.Add(row);
        return new ScrollViewer { Content = game, MaxHeight = Math.Max(180, ScaleHelper.LogicalWindowHeight - 140) };

        void ApplyScale()
        {
            Client.Game.SetScale(gameScale);
            ProfileManager.GlobalSettings.GlobalScale = gameScale;
        }
    }

    private static Widget BuildConsumableCooldownOptions(Profile profile, bool desktop)
    {
        string potion = TazLang.Get("assistant_consumable_potion_seconds");
        string fish = TazLang.Get("assistant_consumable_fish_seconds");
        var enabled = new PropertyBinder(new Accessor<bool>(() => profile.ShowConsumableCooldowns),
            TazLang.Get("assistant_consumable_cooldowns"), TazLang.Get("assistant_consumable_cooldowns_help"));
        var potionSeconds = Option.IntegerInput(potion, new Accessor<int>(() => profile.PotionDisplayCooldownSeconds),
            1, 300, search: new SearchMetadata(potion));
        var fishSeconds = Option.IntegerInput(fish, new Accessor<int>(() => profile.FishDisplayCooldownSeconds),
            1, 300, search: new SearchMetadata(fish));
        OptionContent[] potions =
        [
            PotionToggle(ConsumableCooldownItems.GreaterHeal, "assistant_consumable_greater_heal"),
            PotionToggle(ConsumableCooldownItems.Tamala, "assistant_consumable_tamala"),
            PotionToggle(ConsumableCooldownItems.MageRefresh, "assistant_consumable_mage_refresh"),
            PotionToggle(ConsumableCooldownItems.GreaterCure, "assistant_consumable_greater_cure"),
            PotionToggle(ConsumableCooldownItems.FullRefresh, "assistant_consumable_full_refresh"),
            PotionToggle(ConsumableCooldownItems.Homeric, "assistant_consumable_homeric"),
            PotionToggle(ConsumableCooldownItems.Dispel, "assistant_consumable_dispel")
        ];
        string potionHeading = TazLang.Get("assistant_consumable_potions");
        if (desktop)
        {
            var durations = new VerticalStackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
            durations.Widgets.Add(potionSeconds.Render());
            durations.Widgets.Add(fishSeconds.Render());
            var triggers = new VerticalStackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
            triggers.Widgets.Add(new MyraLabel(potionHeading, MyraLabel.TextStyle.P) { Font = DesktopAssistantTheme.Font(bold: true) });
            triggers.Widgets.Add(DesktopAssistantForm.Actions(potions.Select(option => option.Render()).ToArray()));
            return new CheckBoxGroup(enabled, new DesktopAssistantForm.SectionPair(durations, triggers, 1, 2));
        }

        return OptionsUi.CheckBoxGroup(enabled, potionSeconds, fishSeconds,
            OptionsUi.VisualContainer(new VisualContainerProps { LabelText = potionHeading }, potions)).Render();

        OptionEntry PotionToggle(ConsumableCooldownItems potionKind, string key)
        {
            string label = TazLang.Get(key);
            return Option.Checkbox(label, new Accessor<bool>(
                () => (profile.TrackedCooldownPotions & potionKind) != 0,
                enabled => profile.TrackedCooldownPotions = enabled
                    ? profile.TrackedCooldownPotions | potionKind
                    : profile.TrackedCooldownPotions & ~potionKind),
                search: new SearchMetadata(label));
        }
    }

    /// <summary>
    /// Reconnect toggle and delay. Machine-wide login settings (same as the login screen's), saved immediately.
    /// </summary>
    private static Widget[] BuildReconnectRows()
    {
        Settings settings = Settings.GlobalSettings;

        Widget toggle = MyraCheckButton.CreateWithCallback(settings.Reconnect, value =>
        {
            settings.Reconnect = value;
            settings.Save();
        }, TazLang.Get("assistant_reconnect"), TazLang.Get("autoreconnecttooltip"));

        var delay = new HorizontalStackPanel { Spacing = 4, Margin = new Thickness(RECONNECT_INDENT, 0, 0, 0) };
        delay.Widgets.Add(new LabeledIntegerInput(TazLang.Get("assistant_reconnectwait"), settings.ReconnectTime, value =>
        {
            settings.ReconnectTime = value;
            settings.Save();
        })
        {
            MinValue = Settings.MinReconnectSeconds,
            MaxValue = Settings.MaxReconnectSeconds,
            Tooltip = TazLang.Get("reconnecttooltip")
        });
        delay.Widgets.Add(new MyraLabel(TazLang.Get("assistant_seconds"), MyraLabel.TextStyle.P) { VerticalAlignment = VerticalAlignment.Center });

        return [toggle, delay];
    }

    private static Widget GameSliderRow(string label, LabeledHorizontalSlider slider)
    {
        var row = new HorizontalStackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = MyraStyle.STANDARD_SPACING };
        row.Widgets.Add(slider);
        row.Widgets.Add(new MyraLabel(label, MyraLabel.TextStyle.P));
        return row;
    }

    private static ComboView BuildQuickActionCombo(HealthBarQuickAction current, Action<HealthBarQuickAction> onChanged)
    {
        var combo = new ComboView
        {
            MinWidth = 200,
            VerticalAlignment = VerticalAlignment.Center,
            Tooltip = TazLang.Get("assistant_quickspelltooltip")
        };

        HealthBarQuickAction[] actions = Enum.GetValues<HealthBarQuickAction>();
        foreach (HealthBarQuickAction action in actions)
            combo.ListView.Widgets.Add(new Label { Text = action.GetDisplayName() });

        int selected = Array.IndexOf(actions, current);
        if (selected >= 0)
            combo.ListView.SelectedIndex = selected;

        combo.ListView.SelectedIndexChanged += (_, _) =>
        {
            if (combo.ListView.SelectedIndex is int index)
                onChanged(actions[index]);
        };
        return combo;
    }
}
