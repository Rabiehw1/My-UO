#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers.ShardSpells;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers.Trainer;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.IO;
using ClassicUO.Network;

namespace ClassicUO.Game.Managers;

internal sealed class MageCraft(World world)
{
    private enum Step { Idle, Ready, Starter, Book, Circle, BetaOpen, BetaRecipe, BetaMake, Result }

    private readonly Queue<(MageCraftRecipe Recipe, int Quantity)> _orders = new();
    private readonly Stack<(MageCraftRecipe Recipe, int Quantity)> _suspendedOrders = new();
    private readonly Dictionary<uint, int> _inventory = new();
    private readonly HashSet<uint> _queried = new();
    private readonly HashSet<uint> _scannedContainers = new();
    private uint _openingContainer;
    private bool _hideSupplyBagWindow;
    private bool _closeToOmegaCrate;
    private bool _training, _trainingToolUsed;
    private uint _trainingMortar, _nextTrainingUse;
    private long _openDeadline;
    private Gump? _pendingMenu;
    private int _pendingButton;
    private bool _pendingPage;
    private const int RecallSpellId = 32;
    private const int RecallCircleIndex = (RecallSpellId - 1) / 8;
    private Step _step;
    private MageCraftRecipe? _recipe;
    private int _remaining, _made, _requested, _failures;
    private uint _tool, _starter, _player;
    private MageCraftRecipe[] _starterRecipes = [];
    private long _useStarterAt;
    private ushort _outputGraphic, _outputHue;
    private long _deadline, _nextAttempt, _nextResultCheck;
    private bool _recoveringScrollMana;
    private long _meditatingUntil;
    private static readonly TrainerBusyRule MeditationMessages = TrainerCatalog.Find("meditation")!.Busy!;
    private bool _repliedToMenu, _confirmedMenu, _unexpectedOutput, _liveOmega;
    private bool IsLiveRefreshElixir => _liveOmega && _recipe?.Name == MageCraftRecipes.GrandMageRefreshElixir;
    private bool _betaOmega;
    private bool BetaPotion => _betaOmega && _recipe is { Tool: MageCraftTool.Mortar or MageCraftTool.HeatingStand }
        && !_legacyBetaTools.Contains(_recipe.Tool);
    private readonly HashSet<MageCraftTool> _legacyBetaTools = new();
    private Step _betaNextStep;
    private long _betaReplyAt;
    private bool _betaLoopFinished;
    private int _betaJournalMade;
    private readonly HashSet<string> _betaCategories = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastIssue;

    internal bool IsLiveShard => MageCraftMenu.IsOmegaLive(world.ServerName, ProfileManager.CurrentProfile?.ServerName,
        Settings.GlobalSettings.LastServerName, Settings.GlobalSettings.IP);

    internal bool Running => _step != Step.Idle;
    internal bool RunningForTraining => Running && _training;
    internal string Status { get; private set; } = "Enter the quantities to craft.";

    private bool ToolInReach(Item item, MageCraftTool tool) => !item.IsDestroyed &&
        (InPack(item) || (tool == MageCraftTool.Spellbook && item.Container == world.Player?.Serial) ||
         ((tool == MageCraftTool.HeatingStand || (_liveOmega && tool == MageCraftTool.Mortar)) &&
          item.OnGround && item.Distance <= 2));

    internal bool Start(IEnumerable<(MageCraftRecipe Recipe, int Quantity)> orders, bool closeToOmegaCrate) =>
        StartQueue(orders, closeToOmegaCrate, training: false, mortar: 0);

    internal bool StartTraining(IEnumerable<MageCraftRecipe> recipes, uint mortar) =>
        StartQueue(recipes.Select(recipe => (recipe, 1)), closeToOmegaCrate: false, training: true, mortar);

    private bool StartQueue(IEnumerable<(MageCraftRecipe Recipe, int Quantity)> orders, bool closeToOmegaCrate, bool training, uint mortar)
    {
        if (Running || (training && !TrainerManager.Instance.IsTrainingAlchemy))
            return false;
        if (!world.InGame || world.Player is not { IsDead: false } player)
        {
            Status = "You need a living character in game.";
            return false;
        }
        if (!training && TrainerManager.Instance.IsRunning)
        {
            Status = "Stop skill training before starting Mage Craft.";
            return false;
        }
        foreach (var order in orders)
            if (order.Quantity > 0)
                _orders.Enqueue(order);
        if (_orders.Count == 0)
        {
            Status = "Enter at least one quantity.";
            return false;
        }

        _player = player.Serial;
        _training = training;
        _trainingToolUsed = false;
        _trainingMortar = mortar;
        _nextTrainingUse = 0;
        _closeToOmegaCrate = closeToOmegaCrate;
        _betaOmega = BlacksmithTrainer.UsesBetaGump(world);
        _legacyBetaTools.Clear();
        _liveOmega = !_betaOmega && IsLiveShard;
        _made = _remaining = 0;
        _requested = training ? 1 : _orders.Sum(order => order.Quantity);
        _lastIssue = null;
        _scannedContainers.Clear();
        _openingContainer = 0;
        _nextAttempt = 0;
        _recoveringScrollMana = false;
        _meditatingUntil = 0;
        _step = Step.Ready;
        Status = "Starting craft queue.";
        world.ServerGumpReceived += OnGump;
        EventSink.RawMessageReceived += ObserveMessage;
        return true;
    }

