#nullable enable

using System.Collections.Generic;
using ClassicUO.Common;
using ClassicUO.Configuration;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.Game.UI.MyraWindows.Widgets;
using Myra.Graphics2D.UI;
using Label = Myra.Graphics2D.UI.Label;

namespace ClassicUO.Game.UI.MyraWindows.Options.Tabs;

/// <summary>Options tab source for the info-bar manager (add, remove, and configure stat readouts)</summary>
public static class InfoBarsTab
{
    /// <summary>Returns the option fragment containing the info-bar editor widget</summary>
    internal static IOptionSource GetContent() =>
        OptionsUi.Vertical(
            Option.Custom(
                GetContentWidget,
                new SearchMetadata(
                    TazLang.Get("mog_buttoninfobar"),
                    Keywords: [TazLang.Get("mog_kw_infobarspaced"), TazLang.Get("mog_kw_infobar"), TazLang.Get("mog_kw_stat"),
                        TazLang.Get("mog_kw_counter"), TazLang.Get("mog_kw_reagent")]
                )
            )
        ).WithSearch(
            new SearchMetadata(
                TazLang.Get("mog_buttoninfobar"),
                [TazLang.Get("mog_kw_infobarspaced"), TazLang.Get("mog_kw_infobar"), TazLang.Get("mog_kw_stat")]
            )
        );

    private static Widget GetContentWidget()
    {
        Profile profile = ProfileManager.CurrentProfile;

        var root = new VerticalStackPanel { Spacing = 6 };
        var classic = new VerticalStackPanel { Spacing = 6, Visible = !profile.InfoBarStackedLayout };
        var stacked = BuildStackedOptions(profile);
        stacked.Visible = profile.InfoBarStackedLayout;

        // Show InfoBar checkbox
        root.Widgets.Add(MyraCheckButton.CreateWithCallback(
            profile.ShowInfoBar,
            b =>
            {
                profile.ShowInfoBar = b;
                InfoBarGump? infoBarGump = UIManager.GetGump<InfoBarGump>();
                if (b)
                {
                    if (infoBarGump == null)
                        UIManager.Add(new InfoBarGump(World.Instance) { X = 300, Y = 300 });
                    else
                    {
                        infoBarGump.ResetItems();
                        infoBarGump.SetInScreen();
                    }
                }
                else
                {
                    infoBarGump?.Dispose();
                }

                profile.Save();
            },
            TazLang.Get("mog_infobars_showinfobar")
        ));

        var layout = new ComboView { MinWidth = 205, VerticalAlignment = VerticalAlignment.Center };
        layout.ListView.Widgets.Add(new Label { Text = TazLang.Get("mog_infobars_layout_classic") });
        layout.ListView.Widgets.Add(new Label { Text = TazLang.Get("mog_infobars_layout_stacked") });
        layout.ListView.SelectedIndex = profile.InfoBarStackedLayout ? 1 : 0;
        layout.ListView.SelectedIndexChanged += (_, _) =>
        {
            if (layout.ListView.SelectedIndex is not int index)
                return;

            profile.InfoBarStackedLayout = index == 1;
            classic.Visible = !profile.InfoBarStackedLayout;
            stacked.Visible = profile.InfoBarStackedLayout;
            if (UIManager.GetGump<InfoBarGump>() is { } infoBar)
            {
                infoBar.ResetItems();
                infoBar.SetInScreen();
            }
            profile.Save();
        };
        root.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_layout"), MyraLabel.TextStyle.P).PlaceBefore(layout));
        root.Widgets.Add(stacked);
        root.Widgets.Add(classic);

        classic.Widgets.Add(OptionTabCommons.StyledFontSelector(
            TazLang.Get("mog_infobars_infobarfont"),
            new Accessor<string>(() => profile.InfoBarFont),
            _ => InfoBarGump.UpdateAllOptions()
        ));

        // Highlight type combo box
        var highlightCombo = new ComboView { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center };
        highlightCombo.ListView.Widgets.Add(new Label { Text = TazLang.Get("mog_infobars_highlightopt_textcolor") });
        highlightCombo.ListView.Widgets.Add(new Label { Text = TazLang.Get("mog_infobars_highlightopt_coloredbars") });
        highlightCombo.ListView.SelectedIndex = profile.InfoBarHighlightType;
        highlightCombo.ListView.SelectedIndexChanged += (_, _) =>
        {
            if (highlightCombo.ListView.SelectedIndex.HasValue)
                profile.InfoBarHighlightType = highlightCombo.ListView.SelectedIndex.Value;
        };
        classic.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_highlighttype"), MyraLabel.TextStyle.P).PlaceBefore(highlightCombo));

        classic.Widgets.Add(new MyraSpacer(1, 4));

        // Column headers
        var headers = new HorizontalStackPanel { Spacing = 4 };
        headers.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_label"), MyraLabel.TextStyle.TableHeader) { Width = 130, MinWidth = 130 });
        headers.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_color"), MyraLabel.TextStyle.TableHeader) { Width = 60, MinWidth = 60 });
        headers.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_data"), MyraLabel.TextStyle.TableHeader) { Width = 170, MinWidth = 170 });
        classic.Widgets.Add(headers);

        // Items list panel (rebuilt dynamically on add/remove)
        var itemsPanel = new VerticalStackPanel { Spacing = 3 };

        // Add item button
        classic.Widgets.Add(new MyraButton(TazLang.Get("mog_infobars_additem"), () =>
        {
            var ibi = new InfoBarItem(TazLang.Get("mog_infobars_hp"), InfoBarVars.HP, 0x3B9);
            World.Instance.InfoBars?.AddItem(ibi);
            UIManager.GetGump<InfoBarGump>()?.ResetItems();
            itemsPanel.Widgets.Add(BuildItemRow(ibi, itemsPanel));
        }));

        // Populate existing items
        List<InfoBarItem> existingItems = World.Instance.InfoBars?.GetInfoBars() ?? [];
        foreach (InfoBarItem item in existingItems)
            itemsPanel.Widgets.Add(BuildItemRow(item, itemsPanel));

        classic.Widgets.Add(itemsPanel.WrapInScroll(400));

        return root;
    }

