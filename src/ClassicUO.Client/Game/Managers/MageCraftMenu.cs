#nullable enable
using System;
using System.Linq;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ClassicUO.Configuration;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Gumps;

namespace ClassicUO.Game.Managers;

internal static class MageCraftMenu
{
    internal static bool IsOmegaLive(string? connected, string? profile, string? login, string? hostname)
    {
        foreach (string? name in new[] { connected, profile, login })
        {
            if (name?.Contains("Beta", StringComparison.OrdinalIgnoreCase) == true)
                return false;
            if (name?.Contains("Omega", StringComparison.OrdinalIgnoreCase) == true)
                return true;
        }
        return string.Equals(hostname, "zuluhotelomega.dynu.net", StringComparison.OrdinalIgnoreCase);
    }

    // These entries are the classic menu rows captured by the working Inscription recording.
    internal static bool IsRecordedRecallChoice(bool circle, int index, ushort graphic, ushort hue) =>
        hue == 0 && (circle ? index == 4 && graphic == 0x20C3 : index == 8 && graphic == 0x209F);

    internal static bool IsRecordedPoisonType(MageCraftRecipe recipe, ushort graphic, ushort hue) =>
        recipe.Name == "Lesser Poison" && graphic == 0x0F0A && hue == 0;

    internal static bool IsMakeWhatPrompt(string? text) =>
        string.Equals(text?.Trim(), "Make what?", StringComparison.OrdinalIgnoreCase);

    internal static bool ConfirmsSharedMenu(bool owned, bool makeWhat, int relatedChoices) =>
        relatedChoices >= 2 || (relatedChoices == 1 && (owned || makeWhat));