    internal void Cancel() => Finish(Running ? $"Stopped after crafting {_made} of {_requested}." : Status);

    internal void CancelTraining()
    {
        if (RunningForTraining)
            Finish("Alchemy training stopped.", cancelled: true);
    }

    internal void Update()
    {
        if (!Running)
            return;
        if (_training && !TrainerManager.Instance.IsTrainingAlchemy)
        {
            CancelTraining();
            return;
        }
        if (!world.InGame || world.Player is not { IsDead: false } player || player.Serial != _player ||
            (!_training && TrainerManager.Instance.IsRunning))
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

        if (_pendingMenu is { } gump)
        {
            if (BetaPotion && Time.Ticks < _betaReplyAt)
                return;

            _pendingMenu = null;
            if (_pendingButton == 0)
            {
                Skip("The shard no longer offers this potion in the crafting menu.", tryNextRecipe: true);
                if (!gump.IsDisposed)
                    gump.OnButtonClick(0);
                return;
            }
            if (!gump.IsDisposed)
            {
                if (_step is Step.BetaOpen or Step.BetaRecipe or Step.BetaMake)
                {
                    _step = _betaNextStep;
                    if (_step == Step.Result)
                    {
                        _repliedToMenu = true;
                        AwaitResult();
                        _betaLoopFinished = false;
                        _betaJournalMade = 0;
                        _deadline = Time.Ticks + 30000;
                        RecordTrainingUse();
                    }
                    else
                        _deadline = Time.Ticks + 5000;
                    gump.OnButtonClick(_pendingButton);
                    return;
                }
                if (_step == Step.Circle)
                {
                    AwaitSpellChoice();
                    if (_pendingPage)
                    {
                        gump.ChangePage(_pendingButton);
                        OnGump(gump, []);
                    }
                    else
                        gump.OnButtonClick(_pendingButton);
                    return;
                }
                _confirmedMenu = _repliedToMenu;
                _repliedToMenu = true;
                AwaitResult();
                RecordTrainingUse();
                gump.OnButtonClick(_pendingButton);
                return;
            }
        }

        if (_step == Step.Result && BetaPotion && !_betaLoopFinished)
        {
            if (Time.Ticks >= _deadline)
                Finish($"Stopped after crafting {_made} of {_requested}. The beta shard did not confirm that the alchemy loop finished.");
            return;
        }

        if (_step == Step.Result && (_recipe!.Tool != MageCraftTool.Spellbook || _repliedToMenu) && Time.Ticks >= _nextResultCheck)
        {
            _nextResultCheck = Time.Ticks + 200;
            int produced = CountNewOutput();
            if (BetaPotion)
                produced = Math.Max(produced, _betaJournalMade);
            if (_unexpectedOutput && (!BetaPotion || _betaJournalMade == 0))
            {
                Skip("The shard made a different recipe.");
                return;
            }
            if (produced > 0)
            {
                int credited = Math.Min(produced, _remaining);
                _remaining -= credited;
                if (_suspendedOrders.Count == 0)
                {
                    _made += credited;
                    if (_training)
                        _orders.Clear();
                }
                _failures = 0;
                NextAttempt();
                return;
            }
        }
        if (CanReply && _useStarterAt != 0 && Time.Ticks >= _useStarterAt &&
            !TrainerSkillUser.CursorBusy(world) && world.Items.Get(_starter) is { } starter && InPack(starter))
        {
            // Some Live shared ingredients open the choice menu when used after targeting.
            _useStarterAt = 0;
            GameActions.DoubleClick(world, _starter, ignoreQueue: true);
        }

        if (Time.Ticks >= _deadline)
            FailAttempt(_step switch
            {
                Step.Circle => "The inscription menu did not offer the fourth circle.",
                Step.Result when _recipe!.Tool == MageCraftTool.Spellbook && !_repliedToMenu => "The inscription menu did not offer Recall.",
                Step.Result => "No matching output was confirmed.",
                Step.BetaOpen => "The beta alchemy menu did not offer Make a potion.",
                Step.BetaRecipe => "The beta alchemy menu did not show the recipe.",
                Step.BetaMake => "The beta alchemy menu did not offer Make Now or Make New.",
                _ => "The target cursor did not arrive."
            });
    }

