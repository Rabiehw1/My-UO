using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.Utility;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using ClassicUO.Common;
using ClassicUO.Game.Managers.Structs;
using ClassicUO.Utility.Logging;
using System.ComponentModel;

namespace ClassicUO.Game.Managers
{
    [JsonSerializable(typeof(AutoLootManager.AutoLootConfigEntry))]
    [JsonSerializable(typeof(List<AutoLootManager.AutoLootConfigEntry>))]
    [JsonSerializable(typeof(AutoLootManager.AutoLootPriority))]
    [JsonSerializable(typeof(AutoLootManager.AutoLootList))]
    [JsonSerializable(typeof(List<AutoLootManager.AutoLootList>))]
    [JsonSerializable(typeof(AutoLootManager.AutoLootData))]
    [JsonSourceGenerationOptions(WriteIndented = true)]
    public partial class AutoLootJsonContext : JsonSerializerContext
    {
    }

    internal sealed class ManualChestLoot
    {
        private const int ResponseWindowMs = 5_000;
        private readonly Dictionary<uint, (Item Chest, long Expires, bool Opened)> _requests = new();

        private static bool IsGroundChest(Item item) =>
            item is { IsDestroyed: false, OnGround: true, OriginalGraphic: Support.SupportChestPicker.CHEST_GRAPHIC };

        internal void Request(Item chest, long now)
        {
            if (!IsGroundChest(chest)) return;

            foreach (var (serial, request) in _requests)
                if (now >= request.Expires || request.Chest.IsDestroyed)
                    _requests.Remove(serial);

            _requests[chest.Serial] = (chest, now + ResponseWindowMs, false);
        }

        internal void Confirm(Item chest, long now)
        {
            if (_requests.TryGetValue(chest.Serial, out var request) && !request.Opened
                && ReferenceEquals(request.Chest, chest) && now < request.Expires && IsGroundChest(chest))
                _requests[chest.Serial] = (chest, now + ResponseWindowMs, true);
        }

        internal bool Accepts(Item chest, long now) =>
            _requests.TryGetValue(chest.Serial, out var request) && request.Opened
            && ReferenceEquals(request.Chest, chest) && now < request.Expires && IsGroundChest(chest);

        internal void Clear() => _requests.Clear();
    }

    public class AutoLootManager
    {
        public static AutoLootManager Instance
        {
            get
            {
                if (field == null)
                    field = new();
                return field;
            }
            private set => field = value;
        }
        /// <summary>
        /// Legacy local entries kept for importing rules from older character settings.
        /// </summary>
        public List<AutoLootConfigEntry> AutoLootEntries => _currentList?.Entries ?? _fallbackEntries;

        /// <summary>
        /// All Auto Loot presets. There is always at least one.
        /// </summary>
        public IReadOnlyList<AutoLootList> Lists => _data.Lists;

        /// <summary>
        /// The preset used when Auto Loot is enabled.
        /// </summary>
        public AutoLootList CurrentList => _currentList;

        /// <summary>
        /// True once the config file has finished loading. Mutating operations are ignored until
        /// this is true so the background load cannot overwrite user changes.
        /// </summary>
        public bool IsLoaded => _loaded;

        /// <summary>
        /// The hue applied to corpses after they have been auto looted.
        /// </summary>
        public const ushort LootedCorpseHue = 73;

        /// <summary>
        /// Name of the list that legacy (flat) configs are migrated into.
        /// </summary>
        public const string DefaultListName = "Default";

        /// <summary>
        /// Max number of looted corpse serials to remember before evicting the oldest.
        /// </summary>
        private const int MaxLootedCorpseHistory = 10000;

        /// <summary>
        /// Max corpse serials remembered as scanned in range; clearing is harmless.
        /// </summary>
        private const int MaxScannedCorpseHistory = 10000;

        /// <summary>
        /// Serials of corpses that have been looted and hued. Persists across corpse
        /// recreation (e.g. walking out of and back into view) so the looted hue is reapplied.
        /// </summary>
        private static readonly HashSet<uint> _huedCorpses = new();
        private static readonly Queue<uint> _huedCorpseOrder = new();

        private readonly HashSet<uint> _quickContainsLookup = new ();
        private readonly HashSet<uint> _recentlyLooted = new ();
        private readonly HashSet<ObjectActionQueueItem> _automaticLootActions = new();

        /// <summary>
        /// Corpses already scanned while in range; rescanned after they leave range or on retry.
        /// </summary>
        private readonly HashSet<uint> _scannedCorpsesInRange = new ();
        private readonly List<AutoLootConfigEntry> _fallbackEntries = new ();
        private AutoLootData _data = new ();
        private int _sharedListRevision;
        private AutoLootList _currentList;
        private bool _loaded = false;
        private bool _pausedForDeath;
        private long _nextClearRecents = Time.Ticks + (ProfileManager.CurrentProfile?.AutoLootRetryDelay ?? 5000);
        private ProgressBarGump _progressBarGump;
        private int _currentLootTotalCount = 0;
        private int _pendingLootCount = 0;
        internal bool IsEnabled => ProfileManager.CurrentProfile?.EnableAutoLoot == true;
        private bool CanLoot => _world.Player is { IsDead: false };
        private bool CanScanCorpses => _loaded && IsEnabled && CanLoot;
        private readonly ManualChestLoot _manualChests = new();

        internal void OnManualChestClick(Item item)
        {
            if (_loaded && IsEnabled && CanLoot)
                _manualChests.Request(item, Time.Ticks);
        }


        private const int CorpseReopenDelayMs = 120_000;
        private const int CorpseOpenTimeoutMs = 5_000;
        private const int ContentsQuietMs = 150;
        private const int PostSkinLootDelayMs = 150;
        private readonly Queue<uint> _corpseQueue = new();
        private readonly HashSet<uint> _queuedCorpses = new();
        private readonly HashSet<uint> _nearbyLootRequests = new();
        private readonly Dictionary<uint, long> _corpseReopenAfter = new();
        private readonly Queue<(uint Serial, long Expires)> _corpseOpenHistory = new();
        private uint _activeCorpse;
        private long _corpseDeadline, _contentsQuietUntil, _postSkinLootAt;
        private bool _skinStarted;

        internal bool IsProcessingCorpse(uint serial) => serial != 0 && serial == _activeCorpse;

