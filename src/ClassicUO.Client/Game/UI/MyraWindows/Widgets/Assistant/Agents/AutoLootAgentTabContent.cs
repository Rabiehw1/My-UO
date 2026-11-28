#nullable enable
using System;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.Managers.Hotkeys;
using ClassicUO.Game.UI.MyraWindows.Theme;
using ClassicUO.Game.UI.MyraWindows.Widgets.Assistant.ItemLists;
using ClassicUO.Utility;
using Microsoft.Xna.Framework;
using Myra.Graphics2D.UI;
using Myra.Graphics2D;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Assistant.Agents;

public static class AutoLootAgentTabContent
{
    internal static string Title => TazLang.Get("assistant_agent_tab_autoloot");
    public static Widget Build() => Build(AgentPageInteraction.InGame);

    internal static Widget Build(AgentPageInteraction interaction)
    {
        if (ProfileManager.CurrentProfile is not { } profile)
            return new MyraLabel("Log in to configure Auto Loot.", MyraLabel.TextStyle.P);

        var loot = AutoLootManager.Instance;
        if (!loot.IsLoaded)
            return new MyraLabel("Auto Loot settings could not be loaded.", MyraLabel.TextStyle.P);

        var presets = AgentPresetPanel.Build(
            interaction, TazLang.Get(interaction.IsDesktop ? "agent_preset_title" : "autoloot_presets"),
            loot.Lists, loot.CurrentList, preset => preset.Name,
            name => loot.AddPreset(name), loot.RenameList,
            preset => loot.AddPreset(preset.Name + " Copy", preset), loot.DeleteList,
            BuildPreset, minimumCount: 1, isRunning: IsRunning, desktopFullHeight: true);
        if (interaction.IsDesktop)
            return presets;

        var (corpse, skinning) = BuildCorpseOptions(profile, interaction, null);
        var root = new VerticalStackPanel { Spacing = 8 };
        root.Widgets.Add(presets);
        root.Widgets.Add(corpse);
        root.Widgets.Add(skinning);
        return root;

        bool IsRunning(AutoLootManager.AutoLootList preset) => loot.IsEnabled && ReferenceEquals(preset, loot.CurrentList);

        Widget BuildPreset(AutoLootManager.AutoLootList? preset, Action<AutoLootManager.AutoLootList?> refresh)
        {
            var details = new VerticalStackPanel { Spacing = 6 };
            if (preset == null)
                return details;

            bool running = IsRunning(preset);
            var start = new MyraButton(TazLang.Get("autoloot_start"), () =>
            {
                loot.StartPreset(preset);
                refresh(preset);
            });
            var stop = new MyraButton(TazLang.Get("autoloot_stop"), () =>
            {
                loot.SetEnabled(false);
                refresh(preset);
            });

            string bag = preset.GrabBagSerial switch
            {
                null => TazLang.Get("autoloot_shared_bag_value",
                    [profile.GrabBagSerial == 0 ? TazLang.Get("autoloot_backpack") : $"0x{profile.GrabBagSerial:X8}"]),
                0 => TazLang.Get("autoloot_backpack"),
                uint serial => $"0x{serial:X8}"
            };
            var bagActions = interaction.IsDesktop ? DesktopAssistantForm.Actions() : AgentPresetPanel.Actions();
            var setBag = new MyraButton(TazLang.Get("autoloot_set_grab_bag"), () =>
            {
                GameActions.Print("Target the loot bag for this preset.");
                interaction.SelectTarget(target =>
                {
                    if (target is Item { ItemData.IsContainer: true } item)
                        SetBag(item.Serial);
                    else
                        GameActions.Print("Select a container in the game.", Constants.HUE_ERROR);
                });
            });
            bagActions.Widgets.Add(new MyraButton(TazLang.Get("autoloot_use_backpack"), () => SetBag(0)) { Enabled = preset.GrabBagSerial != 0 });
            bagActions.Widgets.Add(new MyraButton(TazLang.Get("autoloot_use_shared_bag"), () => SetBag(null)) { Enabled = preset.GrabBagSerial.HasValue });
            var lootHumans = MyraCheckButton.CreateWithCallback(preset.LootHumanCorpses, value =>
            {
                preset.LootHumanCorpses = value;
                loot.SavePreset(preset);
            }, TazLang.Get("autoloot_human_corpses"));
            var bagValue = new MyraLabel(bag, MyraLabel.TextStyle.P);
            if (interaction.IsDesktop)
            {
                var title = MyraGrid.TableText(preset.Name);
                title.Font = DesktopAssistantTheme.Font(1, bold: true);
                title.VerticalAlignment = VerticalAlignment.Center;
                var controls = DesktopAssistantForm.Actions();
                controls.HorizontalAlignment = HorizontalAlignment.Right;
                controls.Widgets.Add(HotkeysTabContent.HotkeyButton(interaction, HotKeyRegistrar.AutoLootToggleId,
                    TazLang.Get("autoloot_hotkey_tooltip")));
                // Keep a way to stop another active preset while browsing this one.
                var stopOther = DesktopAssistantTheme.ActivityButton(start.Text, stop.Text,
                    () => loot.IsEnabled, () => stop.OnClick?.Invoke());
                stopOther.Visible = loot.IsEnabled && !running;
                controls.BeforeRender += _ => stopOther.Visible = loot.IsEnabled && !IsRunning(preset);
                controls.Widgets.Add(stopOther);
                controls.Widgets.Add(DesktopAssistantTheme.ActivityButton(start.Text, stop.Text,
                    () => IsRunning(preset), () =>
                    {
                        if (IsRunning(preset))
                            stop.OnClick?.Invoke();
                        else
                            start.OnClick?.Invoke();
                    }));
                var header = new MyraGrid { ColumnSpacing = 8 };
                header.AddColumn(new Proportion(ProportionType.Fill));
                header.AddColumn();
                header.AddWidget(title, 0, 0);
                header.AddWidget(controls, 0, 1);
                details.Spacing = 9;
                details.Padding = new Thickness(0, details.Spacing, 0, 0);
                details.Widgets.Add(header);
                details.Widgets.Add(new Panel { Height = 1, Background = DesktopAssistantTheme.Divider });

                var library = ItemListLibrary.Instance;
                string none = TazLang.Get("autoloot_no_list");
                var main = SharedItemListPicker.CreateSelector(library, preset.MainItemListId, none, true, SetMainList).Picker;
                var ignore = SharedItemListPicker.CreateSelector(library, preset.IgnoreItemListId, none, true, SetIgnoreList).Picker;
                var form = new AlignedForm();
                var manage = DesktopAssistantForm.Button(TazLang.Get("autoloot_manage_lists"), interaction.OpenItemLists);
                details.Widgets.Add(DesktopAssistantTheme.Group(TazLang.Get("autoloot_loot_rules"),
                    form.Field(TazLang.Get("autoloot_main_list"), main, DesktopAssistantForm.Actions(manage), stretch: true),
                    form.Field(TazLang.Get("autoloot_ignore_list"), ignore, stretch: true), lootHumans));

                bagActions.Widgets.Insert(0, setBag);
                details.Widgets.Add(DesktopAssistantTheme.Group(TazLang.Get("autoloot_loot_destination"),
                    form.Field(TazLang.Get("autoloot_grab_bag"), bagValue, bagActions)));

                var (corpseHandling, autoSkinning) = BuildCorpseOptions(profile, interaction, form);
                details.Widgets.Add(corpseHandling);
                details.Widgets.Add(autoSkinning);
            }
            else
            {
                string status = running ? TazLang.Get("agent_preset_running")
                    : loot.IsEnabled ? TazLang.Get("autoloot_running_preset", [loot.CurrentList.Name]) : TazLang.Get("autoloot_stopped");
                var controls = AgentPresetPanel.Actions();
                controls.Widgets.Add(running ? stop : start);
                if (!running && loot.IsEnabled)
                    controls.Widgets.Add(stop);
                details.Widgets.Add(ItemListsTabContent.Section(interaction, preset.Name,
                    new MyraLabel(status, MyraLabel.TextStyle.P), controls));
                details.Widgets.Add(SharedItemListPicker.BuildGathering(interaction, preset.MainItemListId,
                    SetMainList, (preset.IgnoreItemListId, SetIgnoreList)));
                bagActions.Widgets.Insert(0, setBag);
                details.Widgets.Add(ItemListsTabContent.Section(interaction, TazLang.Get("autoloot_loot_destination"),
                    bagValue, bagActions, lootHumans));
            }
            return details;

            void SetMainList(Guid? id)
            {
                preset.MainItemListId = id;
                loot.SavePreset(preset);
            }

            void SetIgnoreList(Guid? id)
            {
                preset.IgnoreItemListId = id;
                loot.SavePreset(preset);
            }

            void SetBag(uint? serial)
            {
                preset.GrabBagSerial = serial;
                loot.SavePreset(preset);
                refresh(preset);
            }
        }
    }

