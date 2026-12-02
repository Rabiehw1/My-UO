// SPDX-License-Identifier: BSD-2-Clause


using System;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using ClassicUO.Game.Scenes;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.IO;
using ClassicUO.Renderer;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ClassicUO.Assets;

namespace ClassicUO.Game.GameObjects
{
    public partial class Item
    {
        private static EquipConvData? _equipConvData;

        public override bool Draw(UltimaBatcher2D batcher, int posX, int posY, float depth)
        {
            if (IsDestroyed)
            {
                return false;
            }

            if (
                _isLight
                || DisplayedGraphic >= 0x3E02 && DisplayedGraphic <= 0x3E0B
                || DisplayedGraphic >= 0x3914 && DisplayedGraphic <= 0x3929
            )
            {
                Client.Game.GetScene<GameScene>().AddLight(this, this, posX + 22, posY + 22);
            }

            if (!AllowedToDraw)
            {
                return false;
            }

            //Engine.DebugInfo.ItemsRendered++;
            Vector3 hueVec;

            posX += (int)Offset.X;
            posY += (int)(Offset.Y + Offset.Z);

            float alpha = AlphaHue / 255f;

            if (IsCorpse)
            {
                hueVec = ShaderHueTranslator.GetHueVector(0, false, alpha);
                return DrawCorpse(batcher, posX, posY - 3, hueVec, depth);
            }

            bool isSelected = ReferenceEquals(SelectedObject.Object, this);
            ushort hue = Hue;
            ushort graphic = DisplayedGraphic;
            bool partial = ItemData.IsPartialHue;
            if (ProfileManager.CurrentProfile.AutoAvoidObstacules) {
                if  (StaticFilters.isHumanAndMonster(graphic))
                {
                    if (StaticFilters.IsOutStamina(World))
                    {
                        Client.Game.UO.FileManager.TileData.StaticData[Graphic].SetImpassable(true);
                    }
                    else
                    {
                        Client.Game.UO.FileManager.TileData.StaticData[Graphic].SetImpassable(false);
                    }

                }
            }

            if (OnGround)
            {
                if (ItemData.IsAnimated)
                {
                    if (ProfileManager.CurrentProfile.FieldsType == 2)
                    {
                        if (StaticFilters.IsFireField(Graphic))
                        {
                            graphic = Constants.FIELD_REPLACE_GRAPHIC;
                            hue = 0x0020;
                        }
                        else if (StaticFilters.IsParalyzeField(Graphic))
                        {
                            graphic = Constants.FIELD_REPLACE_GRAPHIC;
                            hue = 0x0058;
                        }
                        else if (StaticFilters.IsEnergyField(Graphic))
                        {
                            graphic = Constants.FIELD_REPLACE_GRAPHIC;
                            hue = 0x0070;
                        }
                        else if (StaticFilters.IsPoisonField(Graphic))
                        {
                            graphic = Constants.FIELD_REPLACE_GRAPHIC;
                            hue = 0x0044;
                        }
                        else if (StaticFilters.IsWallOfStone(Graphic))
                        {
                            graphic = Constants.FIELD_REPLACE_GRAPHIC;
                            hue = 0x038A;
                        }
                    }
                }

                if (ItemData.IsContainer && SelectedObject.SelectedContainer == this)
                {
                    hue = 0x0035;
                    partial = false;
                }
            }

            if (
                isSelected
                && ProfileManager.CurrentProfile.HighlightGameObjects
                && ProfileManager.CurrentProfile.HoverHighlightItems
            )
            {
                hue = Constants.HIGHLIGHT_CURRENT_OBJECT_HUE;
                partial = false;
            }
            else if (
                ProfileManager.CurrentProfile.NoColorObjectsOutOfRange
                && Distance > World.ClientViewRange
            )
            {
                hue = Constants.OUT_RANGE_COLOR;
            }
            else if (World.Player.IsDead && ProfileManager.CurrentProfile.EnableBlackWhiteEffect)
            {
                hue = Constants.DEAD_RANGE_COLOR;
            }
            else if (IsHidden)
            {
                hue = 0x038E;
            }

            hueVec = ShaderHueTranslator.GetHueVector(hue, partial, alpha);

            if (!IsMulti && !IsCoin && Amount > 1 && ItemData.IsStackable)
            {
                DrawStaticAnimated(batcher, graphic, posX - 5, posY - 5, hueVec, false, depth, outlineColor: OutlineColor);
            }

            if (
                !SerialHelper.IsValid(Serial)
                && IsMulti
                && World.TargetManager.TargetingState == CursorTarget.MultiPlacement
            )
            {
                hueVec.Z = 0.5f;
            }

            DrawStaticAnimated(batcher, graphic, posX, posY, hueVec, false, depth, outlineColor: OutlineColor);

            return true;
        }