        internal void OnSkinningTargetSent(uint serial)
        {
            if (IsProcessingCorpse(serial) && CanScanCorpses)
                _postSkinLootAt = Time.Ticks + PostSkinLootDelayMs;
        }

        internal bool IsReopenCoolingDown(uint serial) =>
            _corpseReopenAfter.TryGetValue(serial, out long until) && Time.Ticks < until;

        internal bool ManagesCorpse(Item corpse) =>
            CanLoot && (CanPrioritizeOpen(corpse) || AutoSkinningManager.Instance.CanPrioritizeOpen(corpse));

        internal void EnqueueCorpse(uint serial, bool requestedByNearbyLoot = false)
        {
            if (requestedByNearbyLoot && !IsProcessingCorpse(serial))
                _nearbyLootRequests.Add(serial);
            if (!IsProcessingCorpse(serial) && _queuedCorpses.Add(serial))
                _corpseQueue.Enqueue(serial);
        }

        private void UpdateCorpseQueue()
        {
            long now = Time.Ticks;
            while (_corpseOpenHistory.TryPeek(out var opened) && now >= opened.Expires)
            {
                _corpseOpenHistory.Dequeue();
                if (_corpseReopenAfter.TryGetValue(opened.Serial, out long latest) && latest == opened.Expires)
                    _corpseReopenAfter.Remove(opened.Serial);
            }

            if (_activeCorpse != 0)
            {
                var corpse = _world.Items.Get(_activeCorpse);
                if (IsReachableCorpse(corpse) && ManagesCorpse(corpse))
                {
                    if (!corpse.CorpseOpenConfirmed)
                    {
                        if (now < _corpseDeadline)
                            return;
                        if (!ProfileManager.CurrentProfile.DisableAutolootCorpseRetry)
                            _world.Player.AutoOpenedCorpses.Remove(_activeCorpse);
                    }
                    else
                    {
                        if (_pendingLootCount != 0 || ObjectActionQueue.Instance.HasPendingMove || now < _contentsQuietUntil)
                            return;

                        var skinning = AutoSkinningManager.Instance;
                        if (!_skinStarted)
                        {
                            _skinStarted = true;
                            skinning.TrySkin(corpse);
                        }
                        if (skinning.HasPendingCarve(_activeCorpse))
                            return;

                        if (_postSkinLootAt != 0 && CanScanCorpses)
                        {
                            if (now < _postSkinLootAt)
                                return;

                            _postSkinLootAt = 0;
                            HandleCorpse(corpse, retryRemaining: true);
                            if (_pendingLootCount != 0)
                                return;
                        }
                    }
                }
                _activeCorpse = 0;
            }

            if (ObjectActionQueue.Instance.HasPendingMove || AutoSkinningManager.Instance.IsWaitingForCursor)
                return;

            while (_corpseQueue.TryDequeue(out uint serial))
            {
                _queuedCorpses.Remove(serial);
                bool requestedByNearbyLoot = _nearbyLootRequests.Remove(serial);
                var corpse = _world.Items.Get(serial);
                if (!IsReachableCorpse(corpse) || !ManagesCorpse(corpse))
                    continue;
                bool alreadyOpened = corpse.CorpseOpenConfirmed;
                if (!alreadyOpened && (IsReopenCoolingDown(serial) ||
                    _world.Player.IsAutomaticCorpseOpenBlocked ||
                    !requestedByNearbyLoot && !ProfileManager.CurrentProfile.AutoOpenCorpses))
                    continue;

                _activeCorpse = serial;
                _skinStarted = false;
                _postSkinLootAt = 0;
                _corpseDeadline = now + CorpseOpenTimeoutMs;
                _contentsQuietUntil = now + ContentsQuietMs;
                if (alreadyOpened)
                {
                    if (CanScanCorpses)
                        HandleCorpse(corpse);
                }
                else
                    GameActions.QueueOpenCorpse(serial, automaticallyQueued: !requestedByNearbyLoot, fromCorpseQueue: true);
                return;
            }
        }

        private bool IsReachableCorpse(Item corpse) =>
            corpse is { IsCorpse: true, IsDestroyed: false } &&
            corpse.Distance <= ProfileManager.CurrentProfile.AutoOpenCorpseRange;

        private readonly World _world;

        private AutoLootManager()
        {
            _world = Client.Game.UO.World;
            EnsureAtLeastOneList();
        }

        public bool IsBeingLooted(uint serial) => _quickContainsLookup.Contains(serial);

        public void LootItem(uint serial)
        {
            Item item = _world.Items.Get(serial);
            QueueLootItem(item, null, AutoLootPriority.Normal, automatic: false);
        }

        public void LootItem(Item item, AutoLootConfigEntry entry = null, AutoLootPriority priority = AutoLootPriority.Normal) =>
            QueueLootItem(item, entry, priority, automatic: true);

        private void QueueLootItem(Item item, AutoLootConfigEntry entry, AutoLootPriority priority, bool automatic, bool isRetry = false)
        {
            if (!CanLoot || item == null || (automatic && IsAutomaticLootExcluded(item))) return;
            if (!_recentlyLooted.Add(item.Serial) || !_quickContainsLookup.Add(item.Serial)) return;

            if (entry != null)
                priority = entry.Priority;

            uint serial = item.Serial;
            uint originalContainer = item.Container;
            AutoLootList preset = _currentList;
            bool requiresEnabledPreset = IsEnabled;
            Action retryWhenFree = automatic && !isRetry ? RetryAfterHeldItem : null;

            var action = new ObjectActionQueueItem(
                () =>
                {
                    if (_world.Items.Get(serial) is { IsDestroyed: false } current && current.Container == originalContainer)
                        MoveLootItem(serial, entry, automatic, retryWhenFree);
                },
                completed =>
                {
                    _automaticLootActions.Remove(completed);
                    OnLootActionComplete(serial);
                })
            {
                Serial = serial,
                UsesAutoLootDelay = automatic && _world.Items.Get(item.RootContainer) is { } source
                    && (source.IsCorpse || _manualChests.Accepts(source, Time.Ticks)),
                TriggersGlobalCooldown = () => ObjectActionQueue.Instance.HasPendingMove
            };
            if (automatic)
                _automaticLootActions.Add(action);

            ObjectActionQueue.Instance.Enqueue(action, ToActionPriority(priority));

            _currentLootTotalCount++;
            _pendingLootCount++;
            _nextClearRecents = Time.Ticks + (ProfileManager.CurrentProfile?.AutoLootRetryDelay ?? 5000);
            CreateProgressBar();

            void RetryAfterHeldItem()
            {
                _recentlyLooted.Remove(serial);
                if (ReferenceEquals(preset, _currentList) && (!requiresEnabledPreset || IsEnabled)
                    && _world.Items.Get(serial) is { IsDestroyed: false } current
                    && current.Container == originalContainer)
                    QueueLootItem(current, entry, priority, automatic: true, isRetry: true);
            }
        }