    private static (Widget Corpse, Widget Skinning) BuildCorpseOptions(Profile profile, AgentPageInteraction interaction,
        AlignedForm? form)
    {
        var showProgress = MyraCheckButton.CreateWithCallback(
            profile.EnableAutoLootProgressBar,
            b => profile.EnableAutoLootProgressBar = b,
            TazLang.Get("autoloot_show_progress"),
            TazLang.Get("autoloot_show_progress_tooltip"));

        var hueCorpse = MyraCheckButton.CreateWithCallback(
            profile.HueCorpseAfterAutoloot,
            b => profile.HueCorpseAfterAutoloot = b,
            TazLang.Get("autoloot_hue_corpse"),
            TazLang.Get("autoloot_hue_corpse_tooltip"));

        string retryLabel = TazLang.Get("autoloot_retry_delay");
        string retryHelp = TazLang.Get("autoloot_retry_delay_tooltip");
        var retrySpinner = new SpinButton
        {
            Integer = true,
            Value = profile.AutoLootRetryDelay,
            Minimum = 1000,
            Maximum = 600000,
            MinWidth = interaction.IsDesktop ? 76 : 100,
            Enabled = !interaction.IsDesktop || !profile.DisableAutolootCorpseRetry,
            Tooltip = retryHelp
        };
        retrySpinner.ValueChangedByUser += (_, _) =>
            profile.AutoLootRetryDelay = (int)Math.Clamp(retrySpinner.Value ?? 5000f, 1000f, 600000f);
        var disableRetry = MyraCheckButton.CreateWithCallback(
            profile.DisableAutolootCorpseRetry,
            disabled =>
            {
                profile.DisableAutolootCorpseRetry = disabled;
                if (interaction.IsDesktop)
                    retrySpinner.Enabled = !disabled;
            },
            TazLang.Get("autoloot_disableretry"),
            TazLang.Get("autoloot_disableretry_tooltip"));

        // Auto skinning section
        var skinGraphicsBox = new MyraInputBox
        {
            Text = profile.AutoSkinningKnifeGraphics,
            MinWidth = interaction.IsDesktop ? 120 : 250,
            Tooltip = TazLang.Get("autoskinning_graphics_tooltip", "Graphic IDs of knives/daggers used to skin corpses. The first one found in your backpack is used. Separate multiple with ';'. Accepts hex (0x0F52) or decimal.")
        };

        var enableSkinning = MyraCheckButton.CreateWithCallback(
            profile.EnableAutoSkinning,
            b => profile.EnableAutoSkinning = b,
            TazLang.Get("autoskinning_enable", "Enable Auto Skinning"),
            TazLang.Get("autoskinning_enable_tooltip", "When a corpse is opened, automatically use a knife/dagger from the graphic list below on it (double clicks the knife and targets the corpse). Uses the action queue."));
        var skinHumans = MyraCheckButton.CreateWithCallback(
            profile.AutoSkinningHumanCorpses,
            b => profile.AutoSkinningHumanCorpses = b,
            TazLang.Get("autoskinning_humancorpses", "Skin Human Corpses"),
            TazLang.Get("autoskinning_humancorpses_tooltip", "Also auto skin human/humanoid corpses."));
        var targetKnife = new MyraButton(TazLang.Get("autoskinning_targetweapon", "Target Skinning Weapon"), () =>
        {
            interaction.SelectTarget(targeted =>
            {
                if (targeted is Entity entity && SerialHelper.IsItem(entity))
                {
                    string appended = AppendSkinningGraphic(profile.AutoSkinningKnifeGraphics, entity.Graphic);
                    profile.AutoSkinningKnifeGraphics = appended;
                    skinGraphicsBox.Text = appended;
                }
            });
        }) { Tooltip = TazLang.Get("autoskinning_targetweapon_tooltip", "Target a weapon to add its graphic to the skinning knife list."), HorizontalAlignment = HorizontalAlignment.Left };

        string skinGraphicsLabel = TazLang.Get("autoskinning_graphics", "Knife graphic IDs:");
        skinGraphicsBox.TextChangedByUser += (_, _) => profile.AutoSkinningKnifeGraphics = skinGraphicsBox.Text;

        // Carved items bag: carved hides, meat and so on are moved there from the backpack.
        var carvedBagLabel = new MyraLabel(CarvedBagText(), MyraLabel.TextStyle.P) { VerticalAlignment = VerticalAlignment.Center };
        var setCarvedBag = new MyraButton(TazLang.Get("autoskinning_setbag"), () =>
        {
            interaction.SelectTarget(targeted =>
            {
                if (targeted is Item { ItemData.IsContainer: true } bag)
                {
                    profile.AutoSkinningBagSerial = bag.Serial;
                    carvedBagLabel.Text = CarvedBagText();
                }
            });
        }) { Tooltip = TazLang.Get("autoskinning_setbag_tooltip") };
        var clearCarvedBag = new MyraButton(TazLang.Get("autoloot_use_backpack"), () =>
        {
            profile.AutoSkinningBagSerial = 0;
            carvedBagLabel.Text = CarvedBagText();
        });

        string skinningTitle = TazLang.Get("autoskinning_title");
        if (form != null)
        {
            var corpse = DesktopAssistantTheme.Group(TazLang.Get("autoloot_corpse_handling"),
                form.Checks(showProgress, hueCorpse),
                form.Field(retryLabel, retrySpinner, disableRetry));
            var skinning = DesktopAssistantTheme.Group(skinningTitle,
                form.Checks(enableSkinning, skinHumans),
                form.Field(skinGraphicsLabel, skinGraphicsBox, DesktopAssistantForm.Actions(targetKnife)),
                form.Field(TazLang.Get("autoskinning_bag_label"), carvedBagLabel,
                    DesktopAssistantForm.Actions(setCarvedBag, clearCarvedBag)));
            return (corpse, skinning);
        }

        var retryRow = GameFieldRow(retryLabel, retrySpinner);
        retryRow.Widgets.Add(disableRetry);
        var corpseChecks = new HorizontalStackPanel { Spacing = 8 };
        corpseChecks.Widgets.Add(hueCorpse);

        var skinChecks = new HorizontalStackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        skinChecks.Widgets.Add(enableSkinning);
        skinChecks.Widgets.Add(skinHumans);
        skinChecks.Widgets.Add(targetKnife);
        var carvedBagRow = new HorizontalStackPanel { Spacing = 6 };
        carvedBagRow.Widgets.Add(carvedBagLabel);
        carvedBagRow.Widgets.Add(setCarvedBag);
        carvedBagRow.Widgets.Add(clearCarvedBag);

        return (new VisualContainer(new VisualContainerProps { LabelText = "Options:" }, showProgress, corpseChecks, retryRow),
            new VisualContainer(new VisualContainerProps { LabelText = skinningTitle },
                skinChecks, GameFieldRow(skinGraphicsLabel, skinGraphicsBox), carvedBagRow));

        string CarvedBagText()
        {
            string value = profile.AutoSkinningBagSerial == 0 ? TazLang.Get("autoloot_backpack") : $"0x{profile.AutoSkinningBagSerial:X8}";
            return interaction.IsDesktop ? value : TazLang.Get("autoskinning_bag", [value]);
        }
    }