        private bool DrawCorpse(
            UltimaBatcher2D batcher,
            int posX,
            int posY,
            Vector3 hueVec,
            float depth
        )
        {
            if (IsDestroyed || World.CorpseManager.Exists(Serial, 0))
            {
                return false;
            }

            posX += 22;
            posY += 22;

            byte direction = (byte)((byte)Layer & 0x7F & 7);
            Client.Game.UO.Animations.GetAnimDirection(ref direction, ref IsFlipped);

            byte animIndex = (byte)AnimIndex;
            ushort graphic = GetGraphicForAnimation();

            Client.Game.UO.Animations.ConvertBodyIfNeeded(ref graphic, isCorpse: IsCorpse);
            AnimationGroupsType animGroup = Client.Game.UO.Animations.GetAnimType(graphic);
            AnimationFlags animFlags = Client.Game.UO.Animations.GetAnimFlags(graphic);
            byte group = GetCorpseDeathAction(graphic, animFlags, animGroup);

            bool ishuman = IsHumanCorpse;

            DrawLayer(
                batcher,
                posX,
                posY,
                this,
                Layer.Invalid,
                animIndex,
                ishuman,
                Hue,
                IsFlipped,
                hueVec.Z,
                group,
                direction,
                hueVec,
                depth
            );

            for (int i = 0; i < Constants.USED_LAYER_COUNT; i++)
            {
                Layer layer = LayerOrder.UsedLayers[direction, i];

                DrawLayer(
                    batcher,
                    posX,
                    posY,
                    this,
                    layer,
                    animIndex,
                    ishuman,
                    0,
                    IsFlipped,
                    hueVec.Z,
                    group,
                    direction,
                    hueVec,
                    depth
                );
            }

            return true;
        }