    private void BeginAttempt()
    {
        if (_remaining == 0)
        {
            if (!_suspendedOrders.TryPop(out var order) && !_orders.TryDequeue(out order))
            {
                Finish($"Crafted {_made} of {_requested}." + (_lastIssue == null ? "" : $" {_lastIssue}"));
                return;
            }
            (_recipe, _remaining) = order;
            _failures = 0;
        }

        MageCraftRecipe recipe = _recipe!;
        bool scroll = recipe.Tool == MageCraftTool.Spellbook;
        if (scroll && (world.Player.Skills?.FirstOrDefault(skill => skill?.Index == 23)?.ValueFixed ?? 0) < recipe.Skill * 10)
        {
            Skip("Requires 60 Inscription.");
            return;
        }
        uint bookSerial = scroll ? ShardSpellCaster.Instance.MageryBookSerial : 0;
        if (scroll && bookSerial == 0)
        {
            Skip("Set your Magery spellbook in the Spell Books tab.");
            return;
        }

        var supplies = BackpackItems(world.Player?.Backpack).ToArray();
        var tool = scroll ? world.Items.Get(bookSerial) : FindPotionTool(recipe.Tool);
        if (BetaPotion)
        {
            BeginBetaPotion(recipe, tool, supplies);
            return;
        }
        string starterName = MageCraftRecipes.StarterFor(recipe, _liveOmega);
        var dependencies = MageCraftRecipes.PotionIngredients(recipe);
        var starterRecipe = dependencies.FirstOrDefault(ingredient => ingredient.Recipe.Matches(starterName)).Recipe;
        var starter = supplies.Where(item => recipe.StarterGraphic != 0
                ? scroll || (_liveOmega && recipe.Tool == MageCraftTool.Mortar)
                    ? MatchesItemType(item, recipe.StarterGraphic, 0)
                    : item.OriginalGraphic == recipe.StarterGraphic
                : starterRecipe != null ? HasPotionIngredient(item, starterRecipe) : HasName(item, starterName))
            .Where(item => !_training || item.Amount >= recipe.StarterAmount)
            .OrderByDescending(item => item.Amount).FirstOrDefault();
        if (scroll && (tool == null || !ShardSpellCaster.Instance.IsMageryBook(tool) || !ToolInReach(tool, recipe.Tool)))
        {
            Skip("The Magery spellbook set in Spell Books must be carried.");
            return;
        }
        bool skipIngredientChecks = _closeToOmegaCrate && !scroll;
        bool hasBottle = skipIngredientChecks || recipe.Tool != MageCraftTool.Mortar || supplies.Any(item => _liveOmega
            ? MatchesItemType(item, 0x0F0E, 0) : item.OriginalGraphic == 0x0F0E);
        string? missingIngredient = !skipIngredientChecks && (_liveOmega || _training) && recipe.Tool == MageCraftTool.HeatingStand
            ? MissingLiveIngredient(recipe, supplies, dependencies) : null;
        foreach (var ingredient in dependencies)
        {
            // Rebirth still needs an Elixir in hand for the shard's target cursor.
            if (skipIngredientChecks && (recipe.Name != "Rebirth" || starter != null || ingredient.Recipe != starterRecipe))
                continue;

            int available = supplies.Where(item => HasPotionIngredient(item, ingredient.Recipe))
                .Sum(item => Math.Max(1, (int)item.Amount));
            int needed = (skipIngredientChecks ? 1 : ingredient.Quantity) - available;
            if (needed <= 0)
                continue;

            if (LookInUnopenedBags(supplies, scroll))
                return;
            if (tool == null || missingIngredient != null || (starter == null && starterRecipe == null))
                break;
            if (_training && !AlchemyTrainer.CanAttempt(ingredient.Recipe, AlchemyTrainer.GetSkill(world)?.ValueFixed ?? 0))
            {
                Skip($"Keep {ingredient.Recipe.Name} in your backpack to use for this recipe.");
                return;
            }
            if (_suspendedOrders.Any(order => order.Recipe == ingredient.Recipe) || ingredient.Recipe == recipe)
            {
                Skip($"Circular potion recipe involving {ingredient.Recipe.Name}.");
                return;
            }

            _suspendedOrders.Push((recipe, _remaining));
            _recipe = ingredient.Recipe;
            _remaining = needed;
            _failures = 0;
            Status = $"Making {needed} {ingredient.Recipe.Name} for {recipe.Name}.";
            NextAttempt();
            return;
        }

        if (tool == null || starter == null || !hasBottle || missingIngredient != null)
        {
            if (LookInUnopenedBags(supplies, scroll))
                return;
            Skip(tool == null ? $"Could not find {ToolName(recipe.Tool)}."
                : missingIngredient != null ? $"Missing {missingIngredient}."
                : starter == null ? scroll ? "Blank scrolls not found." : $"Keep {starterName} in your backpack to target."
                : "Empty bottles not found.");
            return;
        }

        if (scroll && RecoverScrollMana())
            return;

        if (_training && Time.Ticks < _nextTrainingUse)
        {
            _nextAttempt = _nextTrainingUse;
            return;
        }

        _openingContainer = 0;
        _tool = tool.Serial;
        _starter = starter.Serial;
        _starterRecipes = recipe.Tool == MageCraftTool.HeatingStand
            ? MageCraftRecipes.HeatingRecipesUsing(starterName) : [];
        _useStarterAt = 0;
        // Live produces the elixir directly after the Amethyst target.
        (_outputGraphic, _outputHue) = IsLiveRefreshElixir
            ? ((ushort)0x0EFC, (ushort)0x0486)
            : (scroll ? (ushort)0x1F4C : (ushort)0, (ushort)0);
        _repliedToMenu = _confirmedMenu = _unexpectedOutput = false;
        _inventory.Clear();
        _queried.Clear();
        foreach (var item in supplies)
            _inventory[item.Serial] = Math.Max(1, (int)item.Amount);
        _step = Step.Starter;
        _deadline = Time.Ticks + 3500;
        Status = $"Crafting {recipe.Name} · {_remaining} remaining · {_made}/{_requested} total.";
        if (_training && !_trainingToolUsed)
        {
            _trainingToolUsed = true;
            _lastIssue = null;
        }
        if (scroll)
            GameActions.UseSkill(23);
        else
            GameActions.DoubleClick(world, _tool, ignoreQueue: true);
    }

