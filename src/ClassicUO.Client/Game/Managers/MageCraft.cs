#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers.Trainer;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.IO;
using ClassicUO.Network;

namespace ClassicUO.Game.Managers;

internal sealed class MageCraft(World world)
{
    private enum Step { Idle, Ready, Starter, Book, Result }

    private readonly Queue<(MageCraftRecipe Recipe, int Quantity)> _orders = new();
    private readonly Dictionary<uint, int> _inventory = new();
    private readonly HashSet<uint> _queried = new();
    private Step _step;
    private MageCraftRecipe? _recipe;
    private int _remaining, _made, _requested, _failures;
    private uint _tool, _starter, _player;
    private ushort _outputGraphic, _outputHue;
    private long _deadline, _nextAttempt, _nextResultCheck;
    private bool _repliedToMenu, _unexpectedOutput;
    private string? _lastIssue;

    internal bool Running => _step != Step.Idle;
    internal string Status { get; private set; } = "Enter the quantities to craft.";

    internal void Start(IEnumerable<(MageCraftRecipe Recipe, int Quantity)> orders)
    {
        if (Running)
            return;
        if (!world.InGame || world.Player is not { IsDead: false } player)
        {
            Status = "You need a living character in game.";
            return;
        }
        if (TrainerManager.Instance.IsRunning)
        {
            Status = "Stop skill training before starting Mage Craft.";
            return;
        }
        foreach (var order in orders)
            if (order.Quantity > 0)
                _orders.Enqueue(order);
        if (_orders.Count == 0)
        {
            Status = "Enter at least one quantity.";
            return;
        }

        _player = player.Serial;
        _made = _remaining = 0;
        _requested = _orders.Sum(order => order.Quantity);
        _lastIssue = null;
        _nextAttempt = 0;
        _step = Step.Ready;
        Status = "Starting craft queue.";
        world.ServerGumpReceived += OnGump;
    }

    internal void Cancel() => Finish(Running ? $"Stopped after crafting {_made} of {_requested}." : Status);

    internal void Update()
    {
        if (!Running)
            return;
        if (!world.InGame || world.Player is not { IsDead: false } player || player.Serial != _player ||
            TrainerManager.Instance.IsRunning)
        {
            Cancel();
            return;
        }

        if (_step == Step.Ready)
        {
            if (Time.Ticks >= _nextAttempt && !TrainerSkillUser.CursorBusy(world))
                BeginAttempt();
            return;
        }

        if (_step == Step.Result && Time.Ticks >= _nextResultCheck)
        {
            _nextResultCheck = Time.Ticks + 200;
            int produced = CountNewOutput();
            if (_unexpectedOutput)
            {
                Skip("The shard made a different recipe.");
                return;
            }
            if (produced > 0)
            {
                int credited = Math.Min(produced, _remaining);
                _remaining -= credited;
                _made += credited;
                _failures = 0;
                NextAttempt();
                return;
            }
        }
        if (Time.Ticks >= _deadline)
            FailAttempt(_step == Step.Result ? "No matching output was confirmed." : "The target cursor did not arrive.");
    }