        private void DrawLayer(
            UltimaBatcher2D batcher,
            int posX,
            int posY,
            Item owner,
            Layer layer,
            byte animIndex,
            bool ishuman,
            ushort color,
            bool flipped,
            float alpha,
            byte animGroup,
            byte dir,
            Vector3 hueVec,
            float depth
        )
        {
            if (TryGetCorpseFrame(layer, animIndex, ishuman, animGroup, dir, ref color, out bool ispartialhue,
                    out SpriteInfo spriteInfo, out _, out _, out _, out _))
            {
                Point origin = CorpseFrameOrigin(posX, posY, spriteInfo, flipped);
                posX = origin.X;
                posY = origin.Y;

                if (color == 0)
                {
                    if ((color & 0x8000) != 0)
                    {
                        ispartialhue = true;
                        color &= 0x7FFF;
                    }

                    if (color == 0 && _equipConvData.HasValue)
                    {
                        color = _equipConvData.Value.Color;
                        ispartialhue = false;
                    }
                }

                if (
                    ProfileManager.CurrentProfile.NoColorObjectsOutOfRange
                    && owner.Distance > World.ClientViewRange
                )
                {
                    hueVec = ShaderHueTranslator.GetHueVector(
                        Constants.OUT_RANGE_COLOR + 1,
                        false,
                        1
                    );
                }
                else if (
                    World.Player.IsDead && ProfileManager.CurrentProfile.EnableBlackWhiteEffect
                )
                {
                    hueVec = ShaderHueTranslator.GetHueVector(
                        Constants.DEAD_RANGE_COLOR + 1,
                        false,
                        1
                    );
                }
                else
                {
                    if (ProfileManager.CurrentProfile.CorpseContainerStyle != CorpseContainerStyle.Original && SelectedObject.CorpseObject == owner)
                    {
                        color = 0x0034;
                    }
                    else if (
                        ProfileManager.CurrentProfile.HighlightGameObjects
                        && ProfileManager.CurrentProfile.HoverHighlightCorpses
                        && ReferenceEquals(SelectedObject.Object, owner)
                    )
                    {
                        color = Constants.HIGHLIGHT_CURRENT_OBJECT_HUE;
                    }

                    hueVec = ShaderHueTranslator.GetHueVector(color, ispartialhue, alpha);
                }

                var pos = new Vector2(posX, posY);
                Rectangle rect = spriteInfo.UV;

                int diffY = (spriteInfo.UV.Height + spriteInfo.Center.Y);
                int value = /*!isMounted && diffX <= 44 ? spriteInfo.UV.Height * 2 :*/
                Math.Max(1, diffY);
                int count = Math.Max((spriteInfo.UV.Height / value) + 1, 2);

                rect.Height = Math.Min(value, rect.Height);
                int remains = spriteInfo.UV.Height - rect.Height;

                int tiles = (byte)owner.Direction % 2 == 0 ? 2 : 2;

                for (int i = 0; i < count; ++i)
                {
                    //hueVec.Y = 1;
                    //hueVec.X = 0x44 + (i * 20);

                    batcher.Draw(
                        spriteInfo.Texture,
                        pos,
                        rect,
                        hueVec,
                        0f,
                        Vector2.Zero,
                        1f,
                        flipped ? SpriteEffects.FlipHorizontally : SpriteEffects.None,
                        depth + 1f + (i * tiles)
                    //depth + (i * tiles) + (owner.PriorityZ * 0.001f)
                    );

                    pos.Y += rect.Height;
                    rect.Y += rect.Height;
                    rect.Height = remains; // Math.Min(value, remains);
                    remains -= rect.Height;
                }
            }
        }

        private bool TryGetCorpseFrame(Layer layer, byte animIndex, bool isHuman, byte group, byte direction,
            ref ushort color, out bool partialHue, out SpriteInfo sprite, out ushort graphic, out byte action,
            out bool isUop, out int frame)
        {
            _equipConvData = null;
            partialHue = false;
            sprite = default;
            graphic = 0;
            action = group;
            isUop = false;
            frame = 0;

            bool equipment = layer != Layer.Invalid;
            if (!equipment)
                graphic = GetGraphicForAnimation();
            else
            {
                if (!isHuman || FindItemByLayer(layer) is not { } item)
                    return false;

                graphic = item.ItemData.AnimID;
                partialHue = item.ItemData.IsPartialHue;
                color = item.Hue;
                if (Client.Game.UO.FileManager.Animations.EquipConversions.TryGetValue(graphic, out var map) &&
                    map.TryGetValue(graphic, out EquipConvData data))
                {
                    _equipConvData = data;
                    graphic = data.Graphic;
                }
            }

            var frames = Client.Game.UO.Animations.GetAnimationFrames(graphic, group, direction, out ushort newHue,
                out isUop, out graphic, out action, isEquip: equipment, isCorpse: !equipment);
            if (frames.IsEmpty)
                return false;

            if (color == 0)
                color = newHue;
            frame = Math.Min(animIndex, frames.Length - 1);
            sprite = frames[frame];
            return sprite.Texture != null;
        }

        private static Point CorpseFrameOrigin(int x, int y, SpriteInfo sprite, bool flipped) =>
            new(x - (flipped ? sprite.UV.Width - sprite.Center.X : sprite.Center.X),
                y - sprite.UV.Height - sprite.Center.Y);

