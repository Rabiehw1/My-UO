// SPDX-License-Identifier: BSD-2-Clause


using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.Utility.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;

namespace ClassicUO.Game.Managers
{
    public sealed class SkillsGroup
    {
        private readonly byte[] _list = new byte[60];

        public SkillsGroup()
        {
            for (int i = 0; i < _list.Length; i++)
            {
                _list[i] = 0xFF;
            }
        }

        public SkillsGroup Left { get; set; }
        public SkillsGroup Right { get; set; }
        public int Count;
        public bool IsMaximized;
        public string Name = TazLang.Get("no_name");

        public byte GetSkill(int index)
        {
            if (index < 0 || index >= Count)
            {
                return 0xFF;
            }

            return _list[index];
        }

        public void Add(byte item)
        {
            if (!Contains(item))
            {
                _list[Count++] = item;
            }
        }

        public void Remove(byte item)
        {
            bool removed = false;

            for (int i = 0; i < Count; i++)
            {
                if (_list[i] == item)
                {
                    removed = true;

                    for (; i < Count - 1; i++)
                    {
                        _list[i] = _list[i + 1];
                    }

                    break;
                }
            }

            if (removed)
            {
                Count--;

                if (Count < 0)
                {
                    Count = 0;
                }

                _list[Count] = 0xFF;
            }
        }

        public bool Contains(byte item)
        {
            for (int i = 0; i < Count; i++)
            {
                if (_list[i] == item)
                {
                    return true;
                }
            }

            return false;
        }

        public unsafe void Sort()
        {
            byte* table = stackalloc byte[60];
            int index = 0;

            int count = Client.Game.UO.FileManager.Skills.SkillsCount;

            for (int i = 0; i < count; i++)
            {
                for (int j = 0; j < Count; j++)
                {
                    if (Client.Game.UO.FileManager.Skills.GetSortedIndex(i) == _list[j])
                    {
                        table[index++] = _list[j];

                        break;
                    }
                }
            }

            for (int j = 0; j < Count; j++)
            {
                _list[j] = table[j];
            }
        }

        public void TransferTo(SkillsGroup group)
        {
            for (int i = 0; i < Count; i++)
            {
                group.Add(_list[i]);
            }

            group.Sort();
        }

        public void Save(XmlTextWriter xml)
        {
            xml.WriteStartElement("group");
            xml.WriteAttributeString("name", Name);
            xml.WriteAttributeString("isMaximized", IsMaximized.ToString());
            xml.WriteStartElement("skillids");

            for (int i = 0; i < Count; i++)
            {
                byte idx = GetSkill(i);

                if (idx != 0xFF)
                {
                    xml.WriteStartElement("skill");
                    xml.WriteAttributeString("id", idx.ToString());
                    xml.WriteEndElement();
                }
            }

            xml.WriteEndElement();
            xml.WriteEndElement();
        }
    }

    public sealed class SkillsGroupManager
    {
        private bool _isActive;
        private bool _hasOmegaClassGroups;
        public bool IsActive
        {
            get { return _isActive; }
            set
            {
                _isActive = value;
            }
        }

        private readonly World _world;

        public SkillsGroupManager(World world)
        {
            _world = world;
        }

        public readonly List<SkillsGroup> Groups = new List<SkillsGroup>();


        public void Add(SkillsGroup g) => Groups.Add(g);

        public bool Remove(SkillsGroup g)
        {
            if (Groups[0] == g)
            {
                Renderer.Camera camera = Client.Game.Scene.Camera;

                var messageBox = new MessageBoxGump(_world, 200, 125, TazLang.Get("cannot_delete_this_group"), null)
                {
                    X = camera.Bounds.X + camera.Bounds.Width / 2 - 100,
                    Y = camera.Bounds.Y + camera.Bounds.Height / 2 - 62
                };

                UIManager.Add(messageBox);

                return false;
            }

            Groups.Remove(g);
            g.TransferTo(Groups[0]);

            return true;
        }

