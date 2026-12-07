// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Renderer;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps
{
    public class InfoBarGump : ResizableGump
    {
        private readonly AlphaBlendControl _background;
        private StackedInfoBarPanel _stackedPanel;
        private Rectangle _stackedWindowSpace;

        private readonly List<InfoBarControl> _infobarControls = new List<InfoBarControl>();
        private long _refreshTime;

        public override bool IsLocked => _isLocked;

        public InfoBarGump(World world) : base(world, ProfileManager.CurrentProfile.InfoBarSize.X, ProfileManager.CurrentProfile.InfoBarSize.Y, 50, 20, 0, 0)
        {
            CanBeLocked = true; //For base gump locking, resizable uses a special locking procedure
            CanMove = true;
            _prevCanMove = true;
            AcceptMouseInput = true;
            AcceptKeyboardInput = false;
            CanCloseWithRightClick = false;
            _prevCloseWithRightClick = false;
            ShowBorder = true;
            _prevBorder = true;

            Insert(0, _background = new AlphaBlendControl(0.7f) { Width = Width - 8, Height = Height - 8, X = 4, Y = 4, Parent = this });

            ResetItems();
            SetLockStatus(ProfileManager.CurrentProfile.InfoBarLocked);

        }

        public override GumpType GumpType => GumpType.InfoBar;

        public void ResetItems()
        {
            _stackedPanel?.Dispose();
            _stackedPanel = null;
            foreach (InfoBarControl c in _infobarControls)
            {
                c.Dispose();
            }

            _infobarControls.Clear();

            Profile profile = ProfileManager.CurrentProfile;
            bool stacked = profile.InfoBarStackedLayout;
            ShowBorder = !stacked && !IsLocked;
            _background.IsVisible = !stacked;
            if (stacked)
            {
                _stackedPanel = Add(new StackedInfoBarPanel(this, profile));
                ApplyStackedSize(profile.InfoBarStackedSize);
                return;
            }

            Point size = ResizeWindow(profile.InfoBarSize);
            (Width, Height) = (size.X, size.Y);
            OnResize();

            List<InfoBarItem> infoBarItems = World.InfoBars.GetInfoBars();

            for (int i = 0; i < infoBarItems.Count; i++)
            {
                var info = new InfoBarControl(this, infoBarItems[i].label, infoBarItems[i].var, infoBarItems[i].hue);

                _infobarControls.Add(info);
                Add(info);
            }
        }

        internal void RefreshStackedCounters()
        {
            if (_stackedPanel == null)
                return;

            _stackedPanel.ReloadCounters();
            ApplyStackedSize(ProfileManager.CurrentProfile.InfoBarStackedSize);
            _stackedPanel.Arrange(Width, Height);
        }

        internal void ResizeStackedTo(Point size)
        {
            if (_stackedPanel != null && !IsLocked)
                ApplyStackedSize(_stackedPanel.ToStoredSize(size));
        }

        internal void SaveStackedSize()
        {
            if (_stackedPanel == null)
                return;

            Profile profile = ProfileManager.CurrentProfile;
            profile.InfoBarStackedSize = _stackedPanel.ToStoredSize(new Point(Width, Height));
            profile.Save();
        }

        private void ApplyStackedSize(Point requested)
        {
            Rectangle space = StackedWindowSpace();
            Point size = ResizeWindow(_stackedPanel.FitSize(requested, new Point(space.Width, space.Height)));
            X = Math.Clamp(X, 0, Math.Max(0, space.Right - size.X));
            Y = Math.Clamp(Y, 0, Math.Max(0, space.Bottom - size.Y));
            _stackedWindowSpace = StackedWindowSpace();
            if (Width == size.X && Height == size.Y && _stackedPanel.Width == size.X && _stackedPanel.Height == size.Y)
                return;

            (Width, Height) = (size.X, size.Y);
            OnResize();
        }

        private Rectangle StackedWindowSpace()
        {
            int left = Math.Max(0, X), top = Math.Max(0, Y);
            return new Rectangle(left, top, ScaleHelper.LogicalWindowWidth - left, ScaleHelper.LogicalWindowHeight - top);
        }

        protected override void OnDragEnd(int x, int y)
        {
            base.OnDragEnd(x, y);
            if (_stackedPanel != null)
                ApplyStackedSize(ProfileManager.CurrentProfile.InfoBarStackedSize);
        }

        internal void SetInfoBarLocked(bool locked) => SetLockStatus(locked);

        public void UpdateOptions() => ResetItems();

        public static void UpdateAllOptions() => UIManager.ForEach<InfoBarGump>(c => c.UpdateOptions());

        public override void Update()
        {
            if (IsDisposed)
            {
                return;
            }

            if (_stackedPanel != null && UIManager.DraggingControl != this && _stackedWindowSpace != StackedWindowSpace())
                ApplyStackedSize(ProfileManager.CurrentProfile.InfoBarStackedSize);

            if (_stackedPanel == null && _refreshTime < Time.Ticks)
            {
                _refreshTime = (long)Time.Ticks + 250;

                int x = 6, y = 6;

                foreach (InfoBarControl c in _infobarControls)
                {
                    if (x + c.Width + 8 > Width)
                    {
                        y += c.Height;
                        x = 6;
                    }

                    c.X = x;
                    c.Y = y;

                    x += c.Width + 8;
                }
            }

            base.Update();

            _background.Width = Width - 8;
            _background.Height = Height - 8;
        }

        public override void OnResize()
        {
            base.OnResize();

            if (!ProfileManager.CurrentProfile.InfoBarStackedLayout)
                ProfileManager.CurrentProfile.InfoBarSize = new Point(Width, Height);
            else
                _stackedPanel?.Arrange(Width, Height);
        }

        protected override void SetLockStatus(bool locked)
        {
            base.SetLockStatus(locked);
            if (ProfileManager.CurrentProfile is { } profile)
            {
                profile.InfoBarLocked = locked;
                if (profile.InfoBarStackedLayout)
                {
                    ShowBorder = false;
                    _stackedPanel?.UpdateLock();
                }
            }
        }

        public override void Restore(XmlElement xml)
        {
            base.Restore(xml);
            SetLockStatus(ProfileManager.CurrentProfile.InfoBarLocked);
        }
    }


    public class InfoBarControl : Control
    {
        private readonly InfoBarGump _gump;
        private TextBox _data;
        private readonly TextBox _label;
        private readonly ResizableStaticPic _pic;
        private ushort _warningLinesHue;

        public InfoBarControl(InfoBarGump gump, string label, InfoBarVars var, ushort hue)
        {
            _gump = gump;
            AcceptMouseInput = false;
            WantUpdateSize = true;
            CanMove = false;
            Hue = hue;

            _label = TextBox.GetOne(label, ProfileManager.CurrentProfile.InfoBarFont, ProfileManager.CurrentProfile.InfoBarFontSize, hue, TextBox.RTLOptions.Default());

            if (label.StartsWith(@"\"))
            {
                if (ushort.TryParse(label.Substring(1), out ushort gphc))
                {
                    _label.IsVisible = false;
                    Add(_pic = new ResizableStaticPic(gphc, 20, 20) { Hue = hue });
                }
            }

            Var = var;
            _data = TextBox.GetOne(string.Empty, ProfileManager.CurrentProfile.InfoBarFont, ProfileManager.CurrentProfile.InfoBarFontSize, 0x0481, TextBox.RTLOptions.Default());
            _data.X = _label.IsVisible ? _label.Width + 3 : _pic.Width;

            Add(_label);
            Add(_data);
        }

        public string Text => _label.Text;
        public InfoBarVars Var { get; }

        public ushort Hue { get; }
        protected long _refreshTime = (long)Time.Ticks - 1;

        private void BuildDataLabel()
        {
            _data?.Dispose();
            _data = TextBox.GetOne(string.Empty, ProfileManager.CurrentProfile.InfoBarFont, ProfileManager.CurrentProfile.InfoBarFontSize, 0x0481, TextBox.RTLOptions.Default());
            _data.X = _label.IsVisible ? _label.Width + 3 : _pic.Width;
        }

        public override void Update()
        {
            if (IsDisposed)
            {
                return;
            }

            if (_refreshTime < Time.Ticks)
            {
                _refreshTime = (long)Time.Ticks + 250;

                if(_data == null || _data.IsDisposed)
                    BuildDataLabel();

                string newData = GetVarData(Var) ?? string.Empty;
                if (!newData.Equals(_data.Text))
                {
                    _data.SetText(newData);
                    _data.WantUpdateSize = true;
                    WantUpdateSize = true;
                }

                if (ProfileManager.CurrentProfile.InfoBarHighlightType == 0 || Var == InfoBarVars.NameNotoriety)
                {
                    ushort hue = GetVarHue(Var);
                    if (!hue.Equals((ushort)_data.Hue))
                    {
                        _data.Hue = hue;
                    }
                }
                else
                {
                    if ((ushort)_data.Hue != 0x0481)
                    {
                        _data.Hue = 0x0481;
                    }
                    _warningLinesHue = GetVarHue(Var);
                }
            }

            base.Update();
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            base.Draw(batcher, x, y);

            if (Var != InfoBarVars.NameNotoriety && ProfileManager.CurrentProfile.InfoBarHighlightType == 1 && _warningLinesHue != 0x0481)
            {
                Vector3 hueVector = ShaderHueTranslator.GetHueVector(_warningLinesHue);

                batcher.Draw
                (
                    SolidColorTextureCache.GetTexture(Color.White),
                    new Rectangle
                    (
                        _data.ScreenCoordinateX,
                        _data.ScreenCoordinateY,
                        _data.Width,
                        2
                    ),
                    hueVector
                );

                batcher.Draw
                (
                    SolidColorTextureCache.GetTexture(Color.White),
                    new Rectangle
                    (
                        _data.ScreenCoordinateX,
                        _data.ScreenCoordinateY + Parent.Height - 2,
                        _data.Width,
                        2
                    ),
                    hueVector
                );
            }

            return true;
        }

        private string GetVarData(InfoBarVars var)
        {
            switch (var)
            {
                case InfoBarVars.HP: return $"{_gump.World.Player.Hits}/{_gump.World.Player.HitsMax}";

                case InfoBarVars.Mana: return $"{_gump.World.Player.Mana}/{_gump.World.Player.ManaMax}";

                case InfoBarVars.Stamina: return $"{_gump.World.Player.Stamina}/{_gump.World.Player.StaminaMax}";

                case InfoBarVars.Weight: return $"{_gump.World.Player.Weight}/{_gump.World.Player.WeightMax}";

                case InfoBarVars.Followers: return $"{_gump.World.Player.Followers}/{_gump.World.Player.FollowersMax}";

                case InfoBarVars.Gold: return _gump.World.Player.Gold.ToString();

                case InfoBarVars.Damage: return $"{_gump.World.Player.DamageMin}-{_gump.World.Player.DamageMax}";

                case InfoBarVars.Armor: return _gump.World.Player.PhysicalResistance.ToString();

                case InfoBarVars.Luck: return _gump.World.Player.Luck.ToString();

                case InfoBarVars.FireResist: return _gump.World.Player.FireResistance.ToString();

                case InfoBarVars.ColdResist: return _gump.World.Player.ColdResistance.ToString();

                case InfoBarVars.PoisonResist: return _gump.World.Player.PoisonResistance.ToString();

                case InfoBarVars.EnergyResist: return _gump.World.Player.EnergyResistance.ToString();

                case InfoBarVars.LowerReagentCost: return _gump.World.Player.LowerReagentCost.ToString();

                case InfoBarVars.SpellDamageInc: return _gump.World.Player.SpellDamageIncrease.ToString();

                case InfoBarVars.FasterCasting: return _gump.World.Player.FasterCasting.ToString();

                case InfoBarVars.FasterCastRecovery: return _gump.World.Player.FasterCastRecovery.ToString();

                case InfoBarVars.HitChanceInc: return _gump.World.Player.HitChanceIncrease.ToString();

                case InfoBarVars.DefenseChanceInc: return _gump.World.Player.DefenseChanceIncrease.ToString();

                case InfoBarVars.LowerManaCost: return _gump.World.Player.LowerManaCost.ToString();

                case InfoBarVars.DamageChanceInc: return _gump.World.Player.DamageIncrease.ToString();

                case InfoBarVars.SwingSpeedInc: return _gump.World.Player.SwingSpeedIncrease.ToString();

                case InfoBarVars.StatsCap: return _gump.World.Player.StatsCap.ToString();

                case InfoBarVars.NameNotoriety: return _gump.World.Player.Name;

                case InfoBarVars.TithingPoints: return _gump.World.Player.TithingPoints.ToString();

                default: return "";
            }
        }

        private ushort GetVarHue(InfoBarVars var)
        {
            float percent;

            switch (var)
            {
                case InfoBarVars.HP:
                    percent = _gump.World.Player.Hits / (float) _gump.World.Player.HitsMax;

                    if (percent <= 0.25)
                    {
                        return 0x0021;
                    }
                    else if (percent <= 0.5)
                    {
                        return 0x0030;
                    }
                    else if (percent <= 0.75)
                    {
                        return 0x0035;
                    }
                    else
                    {
                        return 0x0481;
                    }

                case InfoBarVars.Mana:
                    percent = _gump.World.Player.Mana / (float) _gump.World.Player.ManaMax;

                    if (percent <= 0.25)
                    {
                        return 0x0021;
                    }
                    else if (percent <= 0.5)
                    {
                        return 0x0030;
                    }
                    else if (percent <= 0.75)
                    {
                        return 0x0035;
                    }
                    else
                    {
                        return 0x0481;
                    }

                case InfoBarVars.Stamina:
                    percent = _gump.World.Player.Stamina / (float)_gump.World.Player.StaminaMax;

                    if (percent <= 0.25)
                    {
                        return 0x0021;
                    }
                    else if (percent <= 0.5)
                    {
                        return 0x0030;
                    }
                    else if (percent <= 0.75)
                    {
                        return 0x0035;
                    }
                    else
                    {
                        return 0x0481;
                    }

                case InfoBarVars.Weight:
                    percent = _gump.World.Player.Weight / (float)_gump.World.Player.WeightMax;

                    if (percent >= 1)
                    {
                        return 0x0021;
                    }
                    else if (percent >= 0.75)
                    {
                        return 0x0030;
                    }
                    else if (percent >= 0.5)
                    {
                        return 0x0035;
                    }
                    else
                    {
                        return 0x0481;
                    }

                case InfoBarVars.NameNotoriety: return Notoriety.GetHue(_gump.World.Player.NotorietyFlag);

                default: return 0x0481;
            }
        }
    }
}