        private bool IsIgnored(Item item) =>
            ItemListLibrary.Resolve(_currentList?.IgnoreItemListId)?.Find(item) != null;

        internal bool CanPrioritizeOpen(Item corpse) => CanScanCorpses && !IsExcludedCorpse(corpse);

        private bool IsExcludedCorpse(Item corpse) =>
            corpse is { IsHumanCorpse: true } && _currentList?.LootHumanCorpses != true;

        private bool CanLootCorpse(Item corpse) =>
            !IsExcludedCorpse(corpse) && (corpse.CorpseOpenConfirmed ||
                ProfileManager.ServerSettings is { DoNotReopenCorpses: true } && CorpseManager.IsCorpseOpened(corpse.Serial));

        private bool IsAutomaticLootExcluded(Item item)
        {
            uint rootSerial = item.RootContainer;
            // Wait until the container chain is known. A nested item can arrive before its corpse.
            return rootSerial == 0 ||
                (_world.Items.Get(rootSerial) is { IsCorpse: true } corpse && (!CanLootCorpse(corpse) || !IsProcessingCorpse(rootSerial))) || IsIgnored(item);
        }

        public void ForceLootContainer(uint serial)
        {
            Item cont = _world.Items.Get(serial);

            if (!CanLoot || cont == null) return;

            for (LinkedObject i = cont.Items; i != null; i = i.Next) CheckAndLoot((Item)i);
        }

        /// <summary>
        /// Check an item against the loot list, if it needs to be auto looted it will be.
        /// </summary>
        private void CheckAndLoot(Item i)
        {
            if (!_loaded || !CanLoot || i == null || _quickContainsLookup.Contains(i.Serial)) return;

            if(i.IsCorpse)
            {
                HandleCorpse(i);

                return;
            }

            if (i.ShouldAutoLoot)
            {
                LootItem(i, null);
                return;
            }

            AutoLootConfigEntry entry = IsOnLootList(i);
            if (entry != null) LootItem(i, entry);
        }

        /// <summary>
        /// Check if an item is on the auto loot list.
        /// </summary>
        /// <param name="i">The item to check the loot list against</param>
        /// <returns>The matched AutoLootConfigEntry, or null if no match found</returns>
        private AutoLootConfigEntry IsOnLootList(Item i)
        {
            if (!_loaded) return null;

            var list = ItemListLibrary.Resolve(_currentList.MainItemListId);
            if (list == null)
                return null;

            foreach (SharedItem item in list.Items)
            {
                if (item == null || (item.Graphic != ushort.MaxValue && item.Graphic != i.Graphic)
                    || (item.Hue != ushort.MaxValue && item.Hue != i.Hue))
                    continue;

                var rule = new AutoLootConfigEntry
                {
                    Graphic = item.Graphic == ushort.MaxValue ? -1 : item.Graphic, Hue = item.Hue,
                    Name = item.Name, RegexSearch = item.RegexSearch, MaxAmount = item.MaxAmount,
                    DestinationContainer = item.DestinationContainer, Priority = (AutoLootPriority)item.Priority
                };
                if (rule.Match(i))
                    return rule;
            }

            return null;
        }

        /// <summary>
        /// Add an entry for auto looting to match against when opening corpses.
        /// </summary>
        /// <param name="graphic"></param>
        /// <param name="hue"></param>
        /// <param name="name"></param>
        /// <returns></returns>
        public AutoLootConfigEntry AddAutoLootEntry(ushort graphic = 0, ushort hue = ushort.MaxValue, string name = "")
        {
            if (!_loaded) return null;

            var item = new AutoLootConfigEntry() { Graphic = graphic, Hue = hue, Name = name };

            if (graphic == 0)
                return null;

            var library = ItemListLibrary.Instance;
            if (!library.IsAvailable)
                return null;

            var list = ItemListLibrary.Resolve(_currentList.MainItemListId);
            if (list == null)
            {
                list = library.Create($"Auto Loot - {_currentList.Name}");
                _currentList.MainItemListId = list.Id;
                Save();
            }

            if (list.AddItems([GatheringListRules.From(item)], preserveRules: true) > 0)
                library.SaveChanges();
            InvalidateScannedCorpses();

            return item;
        }

        /// <summary>
        /// Search through a corpse and check items that need to be looted.
        /// Only call this after checking that autoloot IsEnabled
        /// Note: This method doesn't gurantee to process all itmes in the corpse,
        /// because `corpse.Items` is populated via `AddItemToContainer` packet, thus
        /// it may not have all items yet when the method is called.
        /// </summary>
        /// <param name="corpse"></param>
        private void HandleCorpse(Item corpse, bool retryRemaining = false)
        {
            if (corpse is not { IsCorpse: true }) return;

            if (corpse.Distance > ProfileManager.CurrentProfile.AutoOpenCorpseRange)
            {
                // Too far to loot; allow retry when the player gets close again.
                _scannedCorpsesInRange.Remove(corpse.Serial);

                if (!ProfileManager.CurrentProfile.DisableAutolootCorpseRetry)
                    World.Instance?.Player?.AutoOpenedCorpses.Remove(corpse);

                return;
            }

            if (!IsProcessingCorpse(corpse.Serial) || !CanLootCorpse(corpse)) return;

            ScanContents(corpse);

            void ScanContents(Item container)
            {
                for (LinkedObject node = container.Items; node != null; node = node.Next)
                {
                    var item = (Item)node;
                    if (item.IsCorpse)
                        continue;
                    if (retryRemaining && !_quickContainsLookup.Contains(item.Serial))
                        _recentlyLooted.Remove(item.Serial);
                    CheckAndLoot(item);
                    if (item.Items != null)
                        ScanContents(item);
                }
            }

            if(ProfileManager.CurrentProfile.HueCorpseAfterAutoloot)
            {
                corpse.Hue = LootedCorpseHue;
                MarkCorpseHued(corpse.Serial);
            }
        }