    private void BeginBetaPotion(MageCraftRecipe recipe, Item? tool, Item[] supplies)
    {
        if (tool == null)
        {
            if (!LookInUnopenedBags(supplies, scroll: false))
                Skip($"Could not find {ToolName(recipe.Tool)}.");
            return;
        }

        if (_training && Time.Ticks < _nextTrainingUse)
        {
            _nextAttempt = _nextTrainingUse;
            return;
        }

        _tool = tool.Serial;
        _starter = 0;
        _starterRecipes = [];
        _useStarterAt = 0;
        (_outputGraphic, _outputHue) = (0, 0);
        _repliedToMenu = _confirmedMenu = _unexpectedOutput = false;
        _betaCategories.Clear();
        _inventory.Clear();
        _queried.Clear();
        foreach (Item item in supplies)
            _inventory[item.Serial] = Math.Max(1, (int)item.Amount);

        _step = Step.BetaOpen;
        _deadline = Time.Ticks + 5000;
        Status = $"Selecting {recipe.Name} in the beta alchemy menu.";
        if (_training && !_trainingToolUsed)
        {
            _trainingToolUsed = true;
            _lastIssue = null;
        }
        GameActions.DoubleClick(world, _tool, ignoreQueue: true);
    }

    private void RecordTrainingUse()
    {
        if (_training && TrainerManager.Instance.IsTrainingAlchemy)
            _nextTrainingUse = TrainerManager.Instance.SkillSent();
    }

    private Item? FindPotionTool(MageCraftTool tool)
    {
        bool Matches(Item item) => ToolInReach(item, tool) && (tool switch
        {
            MageCraftTool.Mortar => _liveOmega
                ? MatchesItemType(item, 0x0E9B, 0)
                : item.OriginalGraphic == 0x0E9B || HasName(item, "Mortar and Pestle"),
            _ => HasName(item, "Heating Stand")
        });

        if (_training && tool == MageCraftTool.Mortar && world.Items.Get(_trainingMortar) is { } picked && Matches(picked))
            return picked;

        return world.Items.Values.FirstOrDefault(Matches);
    }

    private bool RecoverScrollMana()
    {
        var player = world.Player;
        bool meditating = player.IsBuffIconExists(BuffIconType.ActiveMeditation) || Time.Ticks < _meditatingUntil;
        _recoveringScrollMana = player.Mana < player.ManaMax &&
            InscriptionTrainer.NeedsRecovery(_recoveringScrollMana, player.Mana, player.ManaMax, meditating);
        if (!_recoveringScrollMana)
        {
            _meditatingUntil = 0;
            return false;
        }

        Status = $"Recovering mana for {_recipe!.Name} · {player.Mana}/{player.ManaMax}.";
        _nextAttempt = Time.Ticks + (meditating ? 500 : 3000);
        if (!meditating)
            GameActions.UseSkill(46); // Meditation

        return true;
    }

    private void ObserveMessage(object? sender, MessageEventArgs message)
    {
        if (message.TextType != TextType.SYSTEM)
            return;

        if (BetaPotion && _step == Step.Result)
        {
            if (MageCraftMenu.IsBetaPotionMade(_recipe!, message.Text))
                _betaJournalMade++;
            else if (!_betaLoopFinished && MageCraftMenu.IsBetaLoopFinished(message.Text))
            {
                _betaLoopFinished = true;
                _deadline = Time.Ticks + 2500;
            }
            return;
        }

        if (_recipe?.Tool != MageCraftTool.Spellbook)
            return;

        if (message.Text.Contains(MeditationMessages.Start, StringComparison.OrdinalIgnoreCase))
            _meditatingUntil = Time.Ticks + 5 * 60 * 1000;
        else if (MeditationMessages.Ends.Any(end => message.Text.Contains(end, StringComparison.OrdinalIgnoreCase)))
            _meditatingUntil = 0;
    }

    private bool HasPotionIngredient(Item item, MageCraftRecipe recipe) =>
        HasName(item, recipe.Name) || HasRecipeName(item, recipe);

    private string? MissingLiveIngredient(MageCraftRecipe recipe, Item[] supplies,
        (MageCraftRecipe Recipe, int Quantity)[] dependencies)
    {
        foreach (string material in recipe.Materials.Split(',', StringSplitOptions.TrimEntries))
        {
            // The nominal counts vary with mage specialization. Check that every ingredient
            // is present and let the shard enforce the character's actual reagent cost.
            string name = material[(material.IndexOf(' ') + 1)..];
            if (dependencies.Any(ingredient => ingredient.Recipe.Matches(name)))
                continue;
            ushort graphic = name switch
            {
                "Ginseng" => 0x0F85,
                "Nightshade" => 0x0F88,
                _ => 0
            };
            if (!supplies.Any(item => graphic != 0 ? MatchesItemType(item, graphic, 0) : HasLiveIngredientName(item, name)))
                return name;
        }
        return null;
    }