        public void Load()
        {
            Groups.Clear();
            _hasOmegaClassGroups = false;

            string path = Path.Combine(ProfileManager.ProfilePath, "skillsgroups.xml");

            if (!File.Exists(path))
            {
                Log.Trace("No skillsgroups.xml file. Creating a default file.");

                MakeDefault();

                return;
            }

            var doc = new XmlDocument();

            try
            {
                doc.Load(path);
            }
            catch (Exception ex)
            {
                MakeDefault();

                Log.Error(ex.ToString());

                return;
            }



            XmlElement root = doc["skillsgroups"];
            if (root != null)
            {
                Boolean.TryParse(root.GetAttribute("isActive"), out _isActive);
                bool.TryParse(root.GetAttribute("omegaClassGroups"), out _hasOmegaClassGroups);
                foreach (XmlElement xml in root.GetElementsByTagName("group"))
                {
                    var g = new SkillsGroup();
                    g.Name = xml.GetAttribute("name");

                    Boolean.TryParse(xml.GetAttribute("isMaximized"), out g.IsMaximized);

                    XmlElement xmlIdsRoot = xml["skillids"];

                    if (xmlIdsRoot != null)
                    {
                        foreach (XmlElement xmlIds in xmlIdsRoot.GetElementsByTagName("skill"))
                        {
                            g.Add(byte.Parse(xmlIds.GetAttribute("id")));
                        }
                    }

                    g.Sort();
                    Add(g);
                }
            }

            if (Groups.Count == 0)
                MakeDefault();
            else if (UpdateOmegaClassGroups())
                Save();
        }


        public void Save()
        {
            string path = Path.Combine(ProfileManager.ProfilePath, "skillsgroups.xml");

            using (var xml = new XmlTextWriter(path, Encoding.UTF8)
            {
                Formatting = Formatting.Indented,
                IndentChar = '\t',
                Indentation = 1
            })
            {
                xml.WriteStartDocument(true);
                xml.WriteStartElement("skillsgroups");
                xml.WriteAttributeString("isActive", IsActive.ToString());
                xml.WriteAttributeString("omegaClassGroups", _hasOmegaClassGroups.ToString());

                foreach (SkillsGroup k in Groups)
                {
                    k.Save(xml);
                }

                xml.WriteEndElement();
                xml.WriteEndDocument();
            }
        }


        public void MakeDefault()
        {
            Groups.Clear();

            bool loaded = LoadMULFile(Client.Game.UO.FileManager.GetUOFilePath("skillgrp.mul"));
            if (!loaded && !IsOmegaProfile())
            {
                MakeDefaultMiscellaneous();
                MakeDefaultCombat();
                MakeDefaultTradeSkills();
                MakeDefaultMagic();
                MakeDefaultWilderness();
                MakeDefaultThieving();
                MakeDefaultBard();
            }

            _hasOmegaClassGroups = false;
            UpdateOmegaClassGroups();

            foreach (SkillsGroup g in Groups)
            {
                g.Sort();
            }

            Save();
        }

        private static bool IsOmegaProfile() =>
            ProfileManager.CurrentProfile?.ServerName?.Contains("Omega", StringComparison.OrdinalIgnoreCase) == true ||
            string.Equals(Settings.GlobalSettings.IP, "zuluhotelomega.dynu.net", StringComparison.OrdinalIgnoreCase);

        private bool UpdateOmegaClassGroups()
        {
            if (_hasOmegaClassGroups || !IsOmegaProfile())
                return false;

            ApplyOmegaClassGroups(Groups, Client.Game.UO.FileManager.Skills.SkillsCount);
            foreach (SkillsGroup group in Groups)
                group.Sort();

            _hasOmegaClassGroups = true;
            return true;
        }

