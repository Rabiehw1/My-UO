// SPDX-License-Identifier: BSD-2-Clause

using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Utility;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

public partial class ShopGump
{
    private const int BuyPadding = 12;
    private const int BuyStockWidth = 338;
    private const int BuyCartWidth = 264;
    private const int BuyCartX = BuyPadding * 2 + BuyStockWidth;
    private const int BuyListY = 88;
    private const int BuyFooterHeight = 62;

    private readonly StbTextBox _buySearch;
    private readonly AlphaBlendControl _buyBackground;
    private readonly Area _buyFooter;
    private readonly Label _buyNoMatches;
    private readonly HitBox _buyResize;
    private bool _refreshBuyResults;

    public ShopGump(World world, uint vendorSerial) : base(world, vendorSerial, 0)
    {
        IsBuyGump = true;
        AcceptMouseInput = AcceptKeyboardInput = CanMove = CanCloseWithRightClick = true;
        Width = BuyCartX + BuyCartWidth + BuyPadding;

        _shopItems = new Dictionary<uint, ShopItem>();
        _transactionItems = new Dictionary<uint, TransactionItem>();

        Add(_buyBackground = new AlphaBlendControl(0.94f)
        {
            Width = Width,
            BaseColor = new Color(23, 21, 19)
        });
        Add(new Line(0, 0, Width, 2, new Color(156, 125, 65).PackedValue) { AcceptMouseInput = false });

        Add(BuyLabel(TazLang.Get("vendor_buy_inventory", "Shop Inventory"), BuyPadding, 10, 0x0035));
        Add(BuyLabel(TazLang.Get("vendor_buy_bill", "Bill of Sale"), BuyCartX, 10, 0x0035));
        Add(BuyLabel(TazLang.Get("vendor_buy_add_hint", "Double-click an item to add it."), BuyCartX, 39));
        Add(BuyLabel(TazLang.Get("vendor_buy_item_price", "Item / price"), BuyPadding, 65));
        Add(BuyLabel(TazLang.Get("vendor_buy_stock", "Stock"), BuyPadding + 274, 65));
        Add(BuyLabel(TazLang.Get("vendor_buy_quantity", "Qty"), BuyCartX + 9, 65));
        Add(BuyLabel(TazLang.Get("vendor_buy_item", "Item"), BuyCartX + 50, 65));

        const int searchHeight = 22;
        const int clearWidth = 23;
        _buySearch = new StbTextBox(0xFF, 40, 0, true, FontStyle.None, 0x0481)
        {
            X = BuyPadding,
            Y = 35,
            Width = BuyStockWidth - clearWidth - 3,
            Height = searchHeight,
            Multiline = false,
            PlaceHolderText = TazLang.Get("gridcontainer_search", "Search...")
        };
        _buySearch.Add(new AlphaBlendControl(0.9f)
        {
            Width = _buySearch.Width,
            Height = searchHeight,
            BaseColor = new Color(57, 50, 41)
        });
        _buySearch.SetTooltip(TazLang.Get("vendor_buy_search_tooltip", "Search item names and properties."));
        _buySearch.TextChanged += (_, _) =>
        {
            _shopScrollArea.ResetScrollbarPosition();
            _refreshBuyResults = true;
        };
        Add(_buySearch);

        var clearSearch = BuyButton(TazLang.Get("gridcontainer_clearsearch", "X"),
            _buySearch.X + _buySearch.Width + 3, _buySearch.Y, clearWidth, -1);
        clearSearch.SetTooltip(TazLang.Get("gridcontainer_clearsearch_tooltip", "Clear search"));
        clearSearch.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtonType.Left)
                _buySearch.ClearText();
        };
        Add(clearSearch);

        Add(_shopScrollArea = new ScrollArea(BuyPadding, BuyListY, BuyStockWidth, 1, true));
        Add(_transactionScrollArea = new ScrollArea(BuyCartX, BuyListY, BuyCartWidth, 1, true));
        _transactionScrollArea.Add(_transactionDataBox = new DataBox(0, 0, 1, 1));
        Add(_buyNoMatches = BuyLabel(TazLang.Get("vendor_buy_no_matches", "No matching items."), BuyPadding + 5, BuyListY + 8));
        _buyNoMatches.IsVisible = false;

        Add(_buyFooter = new Area(false)
        {
            X = BuyCartX,
            Width = BuyCartWidth,
            Height = BuyFooterHeight,
            WantUpdateSize = false,
            AcceptMouseInput = false,
            AcceptKeyboardInput = false
        });
        _buyFooter.Add(BuyLabel(TazLang.Get("vendor_buy_total", "Total"), 0, 0));
        _buyFooter.Add(_totalLabel = BuyLabel("0 gp", 63, 0, 0x0035));
        _buyFooter.Add(BuyLabel(TazLang.Get("vendor_buy_gold", "Gold"), 0, 18));
        _buyFooter.Add(_playerGoldLabel = BuyLabel($"{World.Player.Gold:N0} gp", 63, 18));
        _buyFooter.Add(BuyButton(TazLang.Get("vendor_buy_commit", "Buy"), 102, 36, 74, (int)Buttons.Accept));
        _buyFooter.Add(BuyButton(TazLang.Get("vendor_buy_clear_bill", "Clear bill"), 182, 36, 82, (int)Buttons.Clear));

        Add(_buyResize = new HitBox(BuyPadding, 0, 28, 8, TazLang.Get("vendor_buy_resize", "Drag to resize")));
        _buyResize.Add(new Line(0, 3, 28, 2, Color.Gray.PackedValue) { AcceptMouseInput = false });
        _buyResize.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtonType.Left)
            {
                _initialHeight = _shopScrollArea.Height;
                _isPressing = true;
            }
        };
        _buyResize.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtonType.Left)
                _isPressing = false;
        };

        ResizeBuyWindow(ProfileManager.CurrentProfile.VendorGumpHeight);
        CenterXInViewPort();
        CenterYInViewPort();
    }

    private static Label BuyLabel(string text, int x, int y, ushort hue = 0x0481) =>
        new(text, true, hue, font: 0xFF) { X = x, Y = y, AcceptMouseInput = false };

    private static NiceButton BuyButton(string text, int x, int y, int width, int button) =>
        new(x, y, width, 22, ButtonAction.Activate, text)
        {
            ButtonParameter = button,
            BackgroundColor = new Color(62, 50, 35),
            IsSelectable = false,
            DisplayBorder = true
        };

    private void ResizeBuyWindow(int height)
    {
        int maxHeight = Math.Clamp(ScaleHelper.LogicalWindowHeight - BuyListY - BuyFooterHeight - BuyPadding, 100, 640);
        int listHeight = Math.Clamp(height, 100, maxHeight);
        _shopScrollArea.Height = _transactionScrollArea.Height = listHeight;
        _buyFooter.Y = BuyListY + listHeight + 6;
        Height = _buyBackground.Height = _buyFooter.Y + _buyFooter.Height + BuyPadding;
        _buyResize.Y = Height - 13;
    }

    private void UpdateBuyWindow(int dragOffset)
    {
        if (_isPressing && dragOffset != 0)
        {
            ResizeBuyWindow(_initialHeight + dragOffset);
            ProfileManager.CurrentProfile.VendorGumpHeight = _shopScrollArea.Height;
        }

        if (!_refreshBuyResults)
            return;

        _refreshBuyResults = false;
        string query = _buySearch.Text.Trim();
        int y = 0;
        foreach (ShopItem item in _shopScrollArea.Children.OfType<ShopItem>())
        {
            item.IsVisible = query.Length == 0 || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (World.OPL.TryGetNameAndData(item.LocalSerial, out string name, out string data)
                    && (name.ContainsIgnoreCase(query) || data.ContainsIgnoreCase(query)));
            if (item.IsVisible)
            {
                item.Y = y;
                y += item.Height + 2;
            }
        }

        _buyNoMatches.IsVisible = y == 0 && query.Length != 0;
    }
}