    private bool HasLiveIngredientName(Item item, string name)
    {
        if (HasName(item, name))
            return true;
        string singular = name switch
        {
            "Pumices" => "Pumice",
            "Bat Wings" => "Bat Wing",
            "Demon Bones" => "Demon Bone",
            "Troll Hides" => "Troll Hide",
            "Bones" => "Bone",
            "Vials of Blood" => "Vial of Blood",
            _ => ""
        };
        return singular.Length > 0 && HasName(item, singular);
    }

    internal bool HideSupplyBagWindow(uint serial)
    {
        if (!Running || !_hideSupplyBagWindow || _openingContainer != serial || Time.Ticks >= _openDeadline)
            return false;

        _hideSupplyBagWindow = false;
        return true;
    }

    private bool LookInUnopenedBags(Item[] supplies, bool scroll)
    {
        if (_openingContainer != 0)
        {
            if (world.Items.Get(_openingContainer) is { Opened: true })
            {
                _openingContainer = 0;
                // The contents can arrive after the open-container packet.
                _nextAttempt = Time.Ticks + 250;
                return true;
            }
            if (Time.Ticks < _openDeadline)
                return true;
            _openingContainer = 0;
        }

        var bag = new[] { world.Player.Backpack }.Concat(supplies)
            .FirstOrDefault(item => item is { IsDestroyed: false, Opened: false } &&
                (item == world.Player.Backpack || (_liveOmega ? IsLiveSupplyBag(item) : item.ItemData.IsContainer && (!scroll || !IsBook(item)))) &&
                !item.IsCorpse && _scannedContainers.Add(item.Serial));
        if (bag == null)
            return false;

        _openingContainer = bag.Serial;
        _hideSupplyBagWindow = true;
        _openDeadline = Time.Ticks + 2500;
        _nextAttempt = Time.Ticks + 250;
        Status = "Checking your backpack and nested bags.";
        GameActions.DoubleClick(world, bag.Serial, ignoreQueue: true);
        return true;
    }

    // Live also flags books as containers. Only open actual supply bags while searching there.
    private bool IsLiveSupplyBag(Item item) => !IsBook(item) &&
        (item.OriginalGraphic is 0x0E75 or 0x0E76 or 0x0E79 or 0x09B0 ||
         (item.ItemData.IsContainer && (HasName(item, "Backpack") || HasName(item, "Bag") ||
             HasName(item, "Pouch") || HasName(item, "Reagent Bag"))));

    private static bool IsBook(Item item) =>
        item.OriginalGraphic is 0x0EFA or 0x0EFB or 0x0FBD or 0x0FBE or 0x0FEF or 0x0FF0 or 0x0FF1 or 0x0FF2 ||
        IsBookName(item.Name) || IsBookName(item.OPLName) || IsBookName(item.ItemData.Name);

    private static bool IsBookName(string? name) =>
        name?.Contains("book", StringComparison.OrdinalIgnoreCase) == true;

    private static bool MatchesRecallCircle(string label)
    {
        string name = MageCraftRecipe.Normalize(label);
        int circle = RecallCircleIndex + 1;
        return name == MageCraftRecipe.Normalize(SpellsMagery.CircleNames[RecallCircleIndex]) ||
            name == $"{circle} circle" || name == $"{circle}th circle" || name == $"{circle} level" || name == circle.ToString();
    }

    private bool MatchesMenuChoice(string label)
    {
        if (_recipe!.Tool == MageCraftTool.Spellbook)
            return MageCraftRecipe.Normalize(label) == MageCraftRecipe.Normalize(SpellsMagery.GetSpell(RecallSpellId).Name)
                || MageCraftMenu.MatchesChoice(_recipe, label);

        return _liveOmega ? MageCraftMenu.MatchesLiveChoice(_recipe, label) : MageCraftMenu.MatchesChoice(_recipe, label);
    }

    private void AwaitSpellChoice()
    {
        AwaitResult();
        _deadline = Time.Ticks + 5000;
    }

    internal bool TryCursor(CursorTarget cursor, TargetType type)
    {
        if (cursor != CursorTarget.Object || type != TargetType.Neutral || Time.Ticks >= _deadline)
            return false;

        if (_step == Step.BetaOpen && _pendingMenu == null)
        {
            _legacyBetaTools.Add(_recipe!.Tool);
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            NextAttempt();
            return true;
        }

        if (_step is not (Step.Starter or Step.Book))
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
        else if (_recipe!.Tool == MageCraftTool.Spellbook)
        {
            _step = Step.Circle;
            _deadline = Time.Ticks + 5000;
        }
        else
        {
            AwaitResult();
            if (_liveOmega && _starterRecipes.Length > 1)
                _useStarterAt = Time.Ticks + 2500;
        }
        RecordTrainingUse();
        world.TargetManager.Target(target);
        return true;
    }

