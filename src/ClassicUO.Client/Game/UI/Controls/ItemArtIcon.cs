using System;
using ClassicUO.Assets;
using ClassicUO.Renderer;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Controls;

/// <summary>Centered item art with transparent padding cropped and its aspect ratio preserved.</summary>
internal sealed class ItemArtIcon : Control
{
    private readonly SpriteInfo _art;
    private readonly Rectangle _source;
    private readonly Rectangle _destination;
    private readonly ushort _hue;
    private readonly bool _partialHue;

    internal ItemArtIcon(ushort graphic, ushort hue, int size)
    {
        Width = Height = size;
        AcceptMouseInput = WantUpdateSize = false;

        var arts = Client.Game.UO.Arts;
        _art = arts.GetArt(graphic);
        if (_art.Texture == null)
            return;

        // The cached bounds store the distance between the first and last visible pixel.
        Rectangle bounds = arts.GetRealArtBounds(graphic);
        var crop = new Rectangle(_art.UV.X + bounds.X, _art.UV.Y + bounds.Y, bounds.Width + 1, bounds.Height + 1);
        _source = bounds.IsEmpty ? _art.UV : Rectangle.Intersect(crop, _art.UV);
        if (_source.Width <= 0 || _source.Height <= 0)
            return;

        double scale = Math.Min(1d, (double)size / Math.Max(_source.Width, _source.Height));
        int width = Math.Max(1, (int)Math.Round(_source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(_source.Height * scale));
        _destination = new Rectangle((size - width) / 2, (size - height) / 2, width, height);
        _hue = hue;
        _partialHue = Client.Game.UO.FileManager.TileData.GetStaticTile(graphic).IsPartialHue;
    }

    public override bool Draw(UltimaBatcher2D batcher, int x, int y)
    {
        if (_art.Texture == null || _destination.IsEmpty || IsDisposed)
            return false;

        Rectangle destination = _destination;
        destination.Offset(x, y);
        batcher.Draw(_art.Texture, destination, _source, ShaderHueTranslator.GetHueVector(_hue, _partialHue, Alpha));
        return true;
    }
}