    internal static bool IsCraftPrompt(string? text) =>
        text != null && (text.Contains("alchemy", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("what would you like to make", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("choose a potion", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("select a potion", StringComparison.OrdinalIgnoreCase));

    // Live calls the lesser tier "Light" in its alchemy book and recipe labels.
    internal static bool MatchesLiveChoice(MageCraftRecipe recipe, string text) =>
        MatchesChoice(recipe, LiveLabel(recipe, text));

    internal static string LiveLabel(MageCraftRecipe recipe, string? text) =>
        recipe.Tool == MageCraftTool.Mortar
            ? Regex.Replace(text ?? "", @"\blight\b", "lesser", RegexOptions.IgnoreCase)
            : text ?? "";

    internal static bool MatchesChoice(MageCraftRecipe recipe, string text)
    {
        // Menu rows can include the skill or material cost after the displayed recipe.
        string plain = Regex.Replace(WebUtility.HtmlDecode(text), "<[^>]*>", " ");
        string name = Regex.Replace(plain, @"(?:\s*\(\s*\d+(?:\.\d+)?\s*(?:%|skill|regs?|reagents?)?\s*\)|\s+(?:requires|costs?|[-–])\s+\d.*)\s*$",
            "", RegexOptions.IgnoreCase).Trim();
        if (recipe.Matches(name))
            return true;
        if (recipe.Tool != MageCraftTool.Mortar)
            return false;

        // Some reagent menus show only the strength, since the selected reagent already determines the family.
        string tier = MageCraftRecipe.Normalize(name);
        if (tier.Length == 0 && Regex.IsMatch(name, @"^normal(?:\s+potion)?$", RegexOptions.IgnoreCase))
            tier = "regular";
        return tier switch
        {
            "lesser" => recipe.Name.StartsWith("Lesser ", StringComparison.Ordinal),
            "greater" => recipe.Name.StartsWith("Greater ", StringComparison.Ordinal),
            "deadly" => recipe.Name == "Deadly Poison",
            "full" or "total" => recipe.Name == "Full Refresh",
            "standard" or "regular" => recipe.Name is "Heal" or "Poison" or "Explosion" or "Agility" or "Refresh" or "Strength" or "Night Sight" or "Cure",
            _ => false
        };
    }

    internal const uint BetaAlchemyGump = 0x01058D08;
    internal const int BetaIntellectAndMight = 910000;
    internal const int BetaPhandelFineIntellect = 65358;
    internal const int BetaMakeNow = 900005;

    internal static bool IsRecordedBetaPotionAction(int index, ushort graphic, ushort hue) =>
        index == 1 && graphic == 0x0F0C && hue == 0;

    internal static bool IsBetaLoopFinished(string text) =>
        PlainLabel(text).TrimEnd('.').Equals("You finished looping", StringComparison.OrdinalIgnoreCase);

    internal static bool IsBetaPotionMade(MageCraftRecipe recipe, string text)
    {
        const string start = "You make ";
        const string end = " and put it in your pack";
        string line = PlainLabel(text).TrimEnd('.');
        return line.StartsWith(start, StringComparison.OrdinalIgnoreCase) &&
            line.EndsWith(end, StringComparison.OrdinalIgnoreCase) &&
            line.Length > start.Length + end.Length &&
            recipe.Matches(line[start.Length..^end.Length]);
    }

    internal static int? FindRecordedBetaReply(Gump gump, int reply) =>
        gump.ServerSerial == BetaAlchemyGump &&
        gump.FindControls<Button>().Any(button => !button.IsDisposed && button.ButtonID == reply &&
            button.ButtonAction == ButtonAction.Activate && (button.Page == 0 || button.Page == Math.Max(1, gump.ActivePage)))
            ? reply : null;

    internal static readonly string[] BetaCategories =
        ["Intellect & Might", "Protection", "Healing & Refresh", "Utility", "Mage Specialist", "Rebirth"];

    internal static string PlainLabel(string text) =>
        Regex.Replace(WebUtility.HtmlDecode(text), "<[^>]*>", " ").Trim();

    internal static bool IsBetaCraftAction(string text) => MageCraftRecipe.Normalize(text) is "make new" or "make now";

    internal static bool IsBetaMakePotion(string text, ushort graphic, int count) =>
        (PlainLabel(text).Contains("potion", StringComparison.OrdinalIgnoreCase) &&
         MageCraftRecipe.Normalize(text) is "make" or "craft") ||
        (count == 2 && string.IsNullOrWhiteSpace(text) && graphic is >= 0x0F04 and <= 0x0F0D);

    internal static (string Material, int Required, int Available)? BetaMaterial(string text)
    {
        Match row = Regex.Match(PlainLabel(text),
            @"^(?<name>.+?)\s*[\[(](?<needed>[\d,]+)[\])]\s*--.*[\[(](?<available>[\d,]+)\s+available[\])]$",
            RegexOptions.IgnoreCase);
        return row.Success &&
            int.TryParse(row.Groups["needed"].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int needed) &&
            int.TryParse(row.Groups["available"].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int available)
            ? (row.Groups["name"].Value.Trim(), needed, available) : null;
    }

    internal static int? FindBetaRecipeReply(Gump gump, MageCraftRecipe recipe)
    {
        Control? categoryHeader = Header("Categories"), selectionHeader = Header("Selections");
        if (categoryHeader == null || selectionHeader == null || selectionHeader.X <= categoryHeader.X)
            return null;

        int divider = (categoryHeader.X + selectionHeader.X) / 2;
        return FindReply(gump, recipe.Matches, activePageOnly: true, labelFilter: label => label.X >= divider);

        Control? Header(string title) => gump.Children.OfType<Control>()
            .FirstOrDefault(control => (control.Page == 0 || control.Page == Math.Max(1, gump.ActivePage)) &&
                TextOf(control) is { } text && PlainLabel(text).Equals(title, StringComparison.OrdinalIgnoreCase));
    }

    private static string? TextOf(Control control) => control switch
    {
        Label label => label.Text,
        CroppedText cropped => cropped.Text,
        HtmlControl html => html.Text,
        _ => null
    };

    internal static int? FindReply(Gump gump, Func<string, bool> matchesLabel, bool pageSwitch = false,
        bool activePageOnly = false, Func<Control, bool>? labelFilter = null)
    {
        bool VisiblePage(Control control) => !activePageOnly || control.Page == 0 || control.Page == Math.Max(1, gump.ActivePage);
        var buttons = gump.FindControls<Button>()
            .Where(button => !button.IsDisposed && VisiblePage(button) && (pageSwitch
                ? button.ButtonAction == ButtonAction.SwitchPage && button.ToPage > 0
                : button.ButtonAction == ButtonAction.Activate && button.ButtonID > 0))
            .ToArray();
        double scale = ProfileManager.CurrentProfile?.ServerGumpScale ?? 1;
        var replies = gump.Children.OfType<Control>()
            .Where(control => VisiblePage(control) && (labelFilter == null || labelFilter(control)))
            .Select(control => (Control: control, Text: TextOf(control)))
            .Where(row => row.Text != null && matchesLabel(row.Text))
            .Select(row =>
            {
                var label = row.Control;
                var adjacent = buttons.Where(button => button.Page == label.Page || button.Page == 0)
                    .Select(button => (Button: button,
                        Horizontal: Math.Max(label.X - button.X - button.Width, button.X - label.X - label.Width),
                        Vertical: Math.Abs((button.Y + button.Height / 2) - (label.Y + label.Height / 2))))
                    .Where(match => match.Horizontal >= -6 * scale && match.Horizontal <= 64 * scale && match.Vertical <= 10 * scale)
                    .OrderBy(match => match.Vertical * 3 + Math.Abs(match.Horizontal))
                    .Take(2).ToArray();
                if (adjacent.Length == 0 || (adjacent.Length == 2 &&
                    adjacent[0].Vertical * 3 + Math.Abs(adjacent[0].Horizontal) ==
                    adjacent[1].Vertical * 3 + Math.Abs(adjacent[1].Horizontal)))
                    return (int?)null;
                return pageSwitch ? adjacent[0].Button.ToPage : adjacent[0].Button.ButtonID;
            }).OfType<int>().Distinct().Take(2).ToArray();
        return replies.Length == 1 ? replies[0] : null;
    }
}