    private static Widget BuildStackedOptions(Profile profile)
    {
        var panel = new VerticalStackPanel { Spacing = 6 };
        panel.Widgets.Add(new MyraLabel(TazLang.Get("mog_infobars_stacked_help"), MyraLabel.TextStyle.P) { Wrap = true });
        panel.Widgets.Add(MyraCheckButton.CreateWithCallback(profile.InfoBarCompactVitals, compact =>
        {
            profile.InfoBarCompactVitals = compact;
            UIManager.GetGump<InfoBarGump>()?.ResetItems();
            profile.Save();
        }, TazLang.Get("infobar_compact_vitals")));

        var locked = MyraCheckButton.CreateWithCallback(profile.InfoBarLocked, value =>
        {
            if (value == profile.InfoBarLocked)
                return;

            if (UIManager.GetGump<InfoBarGump>() is { } infoBar)
                infoBar.SetInfoBarLocked(value);
            else
                profile.InfoBarLocked = value;
            profile.Save();
        }, TazLang.Get("infobar_lock"));
        locked.BeforeRender += _ => locked.IsChecked = profile.InfoBarLocked;
        panel.Widgets.Add(locked);

        var vitals = new HorizontalStackPanel { Spacing = 6 };
        vitals.Widgets.Add(VitalPicker(profile.InfoBarShowHealth, value => profile.InfoBarShowHealth = value, "infobar_health"));
        vitals.Widgets.Add(VitalPicker(profile.InfoBarShowMana, value => profile.InfoBarShowMana = value, "mana"));
        vitals.Widgets.Add(VitalPicker(profile.InfoBarShowStamina, value => profile.InfoBarShowStamina = value, "stamina"));
        panel.Widgets.Add(vitals);

        AddCounters("infobar_consumables",
        [
            (InfoBarConsumableCatalog.Bandages, "healingassistant_bandages"),
            (InfoBarConsumableCatalog.Gold, "gold")
        ]);
        panel.Widgets.Add(new MyraLabel(TazLang.Get("infobar_ammunition"), MyraLabel.TextStyle.P));
        var ammo = InfoBarConsumableCatalog.Ammunition;
        for (int i = 0; i < ammo.Length; i += 2)
        {
            var row = new HorizontalStackPanel { Spacing = 6 };
            row.Widgets.Add(CounterPicker(profile, ammo[i].Graphic, ammo[i].NameKey, ammo[i].Key));
            if (i + 1 < ammo.Length)
                row.Widgets.Add(CounterPicker(profile, ammo[i + 1].Graphic, ammo[i + 1].NameKey, ammo[i + 1].Key));
            panel.Widgets.Add(row);
        }

        AddCounters("reagents", InfoBarConsumableCatalog.Reagents);
        AddCounters("infobar_pagan_reagents", InfoBarConsumableCatalog.PaganReagents);

        void AddCounters(string heading, (ushort Graphic, string NameKey)[] counters)
        {
            panel.Widgets.Add(new MyraLabel(TazLang.Get(heading), MyraLabel.TextStyle.P));
            for (int i = 0; i < counters.Length; i += 2)
            {
                var row = new HorizontalStackPanel { Spacing = 6 };
                row.Widgets.Add(CounterPicker(profile, counters[i].Graphic, counters[i].NameKey));
                if (i + 1 < counters.Length)
                    row.Widgets.Add(CounterPicker(profile, counters[i + 1].Graphic, counters[i + 1].NameKey));
                panel.Widgets.Add(row);
            }
        }

        MyraCheckButton VitalPicker(bool initial, System.Action<bool> set, string key) =>
            MyraCheckButton.CreateWithCallback(initial, value =>
            {
                set(value);
                UIManager.GetGump<InfoBarGump>()?.ResetItems();
                profile.Save();
            }, TazLang.Get(key));

        return panel;
    }