        /// <summary>
        /// Records a corpse serial as having been looted and hued, so the looted hue can be
        /// reapplied if the corpse is recreated. Evicts the oldest entry once the history
        /// reaches <see cref="MaxLootedCorpseHistory"/>.
        /// </summary>
        public static void MarkCorpseHued(uint serial)
        {
            if (serial == 0) return;

            if (!_huedCorpses.Add(serial)) return;

            _huedCorpseOrder.Enqueue(serial);

            while (_huedCorpseOrder.Count > MaxLootedCorpseHistory && _huedCorpseOrder.TryDequeue(out uint oldest))
                _huedCorpses.Remove(oldest);
        }

        /// <summary>
        /// Applies the looted hue to a corpse if it was previously looted and hued.
        /// Intended to be called when a corpse is (re)added to the world.
        /// </summary>
        public static void ApplyLootedHueIfNeeded(Item corpse)
        {
            if (corpse == null || !_huedCorpses.Contains(corpse.Serial)) return;

            corpse.Hue = LootedCorpseHue;
        }

        public void TryRemoveAutoLootEntry(string uid)
        {
            if (!_loaded) return;

            List<AutoLootConfigEntry> entries = AutoLootEntries;
            int removeAt = -1;

            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Uid == uid)
                    removeAt = i;

            if (removeAt > -1)
            {
                entries.RemoveAt(removeAt);
                InvalidateScannedCorpses();
            }
        }

        /// <summary>
        /// Ensures there is always at least one loot list and that a list is selected.
        /// </summary>
        private void EnsureAtLeastOneList()
        {
            _data ??= new AutoLootData();
            _data.Lists ??= new List<AutoLootList>();
            _data.Lists.RemoveAll(list => list == null);

            if (_data.Lists.Count == 0)
                _data.Lists.Add(new AutoLootList { Name = DefaultListName });

            if (_currentList == null || !_data.Lists.Contains(_currentList))
            {
                AutoLootList found = null;

                if (!string.IsNullOrEmpty(_data.SelectedUid))
                    found = _data.Lists.Find(l => l.Uid == _data.SelectedUid);

                _currentList = found ?? _data.Lists[0];
                _data.SelectedUid = _currentList.Uid;
            }
        }

        /// <summary>
        /// Selects the given loot list as the active one. All matching/adding will use it.
        /// </summary>
        public void SelectList(AutoLootList list)
        {
            if (!_loaded || list == null || !_data.Lists.Contains(list) || _currentList == list) return;

            ClearActiveLootQueue();
            _currentList = list;
            _data.SelectedUid = list.Uid;
            Save();
        }

        internal void SetEnabled(bool enabled)
        {
            if (ProfileManager.CurrentProfile is not { } profile)
                return;

            profile.EnableAutoLoot = enabled;
            if (enabled)
                InvalidateScannedCorpses();
            else
                ClearActiveLootQueue();
        }

        internal void StartPreset(AutoLootList preset)
        {
            if (!_loaded || !_data.Lists.Contains(preset))
                return;

            SelectList(preset);
            SetEnabled(true);
            if (_world.InGame)
                OnPositionChanged(null, default);
        }

        internal void SavePreset(AutoLootList preset)
        {
            if (ReferenceEquals(preset, _currentList))
                ClearActiveLootQueue();
            Save();
        }

        /// <summary>
        /// Creates and selects a preset.
        /// </summary>
        public AutoLootList AddList(string name)
        {
            var preset = AddPreset(name);
            SelectList(preset);
            return preset;
        }

        internal AutoLootList AddPreset(string name, AutoLootList copy = null)
        {
            if (!_loaded) return null;

            var list = new AutoLootList
            {
                Name = GetUniquePresetName(string.IsNullOrWhiteSpace(name) ? "New Auto Loot" : name.Trim()),
                MainItemListId = copy?.MainItemListId,
                IgnoreItemListId = copy?.IgnoreItemListId,
                GrabBagSerial = copy?.GrabBagSerial,
                LootHumanCorpses = copy?.LootHumanCorpses ?? false
            };

            _data.Lists.Add(list);
            Save();

            return list;
        }

        /// <summary>
        /// Removes a preset. Removing the running preset stops looting.
        /// </summary>
        /// <returns>True if the list was deleted.</returns>
        public bool DeleteList(AutoLootList list)
        {
            if (!_loaded || list == null || _data.Lists.Count <= 1 || !_data.Lists.Remove(list)) return false;

            if (_currentList == list)
            {
                SetEnabled(false);
                _currentList = _data.Lists[0];
                _data.SelectedUid = _currentList.Uid;
            }

            Save();
            return true;
        }

        /// <summary>
        /// Renames a loot list.
        /// </summary>
        public void RenameList(AutoLootList list, string newName)
        {
            if (!_loaded || !_data.Lists.Contains(list) || string.IsNullOrWhiteSpace(newName)) return;

            list.Name = GetUniquePresetName(newName.Trim(), list);
            Save();
        }

        private string GetUniquePresetName(string name, AutoLootList except = null)
        {
            string candidate = name;
            for (int suffix = 2; _data.Lists.Any(list => list != except &&
                string.Equals(list.Name, candidate, StringComparison.OrdinalIgnoreCase)); suffix++)
                candidate = $"{name} ({suffix})";

            return candidate;
        }

