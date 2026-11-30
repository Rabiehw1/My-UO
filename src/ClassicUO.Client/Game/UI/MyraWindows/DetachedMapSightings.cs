#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Configuration;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.Game.UI.MyraWindows.Theme;
using Microsoft.Xna.Framework;
using ClassicUO.Game.UI.MyraWindows.Widgets;
using Myra.Graphics2D.UI;

namespace ClassicUO.Game.UI.MyraWindows;

internal sealed partial class DetachedMapMarkers
{
    private void ShowSightings()
    {
        Show();
        _content.Widgets.Add(new MyraButton(TazLang.Get("detached_map_files"), () => ShowFiles()));
        var profile = ProfileManager.CurrentProfile;
        var sightings = _map.MapWorld.MapSightings;
        AddToggle(TazLang.Get("detached_map_record_sightings"), profile.WorldMapRecordSightings,
            value =>
            {
                profile.WorldMapRecordSightings = value;
                if (!value)
                    sightings.Flush();
            });
        _content.Widgets.Add(DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_review_sightings"), ShowSightingLog, primary: true));
        _content.Widgets.Add(DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_profession_picker"), () => ShowNearbyProfessions(ShowSightings)));
        _content.Widgets.Add(Label("Show saved sightings"));
        foreach (var (label, layer) in new[]
        {
            ("NPCs", MapSightingLayers.Npcs), ("Vendors and shops", MapSightingLayers.Vendors),
            ("Monsters", MapSightingLayers.Monsters), ("Bosses", MapSightingLayers.Bosses),
            ("Super bosses", MapSightingLayers.SuperBosses)
        })
        {
            AddToggle(label, (profile.WorldMapSightingLayers & layer) != 0, enabled =>
                profile.WorldMapSightingLayers = enabled
                    ? profile.WorldMapSightingLayers | layer : profile.WorldMapSightingLayers & ~layer);
        }

        AddToggle("Vendors in current town only", profile.WorldMapVendorsCurrentTownOnly,
            value => profile.WorldMapVendorsCurrentTownOnly = value);
        _townStatus = Label(CurrentTownText());
        _content.Widgets.Add(_townStatus);
        _content.Widgets.Add(new MyraButton("Manage town areas", ShowTownAreas));
        _content.Widgets.Add(new MyraButton("Set creature tiers", ShowCreatureTiers));
    }

    private void ShowSightingLog()
    {
        Show();
        var sightings = _map.MapWorld.MapSightings;
        var profile = ProfileManager.CurrentProfile;
        var search = new MyraInputBox { HintText = TazLang.Get("detached_map_sighting_search") };
        var filter = Choice(new[] { "all", "ready", "review", "vendors", "ignored" }.Select(key => TazLang.Get($"detached_map_sighting_{key}")), 0);
        var rows = new VerticalStackPanel();
        var list = new ScrollViewer { Height = 165, Content = rows };
        var summary = Label("");
        var status = Label("");
        var addSelected = DesktopAssistantTheme.ActionButton("", primary: true);
        var addMatching = DesktopAssistantTheme.ActionButton("");
        var selectMatching = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_select_matching"));
        var clearSelection = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_clear_selection"));
        var monster = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_monster"));
        var boss = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_boss"));
        var superBoss = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_super_boss"));
        var ignore = DesktopAssistantTheme.ActionButton("");
        var ignoreNames = DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_ignore_names"));
        var selected = new HashSet<MapSighting>();
        MapSighting[] matches = [];
        bool ShowingIgnored() => filter.ListView.SelectedIndex == 4;

        _content.Widgets.Add(Row(
            DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_back"), ShowSightings),
            DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_sighting_refresh"), ClearAndRefresh)));
        _content.Widgets.Add(Label(TazLang.Get("detached_map_sighting_help")));
        _content.Widgets.Add(search);
        _content.Widgets.Add(filter);
        _content.Widgets.Add(summary);
        _content.Widgets.Add(Row(selectMatching, clearSelection));
        _content.Widgets.Add(list);
        _content.Widgets.Add(Row(addSelected, addMatching, ignore));
        _content.Widgets.Add(Row(monster, boss, superBoss, ignoreNames));
        _content.Widgets.Add(status);

        search.TextChangedByUser += (_, _) => ClearAndRefresh();
        filter.ListView.SelectedIndexChanged += (_, _) => ClearAndRefresh();
        selectMatching.OnClick = () =>
        {
            selected.UnionWith(matches);
            RebuildRows();
            UpdateActions();
        };
        clearSelection.OnClick = () =>
        {
            selected.Clear();
            RebuildRows();
            UpdateActions();
        };
        monster.OnClick = () => SetTier(MapSightingLayers.Monsters);
        boss.OnClick = () => SetTier(MapSightingLayers.Bosses);
        superBoss.OnClick = () => SetTier(MapSightingLayers.SuperBosses);
        ignoreNames.OnClick = () => SetTier(MapSightingLayers.Ignored);
        ignore.OnClick = () =>
        {
            if (sightings.SetLocationsIgnored(selected, !ShowingIgnored()))
                Refresh();
            else
                status.Text = TazLang.Get("detached_map_sighting_write_failed");
        };
        addSelected.OnClick = () => Publish(selected);
        addMatching.OnClick = () => Publish(matches);
        Refresh();

        void Publish(IEnumerable<MapSighting> batch)
        {
            if (sightings.Publish(batch, out int count, out MapSightingLayers layers))
            {
                profile.WorldMapSightingLayers |= layers;
                Refresh();
                status.Text = TazLang.Get("detached_map_sighting_published", [count.ToString()]);
            }
            else
                status.Text = TazLang.Get("detached_map_sighting_write_failed");
        }

        void SetTier(MapSightingLayers tier)
        {
            var previous = selected.Where(sighting => MapSightings.IsMonsterLayer(sighting.Kind))
                .Select(sighting => sighting.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(name => name, sightings.TierFor, StringComparer.OrdinalIgnoreCase);
            foreach (string name in previous.Keys)
                sightings.SetTier(name, tier);
            if (sightings.Flush())
                Refresh();
            else
            {
                foreach (var (name, oldTier) in previous)
                    sightings.SetTier(name, oldTier);
                status.Text = TazLang.Get("detached_map_sighting_write_failed");
            }
        }

        void UpdateActions()
        {
            bool ignored = ShowingIgnored();
            int ready = ignored ? 0 : selected.Count(sightings.IsReady);
            int matchingReady = ignored ? 0 : matches.Count(sightings.IsReady);
            addSelected.Text = ready == 1
                ? TazLang.Get("detached_map_sighting_add_one")
                : TazLang.Get("detached_map_sighting_add_selected", [ready.ToString()]);
            addSelected.Enabled = ready > 0;
            addMatching.Text = TazLang.Get("detached_map_sighting_add_matching", [matchingReady.ToString()]);
            addMatching.Enabled = matchingReady > 0;
            ignore.Text = TazLang.Get(ignored ? "detached_map_sighting_restore_selected" : "detached_map_sighting_ignore_selected");
            ignore.Enabled = clearSelection.Enabled = selected.Count > 0;
            selectMatching.Enabled = selected.Count < matches.Length;
            monster.Enabled = boss.Enabled = superBoss.Enabled = ignoreNames.Enabled =
                !ignored && selected.Any(sighting => MapSightings.IsMonsterLayer(sighting.Kind));
            summary.Text = TazLang.Get("detached_map_sighting_selection",
                [selected.Count.ToString(), matches.Length.ToString(), matchingReady.ToString()]);
        }

        void RebuildRows()
        {
            rows.Widgets.Clear();
            foreach (var sighting in matches.Take(150))
            {
                string text = $"{sightings.DisplayLabel(sighting)} · {sighting.X}, {sighting.Y} ({sighting.Facet})";
                var checkbox = MyraCheckButton.CreateWithCallback(selected.Contains(sighting), value =>
                {
                    if (value)
                        selected.Add(sighting);
                    else
                        selected.Remove(sighting);
                    UpdateActions();
                }, text);
                if (checkbox.Content is Label caption)
                    caption.Wrap = true;
                rows.Widgets.Add(checkbox);
            }
        }

        void ClearAndRefresh()
        {
            selected.Clear();
            Refresh();
        }

        void Refresh()
        {
            string query = search.Text?.Trim() ?? "";
            var source = ShowingIgnored() ? sightings.IgnoredLocations() : sightings.Pending();
            matches = source.Where(sighting =>
                (sighting.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 sighting.Details.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (filter.ListView.SelectedIndex switch
                {
                    1 => sightings.IsReady(sighting),
                    2 => !sightings.IsReady(sighting),
                    3 => sightings.LayerFor(sighting) == MapSightingLayers.Vendors,
                    _ => true
                })).OrderBy(sighting => sighting.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(sighting => sighting.Facet).ThenBy(sighting => sighting.X).ThenBy(sighting => sighting.Y)
                .ToArray();
            selected.IntersectWith(matches);
            RebuildRows();
            status.Text = matches.Length > 150
                ? TazLang.Get("detached_map_sighting_more", ["150", matches.Length.ToString()]) : "";
            UpdateActions();
        }
    }

    private void ShowNearbyProfessions(Action back)
    {
        Show();
        var world = _map.MapWorld;
        int facet = world.MapIndex;
        var people = world.MapSightings.NearbyPeople().ToArray();
        var status = Label("");
        var profession = new MyraInputBox { HintText = TazLang.Get("detached_map_profession_hint") };
        var picker = Choice(people.Select(person =>
        {
            string name = person.Name.Length == 0 ? $"0x{person.Serial:X8}" : person.Name;
            return person.Profession.Length == 0 ? name : $"{name} · {person.Profession}";
        }), 0);
        _content.Widgets.Add(Row(
            DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_back"), back),
            DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_profession_refresh"), () => ShowNearbyProfessions(back))));
        if (people.Length == 0)
        {
            _content.Widgets.Add(Label(TazLang.Get("detached_map_profession_empty")));
            return;
        }

        _content.Widgets.Add(Label(TazLang.Get("detached_map_profession_help")));
        _content.Widgets.Add(picker);
        _content.Widgets.Add(profession);
        _content.Widgets.Add(DesktopAssistantTheme.ActionButton(TazLang.Get("detached_map_profession_save"), Save, primary: true));
        _content.Widgets.Add(status);
        picker.ListView.SelectedIndexChanged += (_, _) => FillProfession();
        FillProfession();

        void FillProfession()
        {
            if (picker.ListView.SelectedIndex is not int index)
                return;
            string suggested = people[index].Profession;
            profession.Text = suggested.Length == 0 ? "" : char.ToUpperInvariant(suggested[0]) + suggested[1..];
            status.Text = "";
        }

        void Save()
        {
            if (picker.ListView.SelectedIndex is not int index)
                return;
            string label = profession.Text?.Trim() ?? "";
            if (label.Length is 0 or > 25 || label.IndexOfAny([',', '\r', '\n']) >= 0)
            {
                status.Text = TazLang.Get("detached_map_profession_invalid");
                return;
            }

            if (world.MapIndex != facet || !world.Mobiles.TryGetValue(people[index].Serial, out var person)
                || person.IsDestroyed || person.IsDead || person.Distance > world.ClientViewRange)
            {
                status.Text = TazLang.Get("detached_map_profession_missing");
                return;
            }

            var point = new Point(person.X, person.Y);
            var existing = _map.DesktopUserMarkers?.FirstOrDefault(marker => marker.MapId == facet && marker.X == point.X
                && marker.Y == point.Y && marker.Name.Equals(label, StringComparison.OrdinalIgnoreCase));
            if (existing?.MarkerIconName == "map-vendor")
            {
                status.Text = TazLang.Get("detached_map_profession_already_saved");
                return;
            }

            bool saved = _map.TryChangeDesktopMarker(existing, new WorldMapGump.WMapMarker
            {
                X = point.X, Y = point.Y, MapId = facet, Name = label, ColorName = "green", MarkerIconName = "map-vendor", ZoomIndex = 4
            });
            status.Text = saved
                ? TazLang.Get("detached_map_profession_saved", [label])
                : TazLang.Get("detached_map_marker_write_failed");
        }
    }

    private string CurrentTownText()
    {
        var sightings = _map.MapWorld.MapSightings;
        if (sightings.CurrentTown() is { } town)
            return TazLang.Get("detached_map_current_town", [town.Name]);

        return TazLang.Get(sightings.Towns.Count == 0 ? "detached_map_no_towns" : "detached_map_outside_town");
    }

    private void ShowTownAreas()
    {
        Show();
        _content.Widgets.Add(Row(new MyraButton("Back", ShowSightings), Label("Town areas")));
        _content.Widgets.Add(Label("Stand near the town center. Enter its name and the distance to its edge in tiles."));
        var sightings = _map.MapWorld.MapSightings;
        var name = new MyraInputBox { HintText = "Town name" };
        var radius = new MyraInputBox { Width = 65, Text = "96", InputFilter = MyraInputBox.DigitInputFilter };
        var status = Label("");
        _content.Widgets.Add(name);
        _content.Widgets.Add(Row(Label("Distance"), radius));
        _content.Widgets.Add(new MyraButton("Save around my position", () =>
        {
            if (name.Text is { Length: <= 60 } && int.TryParse(radius.Text, out int tiles) && sightings.SaveTown(name.Text, tiles))
            {
                sightings.Flush();
                ShowTownAreas();
            }
            else
                status.Text = "Enter a town name and a distance from 8 to 512 tiles.";
        }));
        _content.Widgets.Add(status);

        var towns = sightings.Towns.ToArray();
        if (towns.Length == 0)
            return;

        var list = new ListView { Height = 110 };
        foreach (MapTown town in towns)
            list.Widgets.Add(Label($"{town.Name} · Facet {town.Facet} · {town.X}, {town.Y} · {town.Radius} tiles"));
        _content.Widgets.Add(list);
        var remove = new MyraButton("Remove area", () =>
        {
            if (list.SelectedIndex is not int index)
                return;

            Confirm(TazLang.Get("remove"), TazLang.Get("detached_map_remove_town", [towns[index].Name]), () =>
            {
                sightings.RemoveTown(towns[index]);
                sightings.Flush();
                ShowTownAreas();
            }, destructive: true);
        }) { Enabled = false };
        MyraStyle.ApplyButtonDangerStyle(remove);
        list.SelectedIndexChanged += (_, _) => remove.Enabled = list.SelectedIndex.HasValue;
        _content.Widgets.Add(remove);
    }

    private void ShowCreatureTiers()
    {
        Show();
        _content.Widgets.Add(Row(new MyraButton("Back", ShowSightings), Label("Creature tiers")));
        var sightings = _map.MapWorld.MapSightings;
        string[] names = sightings.MonsterNames().ToArray();
        if (names.Length == 0)
        {
            _content.Widgets.Add(Label("Record a creature sighting to assign its tier."));
            return;
        }

        var filter = new MyraInputBox { HintText = "Find a recorded creature" };
        var list = new ListView { Height = 125 };
        var tier = Choice(["Automatic", "Monster", "Boss", "Super boss", TazLang.Get("detached_map_sighting_ignore")], 0);
        var tiers = new[] { MapSightingLayers.None, MapSightingLayers.Monsters, MapSightingLayers.Bosses, MapSightingLayers.SuperBosses, MapSightingLayers.Ignored };
        string[] shown = [];
        void Refresh()
        {
            list.Widgets.Clear();
            shown = names.Where(name => name.Contains(filter.Text ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (string name in shown)
                list.Widgets.Add(Label(name));
        }

        var apply = new MyraButton("Save tier", () =>
        {
            if (list.SelectedIndex is int index && tier.ListView.SelectedIndex is int selection)
            {
                sightings.SetTier(shown[index], tiers[selection]);
                sightings.Flush();
            }
        }) { Enabled = false };
        list.SelectedIndexChanged += (_, _) =>
        {
            apply.Enabled = list.SelectedIndex.HasValue;
            if (list.SelectedIndex is int index && index < shown.Length)
                tier.ListView.SelectedIndex = Math.Max(0, Array.IndexOf(tiers, sightings.TierFor(shown[index])));
        };
        filter.TextChangedByUser += (_, _) => Refresh();
        Refresh();
        _content.Widgets.Add(filter);
        _content.Widgets.Add(list);
        _content.Widgets.Add(tier);
        _content.Widgets.Add(apply);
    }
}
