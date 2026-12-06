// SPDX-License-Identifier: BSD-2-Clause

using System;
using ClassicUO.Game.Managers;
using ClassicUO.Utility;

namespace ClassicUO.Game.GameObjects
{
    public sealed class FixedEffect : GameEffect
    {
        // Shortest time a play-once effect stays up, so a single-frame graphic doesn't just flicker.
        private const int MIN_PLAY_ONCE_MS = 1000;

        /// <param name="duration">
        /// Lifetime in ms. 0 (what POL shards send for "play and end") plays the animation through once; a negative
        /// value keeps the effect until it leaves view.
        /// </param>
        public FixedEffect(World world, EffectManager manager, ushort graphic, ushort hue, int duration, byte speed)
            : base(world, manager, graphic, hue, duration, speed)
        {
            // Read as "forever" by the base, which left stationary spell effects (e.g. Sorcerer's Bane's waterfall)
            // stuck on screen.
            if (duration == 0)
                Duration = Time.Ticks + Math.Max(MIN_PLAY_ONCE_MS, AnimDataFrame.FrameCount * IntervalInMs);
        }

        public FixedEffect
        (
            World world,
            EffectManager manager,
            ushort sourceX,
            ushort sourceY,
            sbyte sourceZ,
            ushort graphic,
            ushort hue,
            int duration,
            byte speed
        ) : this(world, manager, graphic, hue, duration, speed)
        {
            SetSource(sourceX, sourceY, sourceZ);
        }

        public FixedEffect
        (
            World world,
            EffectManager manager,
            uint sourceSerial,
            ushort sourceX,
            ushort sourceY,
            sbyte sourceZ,
            ushort graphic,
            ushort hue,
            int duration,
            byte speed
        ) : this(world, manager, graphic, hue, duration, speed)
        {
            Entity source = World.Get(sourceSerial);

            if (source != null && SerialHelper.IsValid(sourceSerial))
            {
                SetSource(source);
            }
            else
            {
                SetSource(sourceX, sourceY, sourceZ);
            }
        }

        public override void Update()
        {
            base.Update();

            if (!IsDestroyed)
            {
                (ushort x, ushort y, sbyte z) = GetSource();

                if (Source != null)
                {
                    Offset = Source.Offset;
                }

                if (X != x || Y != y || Z != z)
                {
                    SetInWorldTile(x, y, z);
                }
            }
        }
    }
}