        /// <summary>
        /// Checks fresh contents and late property updates for manually opened chests and corpses.
        /// </summary>
        /// <param name="i"></param>
        private void CheckLootSource(Item i)
        {
            if (i == null) return;

            if (i.IsCorpse)
            {
                HandleCorpse(i);
                return;
            }

            Item root = _world.Items.Get(i.RootContainer);
            if (root != null && root.Serial == i.Container && _manualChests.Accepts(root, Time.Ticks))
            {
                CheckAndLoot(i);
                return;
            }

            if (root is not { IsCorpse: true } || !CanLootCorpse(root))
                return;

            if (IsProcessingCorpse(root.Serial))
            {
                _contentsQuietUntil = Time.Ticks + ContentsQuietMs;
                // Each corpse item raises its own event, so only check the triggering item (avoids O(N²)).
                CheckAndLoot(i);
            }
            else if (!_recentlyLooted.Contains(i.Serial) && !IsIgnored(i) &&
                (i.ShouldAutoLoot || IsOnLootList(i) != null))
            {
                // A late item or its properties can arrive after the corpse's turn ended.
                // Revisit the confirmed contents without opening the corpse again.
                EnqueueCorpse(root.Serial);
            }
        }

        public void OnSceneLoad()
        {
            Load();
            EventSink.OPLOnReceive += OnOPLReceived;
            EventSink.OnItemCreatedInternal += OnItemCreatedOrUpdated;
            EventSink.OnItemUpdatedInternal += OnItemCreatedOrUpdated;
            EventSink.OnOpenContainer += OnOpenContainer;
            EventSink.OnPositionChanged += OnPositionChanged;
        }

        public void OnSceneUnload()
        {
            EventSink.OPLOnReceive -= OnOPLReceived;
            EventSink.OnItemCreatedInternal -= OnItemCreatedOrUpdated;
            EventSink.OnItemUpdatedInternal -= OnItemCreatedOrUpdated;
            EventSink.OnOpenContainer -= OnOpenContainer;
            EventSink.OnPositionChanged -= OnPositionChanged;
            Save();
            Instance = null;
        }

        /// <summary>
        /// Invoked whenever the player changes position.
        ///
        /// The other looter entry points are item update events but those are not enough;
        /// If the player opens a corpse and walks away a few steps, there wouldn't be any new events firing.
        ///
        /// This handler effectively allows re-triggering as soon as the corpses are back in range.
        ///
        /// Note that this venue kicks in only when distance is less than 3.
        /// </summary>
        /// <param name="sender">The source event sink</param>
        /// <param name="e">The position change event arguments</param>
        private void OnPositionChanged(object sender, PositionChangedArgs e)
        {
            if (!_loaded) return;

            if (!CanScanCorpses)
            {
                _scannedCorpsesInRange.Clear();
                return;
            }

            ScanNearbyCorpses();
        }

        private void ScanNearbyCorpses()
        {
            int lootRange = ProfileManager.CurrentProfile.AutoOpenCorpseRange;

            foreach (Item corpse in _world.GetCorpseSnapshot())
            {
                if (corpse.Distance > lootRange)
                {
                    // Out of range: forget the scan so it is retried when back in range.
                    _scannedCorpsesInRange.Remove(corpse.Serial);

                    if (!ProfileManager.CurrentProfile.DisableAutolootCorpseRetry)
                        World.Instance?.Player?.AutoOpenedCorpses.Remove(corpse);

                    continue;
                }

                // Already scanned while in range; new items are handled by their own events.
                if (_scannedCorpsesInRange.Add(corpse.Serial))
                    HandleCorpse(corpse);
            }

            if (_scannedCorpsesInRange.Count > MaxScannedCorpseHistory)
                _scannedCorpsesInRange.Clear();
        }

        /// <summary>
        /// Re-checks in-range corpses on the next position update.
        /// </summary>
        internal void InvalidateScannedCorpses() => _scannedCorpsesInRange.Clear();

        private void OnOpenContainer(object sender, uint e)
        {
            if (sender is not Item item)
                return;

            // Non-corpse contents are cleared immediately after this event. Wait for fresh item events.
            if (CanScanCorpses)
                _manualChests.Confirm(item, Time.Ticks);

            // Contents can arrive before the shard confirms an open. Rescan them on confirmation.
            if (item.IsCorpse)
            {
                item.CorpseOpenConfirmed = true;
                long expires = Time.Ticks + CorpseReopenDelayMs;
                _corpseReopenAfter[item.Serial] = expires;
                _corpseOpenHistory.Enqueue((item.Serial, expires));
                if (IsProcessingCorpse(item.Serial))
                    _contentsQuietUntil = Time.Ticks + ContentsQuietMs;
                else if (ManagesCorpse(item))
                    EnqueueCorpse(item.Serial);
            }

            if (CanScanCorpses)
                CheckLootSource(item);
        }

        private void OnItemCreatedOrUpdated(object sender, EventArgs e)
        {
            if (!CanScanCorpses) return;

            if (sender is Item i)
                CheckLootSource(i);
        }

        private void OnOPLReceived(object sender, OPLEventArgs e)
        {
            if (!CanScanCorpses) return;
            Item item = _world.Items.Get(e.Serial);
            if (item != null)
                CheckLootSource(item);
        }

        public void Update()
        {
            if (!_loaded || !_world.InGame) return;

            if (!CanLoot)
            {
                if (!_pausedForDeath)
                {
                    _pausedForDeath = true;
                    ClearActiveLootQueue();
                    _activeCorpse = 0;
                    _corpseQueue.Clear();
                    _queuedCorpses.Clear();
                    _nearbyLootRequests.Clear();
                }
                return;
            }

            if (_pausedForDeath)
            {
                _pausedForDeath = false;
                _recentlyLooted.Clear();
                InvalidateScannedCorpses();
                if (CanScanCorpses)
                    ScanNearbyCorpses();
            }

            if (IsEnabled && (_currentList.MainItemListId != null || _currentList.IgnoreItemListId != null) &&
                _sharedListRevision != ItemListLibrary.Instance.Revision)
            {
                _sharedListRevision = ItemListLibrary.Instance.Revision;
                InvalidateScannedCorpses();
            }

            UpdateCorpseQueue();

            if (_pendingLootCount == 0)
            {
                _progressBarGump?.Dispose();
                _currentLootTotalCount = 0;

                if (Time.Ticks > _nextClearRecents)
                {
                    _recentlyLooted.Clear();

                    // Re-check in-range corpses periodically so failed loots can be retried.
                    _scannedCorpsesInRange.Clear();

                    _nextClearRecents = Time.Ticks + (ProfileManager.CurrentProfile?.AutoLootRetryDelay ?? 5000);
                }
                return;
            }

            if (_progressBarGump is { IsDisposed: false } && _currentLootTotalCount > 0)
            {
                int processed = Math.Clamp(_currentLootTotalCount - _pendingLootCount, 0, _currentLootTotalCount);
                _progressBarGump.SetLootProgress(processed, _currentLootTotalCount);
            }
        }