    internal bool TryMenu(uint serial, ushort id, string title, int count, StackDataReader entries)
    {
        if (_step == Step.BetaOpen && Time.Ticks < _deadline && _pendingMenu == null &&
            title.Trim().Equals("What would you like to do?", StringComparison.OrdinalIgnoreCase))
        {
            (int Index, ushort Graphic, ushort Hue) choice = default;
            bool betaAmbiguous = false;
            for (int index = 1; index <= count; index++)
            {
                ushort graphic = entries.ReadUInt16BE(), hue = entries.ReadUInt16BE();
                string label = entries.ReadASCII(entries.ReadUInt8());
                if (MageCraftMenu.IsRecordedBetaPotionAction(index, graphic, hue))
                {
                    choice = (index, graphic, hue);
                    break;
                }
                if (!MageCraftMenu.IsBetaMakePotion(label, graphic, count))
                    continue;
                betaAmbiguous |= choice.Index != 0;
                choice = (index, graphic, hue);
            }
            if (choice.Index == 0 || betaAmbiguous)
                return false;

            _step = Step.BetaRecipe;
            _deadline = Time.Ticks + 5000;
            AsyncNetClient.Socket.Send_MenuResponse(serial, id, (ushort)choice.Index, choice.Graphic, choice.Hue);
            return true;
        }

        bool circle = _step == Step.Circle && _pendingMenu == null && Time.Ticks < _deadline;
        if (!circle && !CanReply)
            return false;
        bool expectedMenu = serial == _tool || serial == _starter || serial == _player ||
            (_recipe!.Tool != MageCraftTool.Spellbook && MageCraftMenu.IsCraftPrompt(title));
        bool inscription = _recipe!.Tool == MageCraftTool.Spellbook;
        bool liveMortar = _liveOmega && _recipe.Tool == MageCraftTool.Mortar;
        bool sharedMenu = _starterRecipes.Length > 1;
        if (!expectedMenu && !liveMortar && !inscription && !sharedMenu)
            return false;

        var relatedChoices = sharedMenu ? new HashSet<MageCraftRecipe>() : null;
        bool makeWhat = MageCraftMenu.IsMakeWhatPrompt(title);
        int selected = 0, typeMatches = 0;
        ushort selectedGraphic = 0, selectedHue = 0;
        (int Index, ushort Graphic, ushort Hue) typeMatch = default;
        bool gray = false, ambiguous = false;
        for (int index = 1; index <= count; index++)
        {
            ushort graphic = entries.ReadUInt16BE(), hue = entries.ReadUInt16BE();
            string label = entries.ReadASCII(entries.ReadUInt8());
            if (index == 1)
                gray = graphic == 0;

            if (inscription && !gray && MageCraftMenu.IsRecordedRecallChoice(circle, index, graphic, hue))
            {
                (selected, selectedGraphic, selectedHue) = (index, graphic, hue);
                ambiguous = false;
                break;
            }

            bool matchingType = liveMortar && MageCraftMenu.IsRecordedPoisonType(_recipe!, graphic, hue);
            if (matchingType)
            {
                typeMatches++;
                if (MageCraftRecipe.Normalize(label).Length == 0)
                    typeMatch = (index, graphic, hue);
            }

            if (relatedChoices != null)
                foreach (MageCraftRecipe related in _starterRecipes)
                    if (MageCraftMenu.MatchesChoice(related, label))
                        relatedChoices.Add(related);

            if (!(expectedMenu || matchingType || sharedMenu) || !(circle ? MatchesRecallCircle(label) : MatchesMenuChoice(label)))
                continue;
            ambiguous |= selected != 0;
            (selected, selectedGraphic, selectedHue) = (index, graphic, hue);
        }
        bool confirmedSharedMenu = relatedChoices != null &&
            MageCraftMenu.ConfirmsSharedMenu(expectedMenu, makeWhat, relatedChoices.Count);
        if (ambiguous || (!expectedMenu && sharedMenu && !confirmedSharedMenu))
            return false;
        if (selected == 0 && typeMatches == 1 && !gray)
            (selected, selectedGraphic, selectedHue) = typeMatch;
        if (selected == 0)
        {
            if (confirmedSharedMenu)
            {
                Skip("The shard no longer offers this potion in the crafting menu.", tryNextRecipe: true);
                if (gray)
                    AsyncNetClient.Socket.Send_GrayMenuResponse(serial, id, 0);
                else
                    AsyncNetClient.Socket.Send_MenuResponse(serial, id, 0, 0, 0);
                return true;
            }

            if (expectedMenu)
                Status = circle ? "Menu did not offer an unambiguous Fourth Circle choice."
                    : $"Menu did not offer an unambiguous {_recipe!.Name} choice.";
            return false;
        }

        if (circle)
            AwaitSpellChoice();
        else
        {
            if (_recipe!.Tool != MageCraftTool.Spellbook && !sharedMenu && !gray && selectedGraphic != 0)
                (_outputGraphic, _outputHue) = (selectedGraphic, selectedHue);
            _repliedToMenu = true;
            AwaitResult();
        }
        RecordTrainingUse();
        if (gray)
            AsyncNetClient.Socket.Send_GrayMenuResponse(serial, id, (ushort)selected);
        else
            AsyncNetClient.Socket.Send_MenuResponse(serial, id, (ushort)selected, selectedGraphic, selectedHue);
        return true;
    }

    private bool CanReply => !IsLiveRefreshElixir && _step == Step.Result && !_repliedToMenu && _pendingMenu == null && Time.Ticks < _deadline;