    private void BeginAttempt()
    {
        if (_remaining == 0)
        {
            if (!_orders.TryDequeue(out var order))
            {
                Finish($"Crafted {_made} of {_requested}." + (_lastIssue == null ? "" : $" {_lastIssue}"));
                return;
            }
            (_recipe, _remaining) = order;
            _failures = 0;
        }

        MageCraftRecipe recipe = _recipe!;
        var supplies = world.Items.Values.Where(InPack).ToArray();
        bool scroll = recipe.Tool == MageCraftTool.Spellbook;
        if (scroll && (world.Player.Skills?.FirstOrDefault(skill => skill?.Index == 23)?.ValueFixed ?? 0) < recipe.Skill * 10)
        {
            Skip("Requires 60 Inscription.");
            return;
        }
        if (scroll && world.Player.ManaMax > 0 && world.Player.Mana == 0)
        {
            Status = $"Waiting for mana to make {recipe.Name}.";
            _nextAttempt = Time.Ticks + 2000;
            return;
        }

        var tool = recipe.Tool switch
        {
            MageCraftTool.Spellbook => world.Items.Values.FirstOrDefault(item =>
                (item.Graphic is 0x0EFA or 0x0EFB) && (InPack(item) || item.Container == _player) &&
                !ShardSpells.ShardSpellCaster.Instance.Settings.BookSerials.ContainsValue(item.Serial)),
            MageCraftTool.Mortar => supplies.FirstOrDefault(item => item.Graphic == 0x0E9B),
            _ => supplies.FirstOrDefault(item => HasName(item, "Heating Stand")) ??
                world.Items.Values.FirstOrDefault(item => item.OnGround && item.Distance <= 2 && HasName(item, "Heating Stand"))
        };
        if (tool == null)
        {
            Skip($"Missing {ToolName(recipe.Tool)}.");
            return;
        }
        var starter = supplies.FirstOrDefault(item => recipe.StarterGraphic != 0
            ? item.Graphic == recipe.StarterGraphic : HasName(item, recipe.Starter));
        if (starter == null || (!scroll && recipe.Tool == MageCraftTool.Mortar && !supplies.Any(item => item.Graphic == 0x0F0E)))
        {
            Skip($"Missing supplies ({recipe.Materials}" + (recipe.Tool == MageCraftTool.Mortar ? " and an empty bottle)." : ")."));
            return;
        }

        _tool = tool.Serial;
        _starter = starter.Serial;
        _outputGraphic = scroll ? (ushort)0x1F4C : (ushort)0; // Recall scroll.
        _outputHue = 0;
        _repliedToMenu = _unexpectedOutput = false;
        _inventory.Clear();
        _queried.Clear();
        foreach (var item in supplies)
            _inventory[item.Serial] = Math.Max(1, (int)item.Amount);
        _step = Step.Starter;
        _deadline = Time.Ticks + 3500;
        Status = $"Crafting {recipe.Name} · {_remaining} remaining · {_made}/{_requested} total.";
        if (scroll)
            GameActions.UseSkill(23);
        else
            GameActions.DoubleClick(world, _tool, ignoreQueue: true);
    }

    internal bool TryCursor(CursorTarget cursor, TargetType type)
    {
        if (_step is not (Step.Starter or Step.Book) || cursor != CursorTarget.Object ||
            type != TargetType.Neutral || Time.Ticks >= _deadline)
            return false;

        bool first = _step == Step.Starter;
        uint target = first ? _starter : _tool;
        if (world.Items.Get(target) is not { } item || !(InPack(item) || (!first && item.Container == _player)))
        {
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            Skip("A required item is no longer carried.");
            return true;
        }

        if (first && _recipe!.Tool == MageCraftTool.Spellbook)
        {
            _step = Step.Book;
            _deadline = Time.Ticks + 3500;
        }
        else
            AwaitResult();
        world.TargetManager.Target(target);
        return true;
    }

    internal bool TryMenu(uint serial, ushort id, string title, int count, StackDataReader entries)
    {
        if (!CanReply || (serial != _tool && serial != _starter &&
            !title.Contains("what would you like to make", StringComparison.OrdinalIgnoreCase)))
            return false;
        bool gray = false;
        for (int index = 1; index <= count; index++)
        {
            ushort graphic = entries.ReadUInt16BE(), hue = entries.ReadUInt16BE();
            if (index == 1)
                gray = graphic == 0;
            if (!_recipe!.Matches(entries.ReadASCII(entries.ReadUInt8())))
                continue;
            if (!gray && graphic != 0)
                (_outputGraphic, _outputHue) = (graphic, hue);
            _repliedToMenu = true;
            AwaitResult();
            if (gray)
                AsyncNetClient.Socket.Send_GrayMenuResponse(serial, id, (ushort)index);
            else
                AsyncNetClient.Socket.Send_MenuResponse(serial, id, (ushort)index, graphic, hue);
            return true;
        }
        return false;
    }

    private bool CanReply => _step == Step.Result && !_repliedToMenu && Time.Ticks < _deadline;