        /// <summary>
        /// Executes a queued loot move, re-validating the item and destination at execution time
        /// because items can go stale (moved, looted by someone else, out of range) while waiting
        /// in the shared action queue.
        /// </summary>
        /// <param name="serial">Serial of the item to move</param>
        /// <param name="entry">The loot list entry that matched, if any</param>
        /// <param name="automatic">Whether to apply the active preset's automatic loot exclusions</param>
        /// <param name="retryWhenFree">Requeues one attempt if the shard reports its cursor is occupied.</param>
        private void MoveLootItem(uint serial, AutoLootConfigEntry entry, bool automatic, Action retryWhenFree)
        {
            // The character can die after queueing, before the game loop processes the move.
            if (!CanLoot)
                return;

            Item moveItem = _world.Items.Get(serial);

            if (moveItem == null)
                return;

            if (automatic && IsAutomaticLootExcluded(moveItem))
            {
                _recentlyLooted.Remove(serial);
                return;
            }

            if (moveItem.Distance > ProfileManager.CurrentProfile.AutoOpenCorpseRange)
            {
                Item rc = _world.Items.Get(moveItem.RootContainer);
                if (rc != null && rc.Distance > ProfileManager.CurrentProfile.AutoOpenCorpseRange)
                {
                    if (rc.IsCorpse && !ProfileManager.CurrentProfile.DisableAutolootCorpseRetry)
                    {
                        World.Instance?.Player?.AutoOpenedCorpses.Remove(rc); //Allow reopening this corpse, we got too far away to finish looting..
                        _scannedCorpsesInRange.Remove(rc.Serial); //Force a rescan so this item gets retried
                    }

                    _recentlyLooted.Remove(serial);
                    return;
                }
            }

            if (automatic && entry != null)
            {
                entry = IsOnLootList(moveItem);
                if (entry == null)
                    return;
            }

            uint destinationSerial = ResolveDestination(entry, automatic);

            if (destinationSerial == 0)
            {
                GameActions.Print("Could not find a container to loot into. Try setting a grab bag.");
                return;
            }

            ushort amount = GetAmountToMove(moveItem, entry, destinationSerial);
            if (amount <= 0)
                return;

            new MoveRequest(moveItem.Serial, destinationSerial, amount).Execute(retryWhenFree);
        }

        /// <summary>
        /// Called once a queued loot action has run (or been canceled). Keeps the pending count and
        /// dedupe lookup in sync with what is actually left in the action queue.
        /// </summary>
        /// <param name="serial">Serial of the item that finished looting</param>
        private void OnLootActionComplete(uint serial)
        {
            _pendingLootCount--;
            _quickContainsLookup.Remove(serial);
        }

        /// <summary>
        /// Resolves where a looted item should go: the entry's destination container, then the grab
        /// bag, then the player's backpack. Rechecked at execution time so a container that has since
        /// been removed falls through to the next option.
        /// </summary>
        /// <param name="entry">The loot list entry that matched, if any</param>
        /// <returns>Serial of the destination container, or 0 if none could be found</returns>
        private uint ResolveDestination(AutoLootConfigEntry entry, bool automatic)
        {
            if (entry != null && entry.DestinationContainer != 0)
            {
                Item itemDestContainer = _world.Items.Get(entry.DestinationContainer);
                if (itemDestContainer != null) return entry.DestinationContainer;
            }

            uint bagSerial = (automatic ? _currentList.GrabBagSerial : null) ?? ProfileManager.CurrentProfile.GrabBagSerial;
            if (bagSerial != 0 && _world.Items.Get(bagSerial) != null)
                return bagSerial;

            Item backpack = _world.Player.Backpack;
            if (backpack != null) return backpack.Serial;

            return 0;
        }

        private static ActionPriority ToActionPriority(AutoLootPriority priority) => priority switch
        {
            AutoLootPriority.High => ActionPriority.LootItemHigh,
            AutoLootPriority.Low => ActionPriority.LootItem,
            _ => ActionPriority.LootItemMedium,
        };

        /// <summary>
        /// Computes how much of <paramref name="item"/> to move so the destination container ends
        /// up with at most <see cref="AutoLootConfigEntry.MaxAmount"/> matching items. Returns the
        /// item's full amount when no limit is configured.
        /// </summary>
        private ushort GetAmountToMove(Item item, AutoLootConfigEntry entry, uint destinationSerial)
        {
            if (entry == null || entry.MaxAmount <= 0)
                return item.Amount;

            Item destCont = _world.Items.Get(destinationSerial);
            if (destCont == null)
                return item.Amount;

            int existing = 0;
            for (LinkedObject i = destCont.Items; i != null; i = i.Next)
            {
                if (i is Item destItem && destItem.Serial != item.Serial && entry.Match(destItem))
                    existing += destItem.Amount;
            }

            int toMove = entry.MaxAmount - existing;
            if (toMove <= 0)
                return 0;

            return (ushort)Math.Min(toMove, item.Amount);
        }

        private void CreateProgressBar()
        {
            if (ProfileManager.CurrentProfile.EnableAutoLootProgressBar && (_progressBarGump == null || _progressBarGump.IsDisposed))
            {
                _progressBarGump = new ProgressBarGump(_world, TazLang.Get("assistant_braided_autoloot"), 0)
                {
                    Y = ProfileManager.CurrentProfile.GameWindowPosition.Y + ProfileManager.CurrentProfile.GameWindowSize.Y - 150
                };
                _progressBarGump.CenterXInViewPort();
                UIManager.Add(_progressBarGump);
            }
        }

        private void Load()
        {
            if (_loaded) return;

            try
            {
                MigrateOldLocationIfNeeded();
                MigrateLegacyFormatIfNeeded();

                _data = AutoLootData.Load();
                _currentList = null;
                EnsureAtLeastOneList();
                bool migrated = ItemListLibrary.Instance.IsAvailable && _data.MigratePresets(ProfileManager.CurrentProfile, _currentList);
                _loaded = true;
                if (migrated)
                    Save();
            }
            catch
            {
                Log.Error("There was an error loading your auto loot config file, please check it with a json validator.");
                _loaded = false;
            }
        }