    private static MyraCheckButton CounterPicker(Profile profile, ushort graphic, string nameKey, string? ammoKey = null)
    {
        bool Matches(InfoBarConsumable counter) => counter != null && (ammoKey != null
            ? InfoBarConsumableCatalog.AmmoKey(counter) == ammoKey
            : counter.Hue == 0 && counter.Graphic == graphic);
        bool IsTracked() => profile.InfoBarConsumables?.Exists(Matches) == true;

        var picker = MyraCheckButton.CreateWithCallback(IsTracked(), selected =>
        {
            if (selected == IsTracked())
                return;

            profile.InfoBarConsumables ??= [];
            if (selected)
                profile.InfoBarConsumables.Add(new InfoBarConsumable(graphic, 0, "") { AmmoName = ammoKey });
            else
                profile.InfoBarConsumables.RemoveAll(Matches);

            UIManager.GetGump<InfoBarGump>()?.RefreshStackedCounters();
            profile.Save();
        }, TazLang.Get(nameKey));
        picker.MinWidth = 125;
        picker.BeforeRender += _ => picker.IsChecked = IsTracked();
        return picker;
    }

    private static Widget BuildItemRow(InfoBarItem item, VerticalStackPanel parent)
    {
        var row = new HorizontalStackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        // Label text input
        var labelInput = new MyraInputBox { Text = item.label, Width = 130, MinWidth = 130 };
        labelInput.TextChangedByUser += (_, _) =>
        {
            item.label = labelInput.Text;
            UIManager.GetGump<InfoBarGump>()?.ResetItems();
        };
        row.Widgets.Add(labelInput);

        // Hue picker button
        var hueBtn = new MyraButton(TazLang.Get("mog_infobars_color"), () =>
        {
            UIManager.GetGump<ModernColorPicker>()?.Dispose();
            UIManager.Add(new ModernColorPicker(World.Instance, h =>
            {
                item.hue = h;
                UIManager.GetGump<InfoBarGump>()?.ResetItems();
            }));
        })
        {
            Width = 60,
            MinWidth = 60,
            Tooltip = TazLang.Get("mog_infobars_huetooltipformat", [item.hue.ToString("X")])
        };
        row.Widgets.Add(hueBtn);

        // Variable type combo box
        var varCombo = new ComboView { Width = 170, MinWidth = 170 };
        foreach (string v in InfoBarManager.GetVars())
            varCombo.ListView.Widgets.Add(new Label { Text = v });
        varCombo.ListView.SelectedIndex = (int)item.var;
        varCombo.ListView.SelectedIndexChanged += (_, _) =>
        {
            if (varCombo.ListView.SelectedIndex.HasValue)
            {
                item.var = (InfoBarVars)varCombo.ListView.SelectedIndex.Value;
                UIManager.GetGump<InfoBarGump>()?.ResetItems();
            }
        };
        row.Widgets.Add(varCombo);

        // Delete button
        var deleteBtn = new MyraButton(TazLang.Get("mog_infobars_deletebuttonlabel"), () =>
        {
            World.Instance.InfoBars?.RemoveItem(item);
            UIManager.GetGump<InfoBarGump>()?.ResetItems();
            parent.Widgets.Remove(row);
        });
        MyraStyle.ApplyButtonDangerStyle(deleteBtn);
        row.Widgets.Add(deleteBtn);

        return row;
    }
}