    private static HorizontalStackPanel GameFieldRow(string text, Widget control)
    {
        var row = new HorizontalStackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        row.Widgets.Add(new MyraLabel(text, MyraLabel.TextStyle.P)
        {
            Tooltip = control.Tooltip,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Widgets.Add(control);
        return row;
    }

    private sealed class AlignedForm
    {
        private const int ColumnSpacing = 8;
        private const int RowSpacing = 4;
        private const int ValueWidth = 170;
        private static readonly Point NaturalSize = new(int.MaxValue / 2, int.MaxValue / 2);
        private int _labelWidth;
        private int _actionWidth;

        internal Widget Field(string text, Widget value, Widget? actions = null, bool stretch = false)
        {
            var label = new MyraLabel(text, MyraLabel.TextStyle.P) { Tooltip = value.Tooltip, Wrap = true };
            label.VerticalAlignment = value.VerticalAlignment = VerticalAlignment.Center;
            value.HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            return AddRow(label, value, actions);
        }

        internal Widget Checks(MyraCheckButton first, MyraCheckButton second) => AddRow(first, second, checkRow: true);

        private FormRow AddRow(Widget label, Widget value, Widget? actions = null, bool checkRow = false)
        {
            _labelWidth = Math.Max(_labelWidth, label.Measure(NaturalSize).X);
            if (actions != null)
                _actionWidth = Math.Max(_actionWidth, actions.Measure(NaturalSize).X);

            return new FormRow(this, label, value, actions, checkRow);
        }

        private sealed class FormRow : Container
        {
            private readonly AlignedForm _form;
            private readonly Widget _label;
            private readonly Widget _value;
            private readonly Widget? _actions;
            private readonly bool _checkRow;

            internal FormRow(AlignedForm form, Widget label, Widget value, Widget? actions, bool checkRow)
            {
                _form = form;
                _label = label;
                _value = value;
                _actions = actions;
                _checkRow = checkRow;
                Widgets.Add(label);
                Widgets.Add(value);
                if (actions != null)
                    Widgets.Add(actions);
            }

            protected override Point InternalMeasure(Point availableSize) =>
                new(availableSize.X, MeasureRow(availableSize).Height);

            protected override void InternalArrange()
            {
                Rectangle bounds = ActualBounds;
                RowLayout row = MeasureRow(new Point(bounds.Width, bounds.Height));
                _label.Arrange(new Rectangle(bounds.X, bounds.Y, row.LabelWidth, row.FieldHeight));
                _value.Arrange(new Rectangle(bounds.X + row.LabelWidth + ColumnSpacing, bounds.Y, row.ValueWidth, row.FieldHeight));
                _actions?.Arrange(new Rectangle(bounds.X + row.ActionX, bounds.Y + row.ActionY,
                    Math.Max(0, bounds.Width - row.ActionX), row.ActionY == 0 ? row.Height : row.Height - row.ActionY));
            }

            private RowLayout MeasureRow(Point size)
            {
                int labelWidth = Math.Min(_form._labelWidth, Math.Max(0, size.X - ColumnSpacing) / 2);
                int valueX = labelWidth + ColumnSpacing;
                int valueSpace = Math.Max(0, size.X - valueX);
                int valueWidth = _checkRow ? valueSpace : Math.Min(ValueWidth, valueSpace);
                int fieldHeight = Math.Max(_label.Measure(new Point(labelWidth, size.Y)).Y,
                    _value.Measure(new Point(valueWidth, size.Y)).Y);
                if (_actions == null)
                    return new RowLayout(labelWidth, valueWidth, fieldHeight, 0, 0, fieldHeight);

                int actionX = valueX + valueWidth + ColumnSpacing;
                if (size.X - actionX >= _form._actionWidth)
                {
                    int height = Math.Max(fieldHeight, _actions.Measure(new Point(size.X - actionX, size.Y)).Y);
                    return new RowLayout(labelWidth, valueWidth, height, actionX, 0, height);
                }

                Point stackedActions = _actions.Measure(new Point(valueSpace, size.Y));
                int stackedX = stackedActions.X <= valueSpace ? valueX : 0;
                int actionY = fieldHeight + RowSpacing;
                int stackedHeight = stackedX == 0 ? _actions.Measure(size).Y : stackedActions.Y;
                return new RowLayout(labelWidth, valueWidth, fieldHeight, stackedX, actionY, actionY + stackedHeight);
            }

            private readonly record struct RowLayout(int LabelWidth, int ValueWidth, int FieldHeight, int ActionX,
                int ActionY, int Height);
        }
    }

    private static string AppendSkinningGraphic(string current, ushort graphic)
    {
        current ??= string.Empty;

        foreach (string part in current.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (StringHelper.TryParseInt(part, out int existing) && existing == graphic)
                return current;

        string entry = $"0x{graphic:X4}";
        return string.IsNullOrWhiteSpace(current) ? entry : $"{current.TrimEnd(';', ' ')};{entry}";
    }
}