        /// <summary>The full path to the current profile's auto loot config file.</summary>
        private static string SavePath => Path.Combine(JsonSaveLocationHelper.GetScopeDirectory(SettingsScope.Char), AutoLootData.AutoLootFileName);

        /// <summary>
        /// Moves the very old <c>Data/Profiles/AutoLoot.json</c> into the current profile folder, if present.
        /// </summary>
        private static void MigrateOldLocationIfNeeded()
        {
            string oldPath = Path.Combine(CUOEnviroment.ExecutablePath, "Data", "Profiles", AutoLootData.AutoLootFileName);
            string newPath = SavePath;

            if (File.Exists(oldPath) && !File.Exists(newPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(newPath));
                File.Move(oldPath, newPath);
            }
        }

        /// <summary>
        /// Rewrites a legacy flat-list config (a JSON array of entries) into the wrapped
        /// <see cref="AutoLootData"/> format so <see cref="JsonSave{T}"/> can load it. The legacy file is
        /// rotated into the backups folder as part of the save.
        /// </summary>
        private static void MigrateLegacyFormatIfNeeded()
        {
            string path = SavePath;

            if (!File.Exists(path) || !IsLegacyFormat(path)) return;

            JsonHelper.Load(path, AutoLootJsonContext.Default.ListAutoLootConfigEntry, out List<AutoLootConfigEntry> legacy);

            var data = new AutoLootData();
            data.Lists.Add(new AutoLootList { Name = DefaultListName, Entries = legacy ?? new List<AutoLootConfigEntry>() });
            data.Save();
        }

        /// <summary>
        /// Determines whether the file at <paramref name="path"/> is a legacy flat-list config
        /// (a JSON array) rather than the newer <see cref="AutoLootData"/> object format.
        /// </summary>
        private static bool IsLegacyFormat(string path)
        {
            try
            {
                foreach (char c in File.ReadAllText(path))
                {
                    if (char.IsWhiteSpace(c)) continue;
                    return c == '[';
                }
            }
            catch { }

            return false;
        }

        public void Save()
        {
            if (!_loaded) return;

            try
            {
                if (_currentList != null)
                    _data.SelectedUid = _currentList.Uid;

                _data.Save();
            }
            catch (Exception e) { Console.WriteLine(e.ToString()); }
        }

        public void ClearActiveLootQueue()
        {
            _manualChests.Clear();
            if (_automaticLootActions.Count > 0)
            {
                ObjectActionQueue.Instance.CancelActions(action =>
                {
                    if (!_automaticLootActions.Contains(action))
                        return false;

                    _recentlyLooted.Remove(action.Serial);
                    return true;
                });
            }

            InvalidateScannedCorpses();
            if (_pendingLootCount == 0)
            {
                _currentLootTotalCount = 0;
                _progressBarGump?.Dispose();
                _progressBarGump = null;
            }
        }

        public void ImportFromOtherCharacter(string characterName, List<AutoLootConfigEntry> entries)
        {
            try
            {
                if (entries != null && entries.Count > 0)
                    ImportEntries(entries, $"character: {characterName}");
                else
                    GameActions.Print($"No autoloot entries found for character: {characterName}", Constants.HUE_ERROR);
            }
            catch (Exception e)
            {
                GameActions.Print($"Error importing from other character: {e.Message}", Constants.HUE_ERROR);
            }
        }

        private void ImportEntries(List<AutoLootConfigEntry> entries, string source)
        {
            var newItems = new List<AutoLootConfigEntry>();
            int duplicateCount = 0;

            List<AutoLootConfigEntry> currentEntries = AutoLootEntries;

            foreach (AutoLootConfigEntry importedItem in entries)
            {
                bool isDuplicate = false;
                foreach (AutoLootConfigEntry existingItem in currentEntries)
                    if (existingItem.Equals(importedItem))
                    {
                        isDuplicate = true;
                        duplicateCount++;
                        break;
                    }

                if (!isDuplicate) newItems.Add(importedItem);
            }

            if (newItems.Count > 0)
            {
                currentEntries.AddRange(newItems);
                InvalidateScannedCorpses();
                Save();
            }

            string message = $"Imported {newItems.Count} new autoloot entries from {source}";
            if (duplicateCount > 0) message += $" ({duplicateCount} duplicates skipped)";
            GameActions.Print(message, 0x48);
        }

        public List<AutoLootConfigEntry> LoadOtherCharacterConfig(string characterPath)
        {
            try
            {
                string configPath = Path.Combine(characterPath, AutoLootData.AutoLootFileName);
                if (File.Exists(configPath))
                {
                    if (IsLegacyFormat(configPath))
                    {
                        string data = File.ReadAllText(configPath);
                        List<AutoLootConfigEntry> items = JsonSerializer.Deserialize(data, AutoLootJsonContext.Default.ListAutoLootConfigEntry);
                        return items ?? new List<AutoLootConfigEntry>();
                    }

                    // New format: flatten the entries across all of the character's lists.
                    string json = File.ReadAllText(configPath);
                    AutoLootData other = JsonSerializer.Deserialize(json, AutoLootJsonContext.Default.AutoLootData);
                    var flattened = new List<AutoLootConfigEntry>();
                    if (other?.Lists != null)
                        foreach (AutoLootList list in other.Lists)
                            if (list?.Entries != null)
                                flattened.AddRange(list.Entries);

                    return flattened;
                }
            }
            catch (Exception e)
            {
                GameActions.Print($"Error loading autoloot config from {characterPath}: {e.Message}", Constants.HUE_ERROR);
            }
            return new List<AutoLootConfigEntry>();
        }

        public Dictionary<string, List<AutoLootConfigEntry>> GetOtherCharacterConfigs()
        {
            var otherConfigs = new Dictionary<string, List<AutoLootConfigEntry>>();

            string rootpath;
            if (string.IsNullOrWhiteSpace(Settings.GlobalSettings.ProfilesPath))
                rootpath = Path.Combine(CUOEnviroment.ExecutablePath, "Data", "Profiles");
            else
                rootpath = Settings.GlobalSettings.ProfilesPath;

            string currentCharacterName = ProfileManager.CurrentProfile?.CharacterName ?? "";
            Dictionary<string, string> characterPaths = Utility.Extensions.GetAllCharacterPaths(rootpath);

            foreach (KeyValuePair<string, string> kvp in characterPaths)
            {
                string characterName = kvp.Key;
                string characterPath = kvp.Value;

                if (characterPath == ProfileManager.ProfilePath)
                    continue;

                List<AutoLootConfigEntry> configs = LoadOtherCharacterConfig(characterPath);
                if (configs.Count > 0) otherConfigs[characterName] = configs;
            }

            return otherConfigs;
        }