        public override bool CheckMouseSelection()
        {
            if (!IsCorpse)
            {
                if (
                    ReferenceEquals(SelectedObject.Object, this)
                    || World.TargetManager.TargetingState == CursorTarget.MultiPlacement
                )
                {
                    return false;
                }

                ushort graphic = DisplayedGraphic;

                if (OnGround && ItemData.IsAnimated)
                {
                    if (
                        ProfileManager.CurrentProfile.FieldsType == 2
                        && (
                            StaticFilters.IsFireField(Graphic)
                            || StaticFilters.IsParalyzeField(Graphic)
                            || StaticFilters.IsEnergyField(Graphic)
                            || StaticFilters.IsPoisonField(Graphic)
                            || StaticFilters.IsWallOfStone(Graphic)
                        )
                    )
                    {
                        graphic = Constants.FIELD_REPLACE_GRAPHIC;
                    }
                    else
                    {
                        ref UOFileIndex index = ref Client.Game.UO.FileManager.Arts.File.GetValidRefEntry(
                            graphic + 0x4000
                        );

                        graphic += (ushort)index.AnimOffset;
                    }
                }

                if (Client.Game.UO.Arts.GetArt(graphic).Texture != null)
                {
                    ref UOFileIndex index = ref Client.Game.UO.FileManager.Arts.File.GetValidRefEntry(graphic + 0x4000);

                    Point position = RealScreenPosition;
                    position.X += (int)Offset.X;
                    position.Y += (int)(Offset.Y + Offset.Z);
                    position.X -= index.Width;
                    position.Y -= index.Height;

                    if (
                        Client.Game.UO.Arts.PixelCheck(
                            graphic,
                            SelectedObject.TranslatedMousePositionByViewport.X - position.X,
                            SelectedObject.TranslatedMousePositionByViewport.Y - position.Y
                        )
                    )
                    {
                        return true;
                    }
                    else if (!IsMulti && !IsCoin && Amount > 1 && ItemData.IsStackable)
                    {
                        if (
                            Client.Game.UO.Arts.PixelCheck(
                                graphic,
                                SelectedObject.TranslatedMousePositionByViewport.X - position.X + 5,
                                SelectedObject.TranslatedMousePositionByViewport.Y - position.Y + 5
                            )
                        )
                        {
                            return true;
                        }
                    }
                }
            }
            else
            {
                if (!SerialHelper.IsValid(Serial) || World.CorpseManager.Exists(Serial, 0) ||
                    World.TargetManager.TargetingState == CursorTarget.MultiPlacement)
                    return false;

                if (ReferenceEquals(SelectedObject.Object, this))
                    return true;

                var animations = Client.Game.UO.Animations;
                Point position = RealScreenPosition;
                position.X += (int)Offset.X + 22;
                position.Y += (int)(Offset.Y + Offset.Z) + 19;
                Point mouse = SelectedObject.TranslatedMousePositionByViewport;

                byte direction = (byte)((byte)Layer & 0x7F & 7);
                bool flipped = IsFlipped;
                animations.GetAnimDirection(ref direction, ref flipped);
                ushort body = GetGraphicForAnimation();
                animations.ConvertBodyIfNeeded(ref body, isCorpse: true);
                byte group = GetCorpseDeathAction(body, animations.GetAnimFlags(body), animations.GetAnimType(body));
                bool isHuman = IsHumanCorpse;

                // Test the same body and equipment frames used for drawing the corpse.
                for (int i = -1; i < Constants.USED_LAYER_COUNT; i++)
                {
                    Layer layer = i < 0 ? Layer.Invalid : LayerOrder.UsedLayers[direction, i];
                    ushort hue = 0;
                    if (!TryGetCorpseFrame(layer, AnimIndex, isHuman, group, direction, ref hue, out _,
                            out SpriteInfo sprite, out ushort graphic, out byte action, out bool isUop, out int frame))
                        continue;

                    Point origin = CorpseFrameOrigin(position.X, position.Y, sprite, flipped);
                    int x = mouse.X - origin.X;
                    if (flipped)
                        x = sprite.UV.Width - 1 - x;

                    if (animations.PixelCheckResolved(graphic, action, direction, isUop, frame, x, mouse.Y - origin.Y))
                        return true;
                }
            }

            return false;
        }
    }
}