    private void OnGump(Gump gump, string[] text)
    {
        if (BetaPotion)
        {
            if (_pendingMenu == null && Time.Ticks < _deadline && gump.World == world && gump.IsFromServer)
                OnBetaGump(gump, text);
            return;
        }

        if (IsLiveRefreshElixir || _step is not (Step.Circle or Step.Result) || _pendingMenu != null || _confirmedMenu || Time.Ticks >= _deadline ||
            gump.World != world || !gump.IsFromServer)
            return;

        MageCraftRecipe recipe = _recipe!;
        bool owned = gump.LocalSerial == _tool || gump.LocalSerial == _starter || gump.LocalSerial == _player;
        bool sharedMenu = !_repliedToMenu && _starterRecipes.Length > 1 &&
            MageCraftMenu.ConfirmsSharedMenu(owned, text.Any(MageCraftMenu.IsMakeWhatPrompt),
                _starterRecipes.Count(related => text.Any(label => MageCraftMenu.MatchesChoice(related, label))));
        if (!owned && !sharedMenu && (recipe.Tool == MageCraftTool.Spellbook || !text.Any(MageCraftMenu.IsCraftPrompt)))
            return;

        if (_step == Step.Circle)
        {
            int? circle = MageCraftMenu.FindReply(gump, MatchesRecallCircle, activePageOnly: true);
            int? page = circle == null ? MageCraftMenu.FindReply(gump, MatchesRecallCircle, pageSwitch: true, activePageOnly: true) : null;
            if ((circle ?? page) is int choice)
            {
                _pendingMenu = gump;
                _pendingButton = choice;
                _pendingPage = page.HasValue;
            }
            return;
        }

        if (recipe.Tool == MageCraftTool.Spellbook && _repliedToMenu)
            return;

        // A recipe may craft immediately or open a second dialog with a confirmation button.
        int? button = _repliedToMenu
            ? text.Any(recipe.Matches)
                ? MageCraftMenu.FindReply(gump, label => MageCraftRecipe.Normalize(label) is "make now" or "craft")
                : null
            : MageCraftMenu.FindReply(gump, MatchesMenuChoice, activePageOnly: recipe.Tool == MageCraftTool.Spellbook);
        if (button is not int id)
        {
            if (sharedMenu && !text.Any(MatchesMenuChoice))
            {
                _pendingMenu = gump;
                _pendingButton = 0;
            }
            else if (!_repliedToMenu)
                Status = $"Menu did not offer an unambiguous {recipe.Name} choice.";
            return;
        }
        _pendingMenu = gump;
        _pendingButton = id;
    }

    private void OnBetaGump(Gump gump, string[] text)
    {
        MageCraftRecipe recipe = _recipe!;
        bool MatchesRecipe(string label) => recipe.Matches(label);
        if (_step is Step.BetaOpen or Step.BetaRecipe)
        {
            if (!text.Any(label => MageCraftRecipe.Normalize(label) is "alchemy menu plus" or "alchemy menu"))
                return;

            int? recordedRecipe = recipe.Name == "Phandel's Fine Intellect" &&
                text.Any(MatchesRecipe) ? MageCraftMenu.FindRecordedBetaReply(gump, MageCraftMenu.BetaPhandelFineIntellect) : null;
            if ((recordedRecipe ?? MageCraftMenu.FindBetaRecipeReply(gump, recipe)) is int recipeButton)
            {
                QueueBetaReply(recipeButton, Step.BetaMake);
                return;
            }

            foreach (string category in MageCraftMenu.BetaCategories)
            {
                int? recordedCategory = category == "Intellect & Might"
                    ? MageCraftMenu.FindRecordedBetaReply(gump, MageCraftMenu.BetaIntellectAndMight) : null;
                if (_betaCategories.Contains(category) ||
                    (recordedCategory ?? MageCraftMenu.FindReply(gump, label => MageCraftMenu.PlainLabel(label).Equals(category,
                        StringComparison.OrdinalIgnoreCase), activePageOnly: true)) is not int categoryButton)
                    continue;

                _betaCategories.Add(category);
                QueueBetaReply(categoryButton, Step.BetaRecipe);
                return;
            }

            Skip("The beta alchemy menu no longer offers this potion.", tryNextRecipe: true);
        }
        else if (_step == Step.BetaMake && text.Any(MatchesRecipe) &&
                 (MageCraftMenu.FindRecordedBetaReply(gump, MageCraftMenu.BetaMakeNow) ??
                  MageCraftMenu.FindReply(gump, MageCraftMenu.IsBetaCraftAction, activePageOnly: true)) is int makeButton)
        {
            foreach (string line in text)
            {
                if (MageCraftMenu.BetaMaterial(line) is not { } stock || stock.Available >= stock.Required)
                    continue;

                MageCraftRecipe? ingredient = MageCraftRecipes.PotionIngredients(recipe)
                    .Select(row => row.Recipe).FirstOrDefault(candidate => candidate.Matches(stock.Material));
                if (ingredient == null || ingredient == recipe || _suspendedOrders.Any(order => order.Recipe == ingredient))
                {
                    Skip($"Missing {stock.Material} ({stock.Available} of {stock.Required} available).", tryNextRecipe: true);
                    return;
                }

                _suspendedOrders.Push((recipe, _remaining));
                _recipe = ingredient;
                _remaining = stock.Required - stock.Available;
                _failures = 0;
                NextAttempt();
                return;
            }

            QueueBetaReply(makeButton, Step.Result);
        }

        void QueueBetaReply(int button, Step next)
        {
            _pendingMenu = gump;
            _pendingButton = button;
            _betaNextStep = next;
            _betaReplyAt = Time.Ticks + 250;
        }
    }