        #nullable enable
        public string? GetJsonExport()
        {
            try
            {
                return JsonSerializer.Serialize(AutoLootEntries, AutoLootJsonContext.Default.ListAutoLootConfigEntry);
            }
            catch (Exception e)
            {
                Log.Error($"Error exporting autoloot to JSON: {e}");
            }

            return null;
        }
        #nullable disable

        public bool ImportFromJson(string json)
        {
            try
            {
                List<AutoLootConfigEntry> importedItems = JsonSerializer.Deserialize(json, AutoLootJsonContext.Default.ListAutoLootConfigEntry);

                if (importedItems != null)
                {
                    ImportEntries(importedItems, "clipboard");
                    return true;
                }
            }
            catch (Exception e)
            {
                Log.Error($"Error importing autoloot from JSON: {e}");
            }

            return false;
        }

        public enum AutoLootPriority { Low = 0, Normal = 1, High = 2 }

        /// <summary>
        /// A named collection of auto loot entries. Users can create multiple lists and quickly
        /// swap between them.
        /// </summary>
        public class AutoLootList
        {
            public string Name { get; set; } = "";
            public List<AutoLootConfigEntry> Entries { get; set; } = new();
            public Guid? MainItemListId { get; set; }
            public Guid? IgnoreItemListId { get; set; }
            // Null uses the shared grab bag. Zero sends loot directly to the backpack.
            public uint? GrabBagSerial { get; set; }
            public bool LootHumanCorpses { get; set; }
            /// <summary>
            /// Do not set this manually.
            /// </summary>
            public string Uid { get; set; } = Guid.NewGuid().ToString();
        }

        /// <summary>
        /// Root persisted object holding every loot list and the currently selected one.
        /// Saving/loading (with rotating backups) is handled by <see cref="JsonSave{T}"/>.
        /// </summary>
        public class AutoLootData : JsonSave<AutoLootData>, INotifyPropertyChanged
        {
            public const string AutoLootFileName = "AutoLoot.json";

            public List<AutoLootList> Lists { get; set; } = new();
            public string SelectedUid { get; set; } = "";
            public bool PresetsMigrated { get; set; }

            internal bool MigratePresets(Profile profile, AutoLootList active)
            {
                if (PresetsMigrated)
                    return false;

                string owner = profile.CharacterName ?? "Character";
                active.MainItemListId = profile.AutoLootSharedItemListId;
                active.IgnoreItemListId = profile.AutoLootIgnoreItemListId;
                foreach (var preset in Lists)
                {
                    preset.LootHumanCorpses = profile.AutoLootHumanCorpses;
                    bool wasActive = ReferenceEquals(preset, active);
                    if (wasActive && profile.AutoLootListsMigrated)
                        continue;

                    string name = $"{owner} Auto Loot - {preset.Name}";
                    preset.MainItemListId = GatheringListRules.Migrate(preset.MainItemListId, name,
                        (preset.Entries ?? []).Where(entry => entry != null).Select(GatheringListRules.From));
                }

                PresetsMigrated = true;
                return true;
            }

            /// <summary>Lives in the profile folder alongside the other per-character configs.</summary>
            protected override SettingsScope Scope => SettingsScope.Char;

            protected override string FileName => AutoLootFileName;

            protected override JsonTypeInfo<AutoLootData> TypeInfo => AutoLootJsonContext.Default.AutoLootData;
        }

        public class AutoLootConfigEntry
        {
            public string Name { get; set; } = "";
            public int Graphic { get; set; } = 0;
            public ushort Hue { get; set; } = ushort.MaxValue;
            [JsonConverter(typeof(RawStringConverter))]
            public string RegexSearch { get; set; } = string.Empty;
            public uint DestinationContainer { get; set; } = 0;
            public AutoLootPriority Priority { get; set; } = AutoLootPriority.Normal;
            /// <summary>
            /// Maximum number of matching items to keep in the destination container when looting
            /// this entry. Counts items already in the destination. 0 = no limit (loot all).
            /// </summary>
            public int MaxAmount { get; set; } = 0;
            private bool RegexMatch => !string.IsNullOrEmpty(RegexSearch);
            /// <summary>
            /// Do not set this manually.
            /// </summary>
            public string Uid { get; set; } = Guid.NewGuid().ToString();

            public bool Match(Item compareTo)
            {
                // There's an inherent type mismatch here - graphic is ushort but stored as int.
                // Additionally, new configs may have serialized -1 - current code does not allow this
                // but leaving in the -1 here for backwards compatability.
                //
                // The comparison to ushort.MaxValue may misclassify items with graphic 0xFFFF but honestly, good enough for now.
                if (Graphic != -1 && Graphic != ushort.MaxValue && Graphic != compareTo.Graphic)
                    return false;

                if (!HueCheck(compareTo.Hue))
                    return false;

                return !RegexMatch || RegexCheck(compareTo.World, compareTo);
            }

            private bool HueCheck(ushort value)
            {
                if (Hue == ushort.MaxValue) //Ignore hue.
                    return true;
                else if (Hue == value) //Hue must match, and it does
                    return true;
                else //Hue is not ignored, and does not match
                    return false;
            }

            private bool RegexCheck(World world, Item compareTo)
            {
                string search;

                if (compareTo.OPLName.NotNullNotEmpty())
                    search = compareTo.OPLName;
                else
                    search = compareTo.GetNormalizedName(false);

                if (compareTo.OPLData.NotNullNotEmpty())
                    search += compareTo.OPLData;

                return RegexHelper.IsMatch(RegexSearch, search, RegexOptions.Multiline);
            }

            public bool Equals(AutoLootConfigEntry other) => other.Graphic == Graphic && other.Hue == Hue && RegexSearch == other.RegexSearch;
        }
    }
}
