// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using ClassicUO.Configuration;
using ClassicUO.Utility;
using ClassicUO.Utility.Logging;

namespace ClassicUO.Game.Managers
{
    public sealed record InfoBarConsumable(ushort Graphic, ushort Hue, string Label)
    {
        public string AmmoName { get; init; }
    }

    internal static class InfoBarConsumableCatalog
    {
        internal const ushort Bandages = 0x0E21;
        internal const ushort Arrows = 0x0F3F;
        internal const ushort Gold = 0x0EED;

        internal const ushort Bolts = 0x1BFB;

        internal static readonly (ushort Graphic, string Key, string NameKey)[] Ammunition =
        [
            (Arrows, "arrow", "infobar_arrows"),
            (Arrows, "fire arrow", "infobar_fire_arrows"),
            (Arrows, "ice arrow", "infobar_ice_arrows"),
            (Bolts, "bolt", "infobar_crossbow_bolts"),
            (Bolts, "thunder bolt", "infobar_thunder_bolts")
        ];

        internal static string AmmoKey(InfoBarConsumable counter) => counter.AmmoName ??
            (counter is { Graphic: Arrows, Hue: 0 } && string.IsNullOrEmpty(counter.Label) ? "arrow" : null);

        internal static string AmmoKey(string name, ushort graphic, ushort hue)
        {
            string label = CleanLabel(name, null, stripAmount: true).ToLowerInvariant();
            if (label.StartsWith("a ", StringComparison.Ordinal))
                label = label[2..];
            else if (label.StartsWith("an ", StringComparison.Ordinal))
                label = label[3..];

            if (label.EndsWith('s'))
                label = label[..^1];
            if (label == "crossbow bolt")
                label = "bolt";

            return label switch
            {
                "fire arrow" or "ice arrow" or "thunder bolt" => label,
                "" or "arrow" when graphic == Arrows && hue == 0 => "arrow",
                "" or "bolt" when graphic == Bolts && hue == 0 => "bolt",
                _ => null
            };
        }

        internal static readonly (ushort Graphic, string NameKey)[] PaganReagents =
        [
            (0x0F78, "bat_wing"),
            (0x0F8F, "grave_dust"),
            (0x0F7D, "daemon_blood"),
            (0x0F8E, "nox_crystal"),
            (0x0F8A, "pig_iron")
        ];

        internal static readonly (ushort Graphic, string NameKey)[] Reagents =
        [
            (0x0F7A, "black_pearl"),
            (0x0F7B, "bloodmoss"),
            (0x0F84, "garlic"),
            (0x0F85, "ginseng"),
            (0x0F86, "mandrake_root"),
            (0x0F88, "nightshade"),
            (0x0F8C, "sulfurous_ash"),
            (0x0F8D, "spiders_silk")
        ];

        internal static string CounterLabel(InfoBarConsumable counter)
        {
            string ammoKey = AmmoKey(counter);
            string ammoLabel = Array.Find(Ammunition, ammo => ammo.Key == ammoKey).NameKey;
            if (ammoLabel != null)
                return TazLang.Get(ammoLabel);

            string label = CleanLabel(counter.Label);
            if (label.Length != 0)
                return label;

            string nameKey = counter.Graphic switch
            {
                Bandages => "healingassistant_bandages",
                Arrows => "infobar_arrows",
                Gold => "gold",
                _ => Array.Find(Reagents, reagent => reagent.Graphic == counter.Graphic).NameKey
                    ?? Array.Find(PaganReagents, reagent => reagent.Graphic == counter.Graphic).NameKey
            };
            return nameKey != null ? TazLang.Get(nameKey) :
                TazLang.Get("infobar_counter_unnamed", [counter.Graphic.ToString("X4")]);
        }

        internal static string CleanLabel(string label, int? amount = null, bool stripAmount = false)
        {
            string unformatted = StringHelper.RemoveBaseFontTags(label);
            int lineEnd = unformatted.IndexOfAny(['\r', '\n']);
            string text = (lineEnd < 0 ? unformatted : unformatted[..lineEnd]).Trim();
            int space = text.IndexOf(' ');
            // Old OPL names may have put a stack size inside a color tag.
            if (space > 0 && int.TryParse(text.AsSpan(0, space), out int prefix)
                && (stripAmount || amount == prefix || (amount == null && unformatted != label)))
                text = text[(space + 1)..].TrimStart();
            return text;
        }
    }