    private int CountNewOutput()
    {
        int produced = 0;
        foreach (var item in BackpackItems(world.Player?.Backpack))
        {
            int added = Math.Max(1, (int)item.Amount) - _inventory.GetValueOrDefault(item.Serial);
            if (added <= 0)
                continue;
            bool matchesType = _outputGraphic != 0 && (IsLiveRefreshElixir
                ? MatchesItemType(item, _outputGraphic, _outputHue)
                : item.Graphic == _outputGraphic && item.Hue == _outputHue);
            if (_suspendedOrders.Count > 0 ? HasPotionIngredient(item, _recipe!)
                    : matchesType || HasRecipeName(item, _recipe!))
                produced += added;
            else if (_recipe!.Tool != MageCraftTool.Spellbook && !item.ItemData.IsContainer)
            {
                if ((item.Graphic is >= 0x0F04 and <= 0x0F0D or 0x0EFC) &&
                    MageCraftRecipes.All.Any(recipe => recipe.Tool != MageCraftTool.Spellbook && HasRecipeName(item, recipe)))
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

    private static bool MatchesItemType(Item item, ushort graphic, ushort hue) =>
        item.OriginalGraphic == graphic && ((item.ReceivedHue ?? item.OriginalHue ?? item.Hue) & 0x3FFF) == hue;

    private IEnumerable<Item> BackpackItems(Item? container, int depth = 0)
    {
        if (container is null || depth >= 32)
            yield break;

        for (var child = container.Items; child != null; child = child.Next)
        {
            if (child is not Item { IsDestroyed: false } item || item.Container != container.Serial)
                continue;

            if (_liveOmega || InPack(item))
                yield return item;

            foreach (Item nested in BackpackItems(item, depth + 1))
                yield return nested;
        }
    }

    private bool InPack(Item item)
    {
        if (item.IsDestroyed || world.Player?.Backpack is not { } pack)
            return false;
        if (!_liveOmega)
            return item.BackpackOrRootContainer == pack.Serial;

        // Follow the loaded parent chain to the player's backpack, regardless of how deep the bag is.
        uint container = item.Container;
        for (int depth = 0; depth < 32 && SerialHelper.IsItem(container); depth++)
        {
            if (container == pack.Serial)
                return true;
            if (world.Items.Get(container) is not { IsDestroyed: false } parent)
                break;
            container = parent.Container;
        }
        return false;
    }

    private bool HasName(Item item, string name)
    {
        string key = MageCraftRecipe.Normalize(name);
        bool Matches(string? candidate) => MageCraftRecipe.Normalize(candidate) == key;
        return key.Length > 0 && (Matches(item.Name) || Matches(item.OPLName) || Matches(item.CustomName) ||
            Matches(Utility.StringHelper.GetPluralAdjustedString(item.ItemData.Name, false)) ||
            (world.OPL.TryGetNameAndData(item.Serial, out string propertyName, out _) && Matches(propertyName)));
    }

    private bool HasRecipeName(Item item, MageCraftRecipe recipe)
    {
        bool Matches(string? label) => recipe.Matches(_liveOmega ? MageCraftMenu.LiveLabel(recipe, label) : label);
        return Matches(item.Name) || Matches(item.OPLName) || Matches(item.CustomName) ||
            (world.OPL.TryGetNameAndData(item.Serial, out string name, out string data) &&
             (Matches(name) || (!string.IsNullOrEmpty(data) && data.Split('\n').Any(Matches))));
    }

    private void AwaitResult()
    {
        _step = Step.Result;
        _nextResultCheck = 0;
        _deadline = Time.Ticks + 12000;
    }

    private void FailAttempt(string reason)
    {
        if (_training || ++_failures >= 3)
            Skip(reason);
        else
        {
            Status = $"{_recipe!.Name} · {reason} Retrying.";
            NextAttempt();
        }
    }

    private void Skip(string reason, bool tryNextRecipe = false)
    {
        string issue = _suspendedOrders.Count == 0 ? $"{_recipe!.Name}: {reason}"
            : $"{_suspendedOrders.Last().Recipe.Name}: Could not make {_recipe!.Name}. {reason}";
        _suspendedOrders.Clear();
        if (_training)
        {
            _lastIssue ??= issue;
            if (_trainingToolUsed && !tryNextRecipe)
                _orders.Clear();
        }
        else
        {
            _lastIssue = issue;
            GameActions.Print(world, issue, Constants.HUE_WARN);
        }
        _remaining = 0;
        NextAttempt();
    }

    private void NextAttempt()
    {
        _pendingMenu = null;
        _step = Step.Ready;
        _nextAttempt = Time.Ticks + 1000;
    }

    private void Finish(string status, bool cancelled = false)
    {
        if (RunningForTraining && !cancelled && TrainerManager.Instance.IsTrainingAlchemy)
        {
            if (_lastIssue != null)
                AlchemyTrainer.ReportIssue(world, _lastIssue);
            else if (_made > 0)
                AlchemyTrainer.Reset();
        }
        world.ServerGumpReceived -= OnGump;
        EventSink.RawMessageReceived -= ObserveMessage;
        _step = Step.Idle;
        _training = false;
        _recipe = null;
        _orders.Clear();
        _suspendedOrders.Clear();
        _pendingMenu = null;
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