    private void OnGump(Gump gump, string[] text)
    {
        if (!CanReply || gump.World != world || !gump.IsFromServer)
            return;
        var recipe = _recipe!;
        bool owned = gump.LocalSerial == _tool || gump.LocalSerial == _starter || gump.LocalSerial == _player;
        if (!owned && (recipe.Tool == MageCraftTool.Spellbook || !text.Any(line =>
            line != null && (line.Contains("alchemy", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("potion", StringComparison.OrdinalIgnoreCase)))))
            return;

        var buttons = gump.FindControls<Button>().Where(button => button.ButtonAction == ButtonAction.Activate).ToArray();
        if (InscriptionTrainer.FindLabeledButton(gump, buttons, recipe.Matches) is not int id)
            return;
        _repliedToMenu = true;
        AwaitResult();
        gump.OnButtonClick(id);
    }

    private int CountNewOutput()
    {
        int produced = 0;
        foreach (var item in world.Items.Values)
        {
            int added = Math.Max(1, (int)item.Amount) - _inventory.GetValueOrDefault(item.Serial);
            if (added <= 0 || !InPack(item))
                continue;
            if ((_outputGraphic != 0 && item.Graphic == _outputGraphic && item.Hue == _outputHue) ||
                HasRecipeName(item, _recipe!))
                produced += added;
            else if (item.Graphic is >= 0x0F04 and <= 0x0F0D or 0x0EFC)
            {
                if (MageCraftRecipes.All.Any(recipe => recipe.Tool != MageCraftTool.Spellbook && HasRecipeName(item, recipe)))
                    _unexpectedOutput = true;
                else if (_queried.Add(item.Serial))
                {
                    if (world.ClientFeatures.TooltipsEnabled)
                        world.OPL.Contains(item.Serial);
                    else
                        ForcedTooltipManager.RequestName(world, item.Serial);
                }
            }
        }
        return produced;
    }

    private bool InPack(Item item) => !item.IsDestroyed && world.Player.Backpack is { } pack &&
        item.BackpackOrRootContainer == pack.Serial;

    private static bool HasName(Item item, string name)
    {
        string key = MageCraftRecipe.Normalize(name);
        return key.Length > 0 && (MageCraftRecipe.Normalize(item.Name) == key ||
            MageCraftRecipe.Normalize(item.OPLName) == key || MageCraftRecipe.Normalize(item.CustomName) == key ||
            MageCraftRecipe.Normalize(Utility.StringHelper.GetPluralAdjustedString(item.ItemData.Name, false)) == key);
    }

    private bool HasRecipeName(Item item, MageCraftRecipe recipe) =>
        recipe.Matches(item.Name) || recipe.Matches(item.OPLName) || recipe.Matches(item.CustomName) ||
        (world.OPL.TryGetNameAndData(item.Serial, out string name, out string data) &&
         (recipe.Matches(name) || (!string.IsNullOrEmpty(data) && data.Split('\n').Any(recipe.Matches))));

    private void AwaitResult()
    {
        _step = Step.Result;
        _nextResultCheck = 0;
        _deadline = Time.Ticks + 12000;
    }

    private void FailAttempt(string reason)
    {
        if (++_failures >= 3)
            Skip(reason);
        else
        {
            Status = $"{_recipe!.Name} · {reason} Retrying.";
            NextAttempt();
        }
    }

    private void Skip(string reason)
    {
        _lastIssue = $"{_recipe!.Name}: {reason}";
        GameActions.Print(world, _lastIssue, Constants.HUE_WARN);
        _remaining = 0;
        NextAttempt();
    }

    private void NextAttempt()
    {
        _step = Step.Ready;
        _nextAttempt = Time.Ticks + 1000;
    }

    private void Finish(string status)
    {
        world.ServerGumpReceived -= OnGump;
        _step = Step.Idle;
        _recipe = null;
        _orders.Clear();
        _inventory.Clear();
        _queried.Clear();
        Status = status;
    }

    internal static string ToolName(MageCraftTool tool) => tool switch
    {
        MageCraftTool.Spellbook => "Magery spellbook",
        MageCraftTool.Mortar => "Mortar and pestle",
        _ => "Heating stand"
    };
}
