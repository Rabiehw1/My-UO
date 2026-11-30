#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Gumps;

namespace ClassicUO.Game.Managers.Trainer;

internal static class BetaCraftTrainer
{
    private sealed record Recipe(string Name, int SkillIndex, int Minimum, int Cost, int Category, int Button);
    private enum Step { Category, Recipe, OpenMaterials, SelectMaterial, Make }
    private static Recipe? _recipe;
    private static string? _skillId;
    private static World? _world;
    private static Gump? _previous, _current, _materials;
    private static BlacksmithTrainer.BetaButton[] _buttons = [];
    private static Step _step;
    private static long _deadline, _replyAt;
    private static int _skill, _page, _bestPage, _bestDifficulty, _reserve;
    private static ushort _hue;
    private static bool _returning;
    private static readonly HashSet<string> PausedSkills = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, ushort> Woods = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = 0, ["plain"] = 0, ["regular"] = 0, ["normal"] = 0,
        ["pinetree"] = 0x046C, ["cherry"] = 0x0654, ["oak"] = 0x0415,
        ["purple passion"] = 0x0203, ["golden reflections"] = 0x0030,
        ["hardranger"] = 0x0505, ["jade"] = 0x048A, ["darkwood"] = 0x0455,
        ["stonewood"] = 0x0482, ["sun"] = 0x0498, ["gauntlet"] = 0x0504,
        ["swamp"] = 0x0499, ["stardust"] = 0x0489, ["silverleaf"] = 0x08FD,
        ["storm teal"] = 0x0542, ["emerald"] = 0x0487, ["blood"] = 0x066D,
        ["bloodhorse"] = 0x0507, ["crystal"] = 0x0492, ["doom"] = 0x049F,
        ["goddess"] = 0x0501, ["zulu"] = 0x0488, ["darkness"] = 0x0485, ["elven"] = 0x048D
    };
    private static readonly Dictionary<string, ushort> Hides = new(StringComparer.OrdinalIgnoreCase)
    {
        [""] = 0, ["plain"] = 0, ["regular"] = 0, ["normal"] = 0,
        ["angel"] = 0x048D, ["balron"] = 0x0485, ["goldendragon"] = 0x0030,
        ["golden dragon"] = 0x0030, ["ice crystal"] = 0x0492, ["lava"] = 0x0486,
        ["liche"] = 0x0496, ["lizard"] = 0x0852, ["necromancer"] = 0x0054, ["orc"] = 0x041E,
        ["ostard"] = 0x0415, ["rat"] = 0x07E2, ["serpent"] = 0x08FD, ["silver dragon"] = 0x0482,
        ["terathan"] = 0x0505, ["wolf"] = 0x044E, ["wyrm"] = 0x0487, ["dragon"] = 0x0494,
        ["daemon"] = 0x066D, ["balrog"] = 0x0488, ["troll"] = 0x054A
    };

    internal static bool Supports(string id) => id is "carpentry" or "bowcraft" or "tailoring";

    internal static bool Begin(World world, TrainerSkill skill, uint tool)
    {
        if (PausedSkills.Contains(skill.Id) || world.Player is not { IsDead: false } player)
            return false;

        Recipe recipe = skill.Id switch
        {
            "carpentry" => new("Black Staff", 11, 94, 10, 910007, 3568),
            "bowcraft" => new("Repeating Crossbow", 8, 100, 0, 910002, 9923),
            _ => new("Studded Tunic", 34, 105, 14, 910004, 5083)
        };
        int value = player.Skills.FirstOrDefault(entry => entry?.Index == recipe.SkillIndex)?.ValueFixed ?? 0;
        if (value < recipe.Minimum * 10)
            return false;
        if (world.Items.Get(tool) is not { IsDestroyed: false } item ||
            (item.Container != player.Serial && item.BackpackOrRootContainer != player.Backpack?.Serial) ||
            (skill.Id == "tailoring" && !TailoringTrainer.CanRecoverBeta(world)))
            return false;

        ClearAttempt();
        _world = world;
        _recipe = recipe;
        _skillId = skill.Id;
        _skill = value;
        _reserve = skill.Id == "bowcraft" ? ProfileManager.CurrentProfile.Trainer.FletchingLogReserve : 0;
        _previous = UIManager.GetGumpServer(player.LastGumpID);
        _deadline = Time.Ticks + 8000;
        _bestDifficulty = -1;
        world.ServerGumpReceived += OnGump;
        GameActions.DoubleClick(world, tool, ignoreQueue: true);
        return true;
    }

    internal static void Reset()
    {
        PausedSkills.Clear();
        ClearAttempt();
    }

    private static void ClearAttempt()
    {
        if (_world != null)
            _world.ServerGumpReceived -= OnGump;
        _world = null;
        _recipe = null;
        _skillId = null;
        _previous = _current = _materials = null;
        _buttons = [];
        _step = Step.Category;
        _page = _bestPage = 0;
        _returning = false;
    }

    private static void OnGump(Gump gump, string[] text)
    {
        if (gump.World != _world || !gump.IsFromServer)
            return;
        if (ReferenceEquals(gump, _previous))
            _previous = null;
        if (_step != Step.SelectMaterial ||
            !text.Any(line => line?.Contains("Choose a Material", StringComparison.OrdinalIgnoreCase) == true ||
                              ParseMaterial(line ?? "") != null))
            return;
        int offset = text.Sum(line => line?.Length ?? 0) + Math.Max(0, text.Length - 1);
        _buttons = BlacksmithTrainer.ReadBetaButtons(gump.PacketGumpText[offset..]).ToArray();
        _materials = gump;
    }

    internal static bool Waiting(World world)
    {
        if (_recipe is not { } recipe)
            return false;
        if (_world != world || world.Player is not { IsDead: false } player ||
            ProfileManager.CurrentProfile?.Trainer.Selected.Contains(_skillId!) != true)
        {
            ClearAttempt();
            return false;
        }
        if (Time.Ticks >= _deadline)
            return Stop(world, $"Didn't receive the expected {recipe.Name} gump at {_step}.");

        var gump = UIManager.GetGumpServer(player.LastGumpID);
        if (gump == null || !gump.IsFromServer || gump.World != world || ReferenceEquals(gump, _previous))
            return true;
        if (!ReferenceEquals(gump, _current))
        {
            _current = gump;
            _replyAt = Time.Ticks + 500;
        }
        if (Time.Ticks < _replyAt)
            return true;

        if (_step == Step.SelectMaterial)
            return !ReferenceEquals(gump, _materials) || SelectMaterial(world, gump, recipe);

        int button = _step switch
        {
            Step.Category => recipe.Category,
            Step.Recipe => recipe.Button,
            Step.OpenMaterials => 900010,
            _ => 900005
        };
        if (_step == Step.Recipe && ReadBaseRecipeSkill(gump, recipe.Name) is { } listed && listed * 10 > _skill)
            return Stop(world, $"{recipe.Name} requires {listed} skill.");

        if (_step == Step.OpenMaterials && recipe.Cost == 0)
            _recipe = recipe with { Cost = Math.Max(1, ReadDisplayedCost(gump.PacketGumpText)) };

        if (_step == Step.Make)
        {
            if (_skillId == "tailoring")
                TailoringTrainer.AwaitBetaTunic(world, _hue);
            Reply(world, gump, button);
            ClearAttempt();
            return true;
        }

        _step++;
        Reply(world, gump, button);
        return true;
    }

    private static bool SelectMaterial(World world, Gump gump, Recipe recipe)
    {
        var labels = ActiveLabels(gump).ToArray();
        var rows = labels.Select(label => (label.Control, Material: ParseMaterial(label.Text)))
            .Where(row => row.Material.HasValue).ToArray();
        var next = labels.FirstOrDefault(label => label.Text.Equals("Next Page", StringComparison.OrdinalIgnoreCase));
        var previous = labels.FirstOrDefault(label => label.Text.Equals("Previous Page", StringComparison.OrdinalIgnoreCase));

        if (!_returning)
        {
            if (_page >= 16)
                return Stop(world, $"Stopped after 16 material pages while selecting stock for {recipe.Name}.");
            foreach (var row in rows)
            {
                var stock = row.Material!.Value;
                if (stock.Amount < recipe.Cost + _reserve)
                    continue;
                int minimum = -1;
                if (_skillId == "tailoring")
                {
                    if (Hides.TryGetValue(stock.Name, out ushort hue))
                        minimum = TailoringTrainer.BetaTunicDifficulty(hue);
                }
                else if (Woods.TryGetValue(stock.Name, out ushort hue))
                {
                    minimum = _skillId == "carpentry" ? PracticeTrainer.BlackStaffRank(_skill, hue, stock.Amount)
                        : hue == 0 ? recipe.Minimum : -1;
                }

                if (minimum < 0 || minimum * 10 > _skill || minimum <= _bestDifficulty)
                    continue;
                _bestDifficulty = minimum;
                _bestPage = _page;
                _hue = (_skillId == "tailoring" ? Hides : Woods)[stock.Name];
            }
            if (next.Control != null)
                return ChangePage(world, gump, next.Control, 1);
            if (_bestDifficulty < 0)
                return Stop(world, $"No eligible material with enough stock for {recipe.Name}.");
            _returning = true;
        }

        if (_page > _bestPage)
            return ChangePage(world, gump, previous.Control, -1);
        var names = _skillId == "tailoring" ? Hides : Woods;
        var choice = rows.FirstOrDefault(row => names.TryGetValue(row.Material!.Value.Name, out ushort hue) &&
                                               hue == _hue && row.Material.Value.Amount >= recipe.Cost + _reserve);
        if (choice.Control == null || FindButton(gump, choice.Control) is not { Replies: true } button)
            return Stop(world, $"Couldn't find the selected material button for {recipe.Name}.");
        _step = Step.Make;
        Reply(world, gump, button.Id);
        return true;
    }

    private static bool ChangePage(World world, Gump gump, Control? label, int direction)
    {
        if (label == null || FindButton(gump, label) is not { } button)
            return Stop(world, "Couldn't locate the beta crafting material page control.");
        _page += direction;
        if (button.Replies)
            Reply(world, gump, button.Id);
        else
        {
            gump.ChangePage(button.ToPage);
            _replyAt = Time.Ticks + 500;
            _deadline = Time.Ticks + 8000;
        }
        return true;
    }

    private static BlacksmithTrainer.BetaButton? FindButton(Gump gump, Control label)
    {
        double scale = ProfileManager.CurrentProfile?.ServerGumpScale ?? 1;
        double x = label.X / scale, y = label.Y / scale;
        return _buttons.Where(button => (button.Page == 0 || button.Page == Math.Max(1, gump.ActivePage)) &&
            button.X < x && x - button.X <= 65 && Math.Abs(button.Y - y) <= 10)
            .OrderBy(button => Math.Abs(button.Y - y) * 65 + x - button.X)
            .Select(button => (BlacksmithTrainer.BetaButton?)button).FirstOrDefault();
    }

    private static void Reply(World world, Gump gump, int button)
    {
        _current = _materials = null;
        _buttons = [];
        _deadline = Time.Ticks + 8000;
        GameActions.ReplyGump(world, gump.LocalSerial, gump.ServerSerial, button, [], []);
        gump.Dispose();
    }

    private static bool Stop(World world, string message)
    {
        PausedSkills.Add(_skillId!);
        ClearAttempt();
        GameActions.Print(world, message, Constants.HUE_WARN);
        return false;
    }

    private static IEnumerable<(Control Control, string Text)> ActiveLabels(Gump gump)
    {
        int page = Math.Max(1, gump.ActivePage);
        return gump.Children.OfType<Control>()
            .Where(control => !control.IsDisposed && (control.Page == 0 || control.Page == page))
            .Select(control => (Control: control, Text: Plain(control switch
            {
                Label label => label.Text,
                HtmlControl html => html.Text,
                _ => ""
            }))).Where(label => !string.IsNullOrEmpty(label.Text));
    }

    private static decimal? ReadBaseRecipeSkill(Gump gump, string recipe)
    {
        var labels = ActiveLabels(gump).ToArray();
        var name = labels.FirstOrDefault(entry => entry.Text.Equals(recipe, StringComparison.OrdinalIgnoreCase));
        if (name.Control == null)
            return null;
        double scale = ProfileManager.CurrentProfile?.ServerGumpScale ?? 1;
        foreach (var entry in labels.Where(entry => entry.Control.X > name.Control.X &&
                     Math.Abs(entry.Control.Y - name.Control.Y) <= 5 * scale).OrderByDescending(entry => entry.Control.X))
        {
            if (decimal.TryParse(entry.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal difficulty))
                return difficulty;
        }
        return null;
    }

    private static string Plain(string? text) => Regex.Replace(System.Net.WebUtility.HtmlDecode(text ?? ""), "<[^>]*>", "").Trim();

    internal static (string Name, int Amount)? ParseMaterial(string text)
    {
        var match = Regex.Match(Plain(text), @"^(.*?)\s*\(([\d,]+)\)$", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups[2].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out int amount))
            return null;
        string name = Regex.Replace(match.Groups[1].Value.Trim(),
            @"(?:^|\s+)(?:logs?|boards?|wood|hides?|leather)$", "", RegexOptions.IgnoreCase);
        if (name.Equals("Silver Leaf", StringComparison.OrdinalIgnoreCase))
            name = "Silverleaf";
        else if (name.Equals("Stormteal", StringComparison.OrdinalIgnoreCase))
            name = "Storm Teal";
        return (name, amount);
    }

    private static int ReadDisplayedCost(string text)
    {
        var match = Regex.Match(Plain(text), @"\b(?:(\d+)[ \t]+(?:logs?|boards?|wood)\b|(?:logs?|boards?|wood)[ \t]*:[ \t]*(\d+))", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, out int cost)
            ? cost : 0;
    }
}