    public sealed class InfoBarManager
    {
        private readonly World _world;
        private readonly List<InfoBarItem> infoBarItems;

        public InfoBarManager(World world)
        {
            infoBarItems = new List<InfoBarItem>();
            _world = world;
        }

        public List<InfoBarItem> GetInfoBars() => infoBarItems;

        public static string[] GetVars() => Enum.GetNames(typeof(InfoBarVars));

        public void AddItem(InfoBarItem ibi) => infoBarItems.Add(ibi);

        public void RemoveItem(InfoBarItem item) => infoBarItems.Remove(item);

        public void Clear() => infoBarItems.Clear();

        public void Save()
        {
            string path = Path.Combine(ProfileManager.ProfilePath, "infobar.xml");

            using (var xml = new XmlTextWriter(path, Encoding.UTF8)
            {
                Formatting = Formatting.Indented,
                IndentChar = '\t',
                Indentation = 1
            })
            {
                xml.WriteStartDocument(true);
                xml.WriteStartElement("infos");

                foreach (InfoBarItem info in infoBarItems)
                {
                    info.Save(xml);
                }

                xml.WriteEndElement();
                xml.WriteEndDocument();
            }
        }

        public void Load()
        {
            string path = Path.Combine(ProfileManager.ProfilePath, "infobar.xml");

            if (!File.Exists(path))
            {
                CreateDefault();
                Save();

                return;
            }

            var doc = new XmlDocument();

            try
            {
                doc.Load(path);
            }
            catch (Exception ex)
            {
                Log.Error(ex.ToString());
                return;
            }

            infoBarItems.Clear();

            XmlElement root = doc["infos"];

            if (root == null)
                return;

            foreach (XmlElement xml in root.GetElementsByTagName("info"))
            {
                try
                {
                    var item = new InfoBarItem(xml);
                    infoBarItems.Add(item);
                }
                catch (Exception ex)
                {
                    Log.Error($"Failed to construct an Info-Bar item - {ex}");
                }
            }
        }

        public void CreateDefault()
        {
            infoBarItems.Clear();

            infoBarItems.Add(new InfoBarItem("", InfoBarVars.NameNotoriety, 0x3D2));
            infoBarItems.Add(new InfoBarItem(TazLang.Get("hits"), InfoBarVars.HP, 0x1B6));
            infoBarItems.Add(new InfoBarItem(TazLang.Get("mana"), InfoBarVars.Mana, 0x1ED));
            infoBarItems.Add(new InfoBarItem(TazLang.Get("stam"), InfoBarVars.Stamina, 0x22E));
            infoBarItems.Add(new InfoBarItem(TazLang.Get("weight"), InfoBarVars.Weight, 0x3D2));
        }
    }

    public enum InfoBarVars
    {
        HP = 0,
        Mana,
        Stamina,
        Weight,
        Followers,
        Gold,
        Damage,
        Armor,
        Luck,
        FireResist,
        ColdResist,
        PoisonResist,
        EnergyResist,
        LowerReagentCost,
        SpellDamageInc,
        FasterCasting,
        FasterCastRecovery,
        HitChanceInc,
        DefenseChanceInc,
        LowerManaCost,
        DamageChanceInc,
        SwingSpeedInc,
        StatsCap,
        NameNotoriety,
        TithingPoints
    }

    public class InfoBarItem
    {
        public InfoBarItem(string label, InfoBarVars var, ushort labelColor)
        {
            this.label = label;
            this.var = var;
            hue = labelColor;
        }


        public InfoBarItem(XmlElement xml)
        {
            if (xml == null)
            {
                return;
            }

            label = xml.GetAttribute("text");
            var = (InfoBarVars) int.Parse(xml.GetAttribute("var"));
            hue = ushort.Parse(xml.GetAttribute("hue"));
        }

        public ushort hue;

        public string label;
        public InfoBarVars var;

        public void Save(XmlTextWriter writer)
        {
            writer.WriteStartElement("info");
            writer.WriteAttributeString("text", label);
            writer.WriteAttributeString("var", ((int) var).ToString());
            writer.WriteAttributeString("hue", hue.ToString());
            writer.WriteEndElement();
        }
    }
}
