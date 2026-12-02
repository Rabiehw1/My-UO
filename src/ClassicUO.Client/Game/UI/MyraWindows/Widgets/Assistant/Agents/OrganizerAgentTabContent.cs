#nullable enable
using System;
using System.Linq;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.MyraWindows.Theme;
using ClassicUO.Game.UI.MyraWindows.Widgets.Assistant.ItemLists;
using ClassicUO.Utility;
using Myra.Graphics2D.UI;

namespace ClassicUO.Game.UI.MyraWindows.Widgets.Assistant.Agents;

public static class OrganizerAgentTabContent
{
    public static Widget Build() => Build(AgentPageInteraction.InGame);

    internal static Widget Build(AgentPageInteraction interaction)
    {
        var organizer = OrganizerAgent.Instance;
        return AgentPresetPanel.Build(interaction, "Organizer presets", organizer.OrganizerConfigs, null,
            preset => preset.Name, organizer.NewOrganizerConfig, organizer.RenameConfig, organizer.DupeConfig,
            organizer.DeleteConfig, BuildPreset, desktopFullHeight: true);

        MyraButton Button(string label, Action click, bool primary = false) =>
            interaction.IsDesktop ? DesktopAssistantForm.Button(label, click, primary) : new MyraButton(label, click);

        Widget BuildPreset(OrganizerConfig? preset, Action<OrganizerConfig?> refresh)
        {
            var details = new VerticalStackPanel { Spacing = 6 };
            var actions = interaction.IsDesktop ? DesktopAssistantForm.Actions() : AgentPresetPanel.Actions();
            var import = Button("Import Organizer", () =>
            {
                if (Clipboard.GetClipboardText() is { Length: > 0 } json && organizer.ImportFromJson(json))
                    refresh(organizer.OrganizerConfigs.Last());
                else
                    GameActions.Print("Copy a valid organizer export first.", Constants.HUE_ERROR);
            });
            if (preset == null)
            {
                details.Widgets.Add(new MyraLabel("Create or import an organizer to get started.", MyraLabel.TextStyle.P));
                actions.Widgets.Add(import);
                details.Widgets.Add(actions);
                return details;
            }

            var run = Button("Run Selected", () => interaction.RunInGame(() => organizer.RunSelected(preset)), primary: true);
            if (interaction.IsDesktop)
                run.Enabled = preset.Enabled;
            actions.Widgets.Add(run);
            actions.Widgets.Add(Button("Create Macro", () => interaction.RunInGame(() =>
            {
                organizer.CreateOrganizerMacroButton(preset);
                GameActions.Print($"Created Organizer Macro: {preset.Name}");
            })));
            actions.Widgets.Add(import);
            actions.Widgets.Add(Button("Export Organizer", () =>
            {
                if (organizer.GetJsonExport(preset) is { } json)
                {
                    json.CopyToClipboard();
                    GameActions.Print("Copied the organizer to your clipboard.", Constants.HUE_SUCCESS);
                }
            }));
            details.Widgets.Add(ItemListsTabContent.Section(interaction, preset.Name, actions,
                MyraCheckButton.CreateWithCallback(preset.Enabled, enabled =>
                {
                    preset.Enabled = enabled;
                    if (interaction.IsDesktop)
                        run.Enabled = enabled;
                    organizer.Save();
                }, "Enabled", "Enable this preset for Run Selected, organizer commands, and macros.")));

            details.Widgets.Add(Button("Add List", () =>
            {
                preset.AdditionalRoutes.Add(new OrganizerRoute());
                SaveAndRefresh();
            }));

            var routes = preset.Routes.ToArray();
            for (int i = 0; i < routes.Length; i++)
            {
                int routeIndex = i;
                OrganizerRoute route = routes[i];
                var rowActions = interaction.IsDesktop ? DesktopAssistantForm.Actions() : AgentPresetPanel.Actions();
                var up = Button("Move Up", () => SwapRoutes(route, routes[routeIndex - 1]));
                var down = Button("Move Down", () => SwapRoutes(route, routes[routeIndex + 1]));
                var remove = Button("Remove List", () =>
                {
                    if (routeIndex == 0)
                    {
                        preset.SetRoute(routes[1]);
                        preset.AdditionalRoutes.Remove(routes[1]);
                    }
                    else
                        preset.AdditionalRoutes.Remove(route);
                    SaveAndRefresh();
                });
                up.Enabled = i > 0;
                down.Enabled = i + 1 < routes.Length;
                remove.Enabled = routes.Length > 1;
                rowActions.Widgets.Add(up);
                rowActions.Widgets.Add(down);
                rowActions.Widgets.Add(remove);

                var lists = SharedItemListPicker.BuildGathering(interaction, route.SharedItemListId, id =>
                {
                    route.SharedItemListId = id;
                    if (ReferenceEquals(route, preset))
                        preset.LegacyItemConfigs = null;
                    organizer.Save();
                }, (route.IgnoreItemListId, id =>
                {
                    route.IgnoreItemListId = id;
                    organizer.Save();
                }), mainLabel: "Move list");
                var source = ContainerField(
                    TazLang.Get("organizer_source"), TazLang.Get("organizer_target_source"),
                    route.SourceContSerial, serial => route.SourceContSerial = serial);
                var destination = ContainerField(
                    TazLang.Get("organizer_destination"), TazLang.Get("organizer_target_destination"),
                    route.DestContSerial, serial => route.DestContSerial = serial);
                Widget containers = interaction.IsDesktop
                    ? DesktopAssistantForm.Fields(source, destination)
                    : ItemListsTabContent.Section(interaction, TazLang.Get("mog_buttoncontainers"), source.Actions!, destination.Actions!);
                details.Widgets.Add(ItemListsTabContent.Section(interaction, $"List {i + 1}", rowActions, lists, containers));
            }
            return details;

            void SaveAndRefresh()
            {
                organizer.Save();
                refresh(preset);
            }

            void SwapRoutes(OrganizerRoute first, OrganizerRoute second)
            {
                var previous = first.Copy();
                first.SetRoute(second);
                second.SetRoute(previous);
                SaveAndRefresh();
            }

            DesktopAssistantForm.Field ContainerField(string label, string prompt, uint serial, Action<uint> set)
            {
                string location = serial == 0 ? TazLang.Get("backpack") : $"0x{serial:X8}";
                var value = new MyraLabel(location, MyraLabel.TextStyle.P) { VerticalAlignment = VerticalAlignment.Center };
                string targetText = interaction.IsDesktop ? TazLang.Get("organizer_target")
                    : TazLang.Get("organizer_set_container", [label]);
                var targetButton = Button(targetText, () =>
                {
                    GameActions.Print(prompt);
                    interaction.SelectTarget(target =>
                    {
                        if (target is Item { ItemData.IsContainer: true } container)
                            SaveContainer(container.Serial);
                        else
                            GameActions.Print(TazLang.Get("organizer_pick_valid_container"), Constants.HUE_ERROR);
                    });
                });
                targetButton.Tooltip = prompt;
                var useBackpack = Button(TazLang.Get("organizer_use_backpack"), () => SaveContainer(0));
                useBackpack.Enabled = serial != 0;
                if (interaction.IsDesktop)
                    return new DesktopAssistantForm.Field(label, value, DesktopAssistantForm.Actions(targetButton, useBackpack));

                var gameRow = AgentPresetPanel.Actions();
                value.Text = $"{label}  {location}";
                gameRow.Widgets.Add(value);
                gameRow.Widgets.Add(targetButton);
                gameRow.Widgets.Add(useBackpack);
                return new DesktopAssistantForm.Field(label, value, gameRow);

                void SaveContainer(uint selected)
                {
                    set(selected);
                    organizer.Save();
                    refresh(preset);
                }
            }

        }
    }
}