        // https://zuluhotelomega.com/infovault/classes/
        private static readonly (string Name, string LabelKey, byte[] Skills)[] OmegaClasses =
        [
            ("Bard", "trainer_class_bard", [6, 12, 15, 20, 29, 9, 22, 36]),
            ("Crafter", "trainer_class_crafter", [4, 7, 8, 11, 44, 45, 34, 37]),
            ("Mage", "trainer_class_mage", [0, 16, 23, 3, 25, 26, 46, 32]),
            ("Ranger", "trainer_class_ranger", [2, 35, 31, 10, 13, 18, 38, 39]),
            ("Thief", "trainer_class_thief", [14, 21, 24, 30, 48, 28, 33, 47]),
            ("Warrior", "trainer_class_warrior", [1, 42, 17, 41, 5, 40, 27, 43]),
            ("Bladesinger", "trainer_class_bladesinger", [1, 15, 42, 29, 9, 22, 40, 27]),
            ("Mystic Archer", "trainer_class_mysticarcher", [31, 13, 16, 18, 25, 26, 46, 38]),
            ("Paladin", "trainer_class_paladin", [16, 41, 25, 26, 46, 5, 40, 27]),
        ];

        internal static void ApplyOmegaClassGroups(List<SkillsGroup> groups, int skillCount)
        {
            string miscName = TazLang.Get("miscellaneous");
            SkillsGroup miscellaneous = groups.Find(group =>
                string.Equals(group.Name, "Miscellaneous", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(group.Name, miscName, StringComparison.OrdinalIgnoreCase));
            if (miscellaneous == null)
            {
                miscellaneous = new SkillsGroup { Name = miscName };
                groups.Insert(0, miscellaneous);
            }

            foreach (var (name, labelKey, skills) in OmegaClasses)
            {
                string localizedName = TazLang.Get(labelKey);
                SkillsGroup group = groups.Find(group =>
                    string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(group.Name, localizedName, StringComparison.OrdinalIgnoreCase));
                if (group == null)
                {
                    group = new SkillsGroup { Name = localizedName };
                    groups.Add(group);
                }

                for (int i = group.Count - 1; i >= 0; i--)
                {
                    byte skill = group.GetSkill(i);
                    if (skill >= skillCount || Array.IndexOf(skills, skill) < 0)
                        group.Remove(skill);
                }

                foreach (byte skill in skills)
                    if (skill < skillCount)
                        group.Add(skill);
            }

            // Keep every skill accessible, including skills displaced from the old class groups.
            SkillsGroup unused = groups.Find(group =>
                string.Equals(group.Name, "Not Used", StringComparison.OrdinalIgnoreCase)) ?? miscellaneous;
            for (byte skill = 0; skill < skillCount; skill++)
                if (!groups.Exists(group => group.Contains(skill)))
                    unused.Add(skill);
        }

        private void MakeDefaultMiscellaneous()
        {
            var g = new SkillsGroup();
            g.Name = TazLang.Get("miscellaneous");
            g.Add(4);
            g.Add(6);
            g.Add(10);
            g.Add(12);
            g.Add(19);
            g.Add(3);
            g.Add(36);

            Add(g);
        }

        private void MakeDefaultCombat()
        {
            int count = Client.Game.UO.FileManager.Skills.SkillsCount;

            var g = new SkillsGroup();
            g.Name = TazLang.Get("combat");
            g.Add(1);
            g.Add(31);
            g.Add(42);
            g.Add(17);
            g.Add(41);
            g.Add(5);
            g.Add(40);
            g.Add(27);

            if (count > 57)
            {
                g.Add(57);
            }

            g.Add(43);

            if (count > 50)
            {
                g.Add(50);
            }

            if (count > 51)
            {
                g.Add(51);
            }

            if (count > 52)
            {
                g.Add(52);
            }

            if (count > 53)
            {
                g.Add(53);
            }

            Add(g);
        }

        private void MakeDefaultTradeSkills()
        {
            var g = new SkillsGroup();
            g.Name = TazLang.Get("trade_skills");
            g.Add(0);
            g.Add(7);
            g.Add(8);
            g.Add(11);
            g.Add(13);
            g.Add(23);
            g.Add(44);
            g.Add(45);
            g.Add(34);
            g.Add(37);

            Add(g);
        }

        private void MakeDefaultMagic()
        {
            int count = Client.Game.UO.FileManager.Skills.SkillsCount;

            var g = new SkillsGroup();
            g.Name = TazLang.Get("magic");
            g.Add(16);

            if (count > 56)
            {
                g.Add(56);
            }

            g.Add(25);
            g.Add(46);

            if (count > 55)
            {
                g.Add(55);
            }

            g.Add(26);

            if (count > 54)
            {
                g.Add(54);
            }

            g.Add(32);

            if (count > 49)
            {
                g.Add(49);
            }

            Add(g);
        }

        private void MakeDefaultWilderness()
        {
            var g = new SkillsGroup();
            g.Name = TazLang.Get("wilderness");
            g.Add(2);
            g.Add(35);
            g.Add(18);
            g.Add(20);
            g.Add(38);
            g.Add(39);

            Add(g);
        }

        private void MakeDefaultThieving()
        {
            var g = new SkillsGroup();
            g.Name = TazLang.Get("thieving");
            g.Add(14);
            g.Add(21);
            g.Add(24);
            g.Add(30);
            g.Add(48);
            g.Add(28);
            g.Add(33);
            g.Add(47);

            Add(g);
        }

        private void MakeDefaultBard()
        {
            var g = new SkillsGroup();
            g.Name = TazLang.Get("bard");
            g.Add(15);
            g.Add(29);
            g.Add(9);
            g.Add(22);

            Add(g);
        }

        private bool LoadMULFile(string path)
        {
            var info = new FileInfo(path);

            if (!info.Exists)
            {
                return false;
            }

            try
            {
                byte skillidx = 0;
                bool unicode = false;

                using (var bin = new BinaryReader(File.OpenRead(info.FullName)))
                {
                    int start = 4;
                    int strlen = 17;
                    int count = bin.ReadInt32();

                    if (count == -1)
                    {
                        unicode = true;
                        count = bin.ReadInt32();
                        start *= 2;
                        strlen *= 2;
                    }


                    var sb = new StringBuilder(17);

                    var g = new SkillsGroup();
                    g.Name = TazLang.Get("miscellaneous");

                    var groups = new SkillsGroup[count];
                    groups[0] = g;

                    for (int i = 0; i < count - 1; ++i)
                    {
                        short strbuild;
                        bin.BaseStream.Seek(start + i * strlen, SeekOrigin.Begin);

                        if (unicode)
                        {
                            while ((strbuild = bin.ReadInt16()) != 0)
                            {
                                sb.Append((char)strbuild);
                            }
                        }
                        else
                        {
                            while ((strbuild = bin.ReadByte()) != 0)
                            {
                                sb.Append((char)strbuild);
                            }
                        }

                        groups[i + 1] = new SkillsGroup
                        {
                            Name = sb.ToString()
                        };

                        sb.Clear();
                    }

                    bin.BaseStream.Seek(start + (count - 1) * strlen, SeekOrigin.Begin);

                    while (bin.BaseStream.Length != bin.BaseStream.Position)
                    {
                        int grp = bin.ReadInt32();

                        if (grp < groups.Length && skillidx < Client.Game.UO.FileManager.Skills.SkillsCount)
                        {
                            groups[grp].Add(skillidx++);
                        }
                    }

                    for (int i = 0; i < groups.Length; i++)
                    {
                        Add(groups[i]);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error($"Error while reading skillgrp.mul, using CUO defaults! exception given is: {e}");

                return false;
            }

            return Groups.Count != 0;
        }
    }
}