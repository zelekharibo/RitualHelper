using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.Shared;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.Models;
using ImGuiNET;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Nodes;

namespace RitualHelper
{
    public class RitualHelper : BaseSettingsPlugin<Settings>
    {
        private const float ButtonOffset = 20f;
        private const float DebugBorderThickness = 2f;
        private const float ButtonSize = 37f;
        private const int StartActionDelayMs = 100;
        private const int StateChangeTimeoutMs = 1000;
        private const string ImageName = "pick.png";
        private const int ExistingItemPriority = 0; // below every rule priority (1-10)

        private static readonly Random StaticRandom = new();
        private readonly ConcurrentDictionary<RectangleF, bool?> _mouseStateForRect = new();
        private NinjaPricerBridgeService? _apiService;
        private Vector2? _originalMousePosition;
        private Func<Entity, double>? _getNinjaEntityValue;
        private Func<BaseItemType, double>? _getNinjaBaseItemTypeValue;
        private Dictionary<string, List<string>>? _uniqueArtMapping;
        private int _isDeferRunning;
        private DateTime _nextPluginBridgeRetryAt = DateTime.MinValue;
        private bool _hasLoggedMissingPluginBridge;
        private readonly QuickEditPopup _quickEdit = new();

        // an item in the ritual window that matches a defer rule (manual or automatic pricing)
        private sealed record WantedItem(int Version, string Name, int Priority);

        private bool MoveCancellationRequested =>
            Settings.CancelWithRightClick && (Control.MouseButtons & MouseButtons.Right) != 0;

        private RitualWindow? RitualWindow => GameController.IngameState.IngameUi.RitualWindow;

        public override bool Initialise()
        {
            try
            {
                var imagePath = Path.Combine(DirectoryFullName, "images\\pick.png").Replace('\\', '/');
                Graphics.InitImage(imagePath, false);

                // ensure all defer items are properly loaded into memory
                EnsureDeferItemsLoaded();

                return true;
            }
            catch (Exception ex)
            {
                LogError($"Failed to initialize RitualHelper: {ex.Message}");
                return false;
            }
        }


        public override void DrawSettings()
        {
            DrawGeneralSettings();

            DrawUniqueCategorySettingsTable();

            ImGui.Separator();
            ImGui.Text("Defer Items");

            // defer group settings
            Settings.DeferGroup.DrawSettings();
        }

        private void DrawGeneralSettings()
        {
            DrawToggleSetting("Enable", Settings.Enable);
            DrawIntSliderSetting("Action Delay (ms)", Settings.ActionDelay);
            DrawIntSliderSetting("Random Delay (ms)", Settings.RandomDelay);
            DrawToggleSetting("Cancel With Right Mouse Button", Settings.CancelWithRightClick);
            DrawToggleSetting("Defer existing items", Settings.DeferExistingItems,
                "Defer every item that was deferred in an earlier ritual, even if it matches no rule (ranked below all rules)");
            DrawToggleSetting("Auto Confirm", Settings.AutoConfirm,
                "Click 'defer item' to commit the selection. When off, items are only selected and defer mode stays open for review");
            DrawToggleSetting("Auto Pickup", Settings.AutoPickup,
                "After confirming, ctrl+click wanted items that could not be deferred (requires Auto Confirm)");
            DrawToggleSetting("Auto Reroll", Settings.AutoReroll,
                "Click reroll after confirm/pickup (requires Auto Confirm)");
            DrawToggleSetting("Draw Debug Overlay", Settings.DrawDebugOverlay);

            DrawHotkeySetting("Quick Edit Hotkey", Settings.QuickEditHotkey);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("Hover an item in the ritual window and press to add it to, edit or remove it from the defer list");
            }
        }

        private void DrawUniqueCategorySettingsTable()
        {
            ImGui.Separator();
            ImGui.Text("Category Filters");

            if (!ImGui.BeginTable("UniqueCategoryFilters", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame))
            {
                return;
            }

            ImGui.TableSetupColumn("Category");
            ImGui.TableSetupColumn("Use");
            ImGui.TableSetupColumn("Min Ex");
            ImGui.TableHeadersRow();

            DrawUniqueCategoryRow("Currency", Settings.IncludeCurrencyItems, Settings.MinCurrencyValue);
            DrawUniqueCategoryRow("Ritual", Settings.IncludeRitualItems, Settings.MinRitualValue);
            DrawUniqueCategoryRow("Accessories", Settings.IncludeUniqueAccessories, Settings.MinUniqueAccessoriesValue);
            DrawUniqueCategoryRow("Armour", Settings.IncludeUniqueArmour, Settings.MinUniqueArmourValue);
            DrawUniqueCategoryRow("Charms", Settings.IncludeUniqueCharms, Settings.MinUniqueCharmsValue);
            DrawUniqueCategoryRow("Flasks", Settings.IncludeUniqueFlasks, Settings.MinUniqueFlasksValue);
            DrawUniqueCategoryRow("Idols", Settings.IncludeUniqueIdols, Settings.MinUniqueIdolsValue);
            DrawUniqueCategoryRow("Jewels", Settings.IncludeUniqueJewels, Settings.MinUniqueJewelsValue);
            DrawUniqueCategoryRow("Weapons", Settings.IncludeUniqueWeapons, Settings.MinUniqueWeaponsValue);

            ImGui.EndTable();
        }

        private static void DrawUniqueCategoryRow(string label, ExileCore2.Shared.Nodes.ToggleNode enabledNode, ExileCore2.Shared.Nodes.RangeNode<float> minValueNode)
        {
            ImGui.TableNextRow();

            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted(label);

            ImGui.TableSetColumnIndex(1);
            var enabled = enabledNode.Value;
            if (ImGui.Checkbox($"##unique_enabled_{label}", ref enabled))
            {
                enabledNode.Value = enabled;
            }

            ImGui.TableSetColumnIndex(2);
            if (!enabledNode.Value)
            {
                ImGui.BeginDisabled();
            }

            var minValue = minValueNode.Value;
            if (ImGui.DragFloat($"##unique_min_{label}", ref minValue, 0.1f, minValueNode.Min, minValueNode.Max, "%.2f"))
            {
                minValueNode.Value = Math.Clamp(minValue, minValueNode.Min, minValueNode.Max);
            }

            if (!enabledNode.Value)
            {
                ImGui.EndDisabled();
            }
        }

        private static void DrawToggleSetting(string label, ExileCore2.Shared.Nodes.ToggleNode node, string? tooltip = null)
        {
            var value = node.Value;
            if (ImGui.Checkbox(label, ref value))
            {
                node.Value = value;
            }

            if (tooltip != null && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(tooltip);
            }
        }

        private static void DrawHotkeySetting(string label, HotkeyNodeV2 node)
        {
            var key = FormatHotkey(node);
            node.DrawPickerButton(key == null ? $"{label}###{label}" : $"{label} [{key}]###{label}");
        }

        private static string? FormatHotkey(HotkeyNodeV2 node)
        {
            var value = node.Value;
            if (value == null)
            {
                return null;
            }

            if (value.Key != Keys.None)
            {
                return value.Key.ToString();
            }

            if (value.ControllerKey != HotkeyNodeV2.ControllerKey.None)
            {
                return value.ControllerModifierKey != HotkeyNodeV2.ControllerKey.None
                    ? $"{value.ControllerModifierKey}+{value.ControllerKey}"
                    : value.ControllerKey.ToString();
            }

            return null;
        }

        private static void DrawIntSliderSetting(string label, ExileCore2.Shared.Nodes.RangeNode<int> node)
        {
            var value = node.Value;
            if (ImGui.SliderInt(label, ref value, node.Min, node.Max))
            {
                node.Value = value;
            }
        }

        public override void Render()
        {
            if (!Settings.Enable) return;

            var ritualWindow = RitualWindow;
            if (ritualWindow?.IsVisible != true)
            {
                _quickEdit.Close();
                return;
            }

            if (Settings.DrawDebugOverlay.Value)
            {
                DrawRitualItemDebugOverlays(ritualWindow);
            }

            HandleQuickEdit(ritualWindow);

            var rerollElement = ritualWindow.RerollButton;
            if (rerollElement?.IsVisible != true)
            {
                return;
            }

            var rerollRect = rerollElement.GetClientRectCache;
            var rerollPos = rerollRect.TopLeft + GameController.Window.GetWindowRectangleTimeCache.TopLeft;
            var buttonY = rerollPos.Y + Math.Max(0, (rerollRect.Height - ButtonSize) / 2f);
            var buttonRect = new RectangleF(
                rerollPos.X - ButtonOffset - ButtonSize,
                buttonY,
                ButtonSize,
                ButtonSize);

            Graphics.DrawImage(ImageName, buttonRect);

            if (IsButtonPressed(buttonRect))
            {
                _ = StartDeferAsync();
            }
        }

        private void HandleQuickEdit(RitualWindow ritualWindow)
        {
            if (Settings.QuickEditHotkey.PressedOnce() && Volatile.Read(ref _isDeferRunning) == 0)
            {
                TryOpenQuickEdit(ritualWindow);
            }

            if (!_quickEdit.IsOpen)
            {
                return;
            }

            // mark the item the popup belongs to
            var element = FindItemElement(_quickEdit.ItemVersion);
            if (element == null)
            {
                // bought, or the window was rerolled
                _quickEdit.Close();
                return;
            }

            var windowOffset = GameController.Window.GetWindowRectangleTimeCache.TopLeft;
            var rect = element.GetClientRectCache;
            ImGui.GetForegroundDrawList().AddRect(
                rect.TopLeft + windowOffset,
                rect.BottomRight + windowOffset,
                ImGui.ColorConvertFloat4ToU32(new Vector4(0.3f, 0.8f, 1f, 1f)),
                0f,
                DebugBorderThickness,
                ImDrawFlags.None);

            _quickEdit.Draw(Settings.DeferGroup);
        }

        private void TryOpenQuickEdit(RitualWindow ritualWindow)
        {
            var windowOffset = GameController.Window.GetWindowRectangleTimeCache.TopLeft;
            var cursor = Input.MousePosition;
            var relativeCursor = new Vector2(cursor.X - windowOffset.X, cursor.Y - windowOffset.Y);

            var element = ritualWindow.Items?.FirstOrDefault(item =>
                item?.Item != null && item.GetClientRectCache.Contains(relativeCursor));
            if (element == null)
            {
                return;
            }

            try
            {
                var baseItemType = GameController.Files.BaseItemTypes.Translate(element.Item.Metadata);
                var itemName = GetItemMatchName(element.Item, baseItemType?.BaseName ?? element.Item.Metadata);
                var stackSize = element.Item.GetComponent<Stack>()?.Size ?? 1;

                var serverItem = GetServerItemsByVersion().GetValueOrDefault(element.ItemVersion);
                var stateLabel = serverItem?.State switch
                {
                    RitualServerDataItemState.Deferred => "deferred this ritual",
                    RitualServerDataItemState.DeferredBefore => "deferred before",
                    RitualServerDataItemState.DeferredLastChance => "last chance to defer",
                    _ => null
                };

                // what the price rules would do with it if it stays out of the list
                string? autoMatchLabel = null;
                if (Settings.HasAnyAutomaticPricingRuleEnabled() && EnsureApiServiceAvailable())
                {
                    var autoMatch = FindMatchingRuleCached(element.Item, Array.Empty<DeferItem>(), true, out _, out _);
                    if (autoMatch != null)
                    {
                        autoMatchLabel = $"deferred by price rules (p{autoMatch.Priority})";
                    }
                }

                var rect = element.GetClientRectCache;
                var position = new Vector2(rect.Right + windowOffset.X + 8f, rect.Top + windowOffset.Y);
                _quickEdit.Open(Settings.DeferGroup, element.ItemVersion, itemName, stackSize, stateLabel, autoMatchLabel, position);
            }
            catch (Exception ex)
            {
                LogError($"error opening quick edit: {ex.Message}");
            }
        }

        public override void Tick()
        {
            EnsurePluginBridgeMethods();
        }

        private void EnsurePluginBridgeMethods()
        {
            if (_getNinjaEntityValue != null && _getNinjaBaseItemTypeValue != null)
            {
                return;
            }

            if (DateTime.Now < _nextPluginBridgeRetryAt)
            {
                return;
            }

            _getNinjaEntityValue ??= GameController.PluginBridge.GetMethod<Func<Entity, double>>("NinjaPrice.GetValue");
            _getNinjaBaseItemTypeValue ??= GameController.PluginBridge.GetMethod<Func<BaseItemType, double>>("NinjaPrice.GetBaseItemTypeValue");

            if (_getNinjaEntityValue == null || _getNinjaBaseItemTypeValue == null)
            {
                _nextPluginBridgeRetryAt = DateTime.Now.AddSeconds(2);
            }
        }

        #region ritual server state

        // The ritual window's UI elements do not reliably show whether an item is deferred: every item carries a
        // SavedShopItemIcon child plus a varying number of frame overlays. The authoritative state lives in
        // ServerData.RitualState.Items, joined to the UI element by NormalInventoryItem.ItemVersion == Version.
        //   Available          - new this ritual
        //   Deferred           - deferred during this ritual (cannot be bought now)
        //   DeferredBefore     - deferred in an earlier ritual; can be bought, re-deferring may fail ("too cheap")
        //   DeferredLastChance - deferred before, then not re-deferred in recent rounds (e.g. not enough tribute);
        //                        if it is not deferred this time it will not reappear again, so it goes first among
        //                        items of equal priority
        private Dictionary<int, RitualServerDataItem> GetServerItemsByVersion()
        {
            var result = new Dictionary<int, RitualServerDataItem>();
            var items = GameController.IngameState.ServerData?.RitualState?.Items;
            if (items == null)
            {
                return result;
            }

            foreach (var item in items)
            {
                if (item != null)
                {
                    result.TryAdd(item.Version, item);
                }
            }

            return result;
        }

        private NormalInventoryItem? FindItemElement(int version)
        {
            return RitualWindow?.Items?.FirstOrDefault(item => item != null && item.ItemVersion == version);
        }

        private int GetTribute()
        {
            return GameController.IngameState.ServerData?.RitualState?.Tribute ?? 0;
        }

        private bool ShouldDeferItem(RitualServerDataItem? serverItem)
        {
            // no server data: fall back to treating the item as new
            if (serverItem == null)
            {
                return true;
            }

            if (serverItem.IsSelected)
            {
                // already selected for deferring: clicking again would deselect it
                return false;
            }

            return serverItem.State != RitualServerDataItemState.Deferred;
        }

        private static bool IsLastChance(RitualServerDataItem? serverItem)
        {
            return serverItem?.State == RitualServerDataItemState.DeferredLastChance;
        }

        private static bool IsExisting(RitualServerDataItem? serverItem)
        {
            return serverItem?.State is RitualServerDataItemState.DeferredBefore or RitualServerDataItemState.DeferredLastChance;
        }

        // 'Defer existing items': every item deferred in an earlier ritual is wanted, whether or not it matches a
        // rule. Items that match no rule rank below all rules.
        private void AddExistingItems(List<WantedItem> wantedItems)
        {
            if (!Settings.DeferExistingItems.Value)
            {
                return;
            }

            var serverItems = GetServerItemsByVersion();
            var wantedVersions = wantedItems.Select(item => item.Version).ToHashSet();
            var elements = RitualWindow?.Items?.ToList();
            if (elements == null) return;

            foreach (var element in elements)
            {
                if (element?.Item == null || wantedVersions.Contains(element.ItemVersion)) continue;
                if (!IsExisting(serverItems.GetValueOrDefault(element.ItemVersion))) continue;

                var baseName = GameController.Files.BaseItemTypes.Translate(element.Item.Metadata)?.BaseName ?? element.Item.Metadata;
                wantedItems.Add(new WantedItem(element.ItemVersion, GetItemMatchName(element.Item, baseName), ExistingItemPriority));
            }
        }

        #endregion

        #region item matching

        private DeferItem? FindMatchingRuleCached(Entity item, IReadOnlyList<DeferItem> activeItems, bool includeValuableUnlisted,
            out string itemMatchName, out string? status)
        {
            itemMatchName = string.Empty;
            status = null;

            var baseItemType = GameController.Files.BaseItemTypes.Translate(item.Metadata);
            if (baseItemType == null)
            {
                status = "unknown base";
                return null;
            }

            itemMatchName = GetItemMatchName(item, baseItemType.BaseName);
            var stackSize = item.GetComponent<Stack>()?.Size ?? 1;
            var matchName = itemMatchName;
            var matchingRules = activeItems
                .Where(rule => rule.Enabled &&
                               !string.IsNullOrEmpty(rule.Name) &&
                               matchName.Contains(rule.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var matchingItem = matchingRules.FirstOrDefault(rule => stackSize >= rule.MinStackSize);
            if (matchingItem != null)
            {
                return matchingItem;
            }

            if (matchingRules.Any())
            {
                status = $"stack {stackSize}/{matchingRules.Min(rule => rule.MinStackSize)}";
                return null;
            }

            if (!includeValuableUnlisted || _apiService == null)
            {
                return null;
            }

            var minCurrencyValue = Settings.TryGetStackableCategoryThreshold("currency", out var currencyValue) ? currencyValue : (decimal?)null;
            var minRitualValue = Settings.TryGetStackableCategoryThreshold("ritual", out var ritualValue) ? ritualValue : (decimal?)null;
            return _apiService.TryGetFallbackDeferItemCached(
                item,
                baseItemType,
                itemMatchName,
                stackSize,
                minCurrencyValue,
                minRitualValue,
                Settings.GetEnabledUniqueCategoryThresholds());
        }

        private async Task<List<WantedItem>> CollectWantedItemsAsync()
        {
            var result = new List<WantedItem>();
            var activeItems = Settings.DeferGroup.GetActiveItems();
            var includeValuableUnlisted =
                Settings.HasAnyAutomaticPricingRuleEnabled() &&
                EnsureApiServiceAvailable();
            if (!activeItems.Any() && !includeValuableUnlisted) return result;

            var uniqueCategoryThresholds = Settings.GetEnabledUniqueCategoryThresholds();
            var minCurrencyValue = Settings.TryGetStackableCategoryThreshold("currency", out var currencyValue) ? currencyValue : (decimal?)null;
            var minRitualValue = Settings.TryGetStackableCategoryThreshold("ritual", out var ritualValue) ? ritualValue : (decimal?)null;

            var elements = RitualWindow?.Items?.ToList();
            if (elements == null) return result;

            foreach (var element in elements)
            {
                if (MoveCancellationRequested) break;
                if (element?.Item == null) continue;

                try
                {
                    var baseItemType = GameController.Files.BaseItemTypes.Translate(element.Item.Metadata);
                    if (baseItemType == null)
                    {
                        LogError($"unable to resolve base item type for metadata '{element.Item.Metadata}'");
                        continue;
                    }

                    var itemMatchName = GetItemMatchName(element.Item, baseItemType.BaseName);
                    var stackSize = element.Item.GetComponent<Stack>()?.Size ?? 1;

                    var matchingItem = activeItems.FirstOrDefault(item => item.ShouldDefer(itemMatchName, stackSize));
                    if (matchingItem == null && includeValuableUnlisted && _apiService != null)
                    {
                        matchingItem = await _apiService.GetFallbackDeferItemAsync(
                            element.Item,
                            baseItemType,
                            itemMatchName,
                            stackSize,
                            minCurrencyValue,
                            minRitualValue,
                            uniqueCategoryThresholds);
                    }

                    if (matchingItem != null)
                    {
                        result.Add(new WantedItem(element.ItemVersion, itemMatchName, matchingItem.Priority));
                    }
                }
                catch (Exception ex)
                {
                    LogError($"error evaluating ritual item: {ex.Message}");
                }
            }

            return result
                .OrderByDescending(item => item.Priority)
                .ToList();
        }

        #endregion

        private void DrawRitualItemDebugOverlays(RitualWindow ritualWindow)
        {
            if (ritualWindow.Items == null) return;

            var activeItems = Settings.DeferGroup.GetActiveItems();
            var windowOffset = GameController.Window.GetWindowRectangleTimeCache.TopLeft;
            var drawList = ImGui.GetForegroundDrawList();
            var includeValuableUnlisted =
                Settings.HasAnyAutomaticPricingRuleEnabled() &&
                EnsureApiServiceAvailable();
            var serverItems = GetServerItemsByVersion();

            foreach (var element in ritualWindow.Items)
            {
                if (element?.Item == null)
                {
                    continue;
                }

                try
                {
                    var status = "ignore";
                    var color = new Vector4(0.6f, 0.6f, 0.6f, 1f);
                    var serverItem = serverItems.GetValueOrDefault(element.ItemVersion);
                    var stateLabel = serverItem?.State switch
                    {
                        RitualServerDataItemState.Deferred => "deferred",
                        RitualServerDataItemState.DeferredBefore => "existing",
                        RitualServerDataItemState.DeferredLastChance => "last chance",
                        _ => null
                    };

                    var matchingItem = FindMatchingRuleCached(element.Item, activeItems, includeValuableUnlisted, out _, out var ruleStatus);
                    int? priority = matchingItem?.Priority ??
                                    (Settings.DeferExistingItems.Value && IsExisting(serverItem) ? ExistingItemPriority : null);
                    if (priority != null)
                    {
                        if (serverItem?.State == RitualServerDataItemState.Deferred)
                        {
                            status = $"deferred p{priority}";
                            color = new Vector4(0.2f, 0.6f, 0.2f, 1f);
                        }
                        else if (ShouldDeferItem(serverItem))
                        {
                            var action = serverItem?.State switch
                            {
                                RitualServerDataItemState.DeferredBefore => "re-defer",
                                RitualServerDataItemState.DeferredLastChance => "last chance",
                                _ => "defer"
                            };
                            status = $"{action} p{priority}";
                            color = new Vector4(0.2f, 1f, 0.2f, 1f);
                        }
                        else if (serverItem?.IsSelected == true)
                        {
                            status = $"selected p{priority}";
                            color = new Vector4(0.2f, 1f, 0.2f, 1f);
                        }
                        else
                        {
                            status = $"pickup p{priority} ({stateLabel})";
                            color = new Vector4(1f, 0.5f, 0.1f, 1f);
                        }
                    }
                    else if (ruleStatus != null)
                    {
                        status = ruleStatus;
                        color = ruleStatus == "unknown base"
                            ? new Vector4(1f, 0.2f, 0.2f, 1f)
                            : new Vector4(1f, 0.85f, 0.2f, 1f);
                    }
                    else if (stateLabel != null)
                    {
                        status = stateLabel;
                    }

                    var rect = element.GetClientRectCache;
                    var topLeft = rect.TopLeft + windowOffset;
                    var bottomRight = rect.BottomRight + windowOffset;
                    var colorU32 = ImGui.ColorConvertFloat4ToU32(color);

                    drawList.AddRect(topLeft, bottomRight, colorU32, 0f, DebugBorderThickness, ImDrawFlags.None);
                    drawList.AddText(new Vector2(topLeft.X, topLeft.Y - 16f), colorU32, status);
                }
                catch (Exception ex)
                {
                    LogError($"error drawing ritual item debug overlay: {ex.Message}");
                }
            }
        }


        private int RandomDelay()
        {
            return StaticRandom.Next(Settings.RandomDelay);
        }

        private async Task<bool> WaitFor(Func<bool> condition, int timeoutMs = StateChangeTimeoutMs)
        {
            var timeoutAt = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < timeoutAt)
            {
                if (condition())
                {
                    return true;
                }

                await Task.Delay(25);
            }

            return condition();
        }

        private bool IsDeferring => RitualWindow?.IsDeferring == true;

        private async Task<bool> EnterDeferringPhase()
        {
            for (var attempt = 0; attempt < 5 && !IsDeferring; attempt++)
            {
                var deferToggle = RitualWindow?.DeferToggle;
                if (deferToggle?.IsVisible != true)
                {
                    await Task.Delay(50);
                    continue;
                }

                await ClickElement(deferToggle);
                if (await WaitFor(() => IsDeferring, 250))
                {
                    return true;
                }

                await Task.Delay(Settings.ActionDelay + RandomDelay());
            }

            return IsDeferring;
        }

        // clicks 'defer item', which commits every selected item and leaves defer mode
        private async Task CommitDeferringPhase()
        {
            for (var attempt = 0; attempt < 5 && IsDeferring; attempt++)
            {
                var primaryButton = RitualWindow?.PrimaryActionButton;
                if (primaryButton?.IsVisible != true)
                {
                    await Task.Delay(50);
                    continue;
                }

                await ClickElement(primaryButton);
                if (await WaitFor(() => !IsDeferring))
                {
                    return;
                }

                await Task.Delay(Settings.ActionDelay + RandomDelay());
            }
        }

        private async Task StartDeferAsync()
        {
            if (Interlocked.CompareExchange(ref _isDeferRunning, 1, 0) != 0)
            {
                return;
            }

            try
            {
                while (Control.MouseButtons == MouseButtons.Left)
                {
                    await Task.Delay(10);
                }

                await Task.Delay(StartActionDelayMs);
                if (Settings.HasAnyAutomaticPricingRuleEnabled())
                {
                    EnsureApiServiceAvailable();
                }

                var wantedItems = await CollectWantedItemsAsync();
                AddExistingItems(wantedItems);
                wantedItems = wantedItems.OrderByDescending(item => item.Priority).ToList();
                var serverItems = GetServerItemsByVersion();
                // highest priority first; within a priority, last-chance items before everything else, since
                // they are gone for good if tribute runs out before they are deferred
                var itemsToDefer = wantedItems
                    .Where(item => ShouldDeferItem(serverItems.GetValueOrDefault(item.Version)))
                    .OrderByDescending(item => item.Priority)
                    .ThenByDescending(item => IsLastChance(serverItems.GetValueOrDefault(item.Version)))
                    .ToList();

                if (itemsToDefer.Any() && !MoveCancellationRequested)
                {
                    if (!await EnterDeferringPhase())
                    {
                        LogError("failed to enter deferring phase");
                        return;
                    }

                    await SelectItemsForDeferring(itemsToDefer);
                }

                if (MoveCancellationRequested)
                {
                    return;
                }

                if (!Settings.AutoConfirm.Value)
                {
                    // leave the selection open so it can be reviewed and committed by hand
                    return;
                }

                if (IsDeferring)
                {
                    await CommitDeferringPhase();
                    if (IsDeferring)
                    {
                        LogError("failed to commit deferred items");
                        return;
                    }
                }

                if (Settings.AutoPickup.Value)
                {
                    await AutoPickup(wantedItems);
                }

                if (Settings.AutoReroll.Value && !MoveCancellationRequested)
                {
                    await AutoReroll();
                }
            }
            catch (Exception ex)
            {
                LogError($"error during defer process: {ex.Message}");
            }
            finally
            {
                await RestoreMousePosition();
                Interlocked.Exchange(ref _isDeferRunning, 0);
            }
        }

        private async Task SelectItemsForDeferring(IEnumerable<WantedItem> itemsToDefer)
        {
            foreach (var wanted in itemsToDefer)
            {
                if (MoveCancellationRequested || !IsDeferring)
                {
                    break;
                }

                try
                {
                    var element = FindItemElement(wanted.Version);
                    if (element == null)
                    {
                        continue;
                    }

                    await ClickElement(element);

                    // the game rejects some items (e.g. "too cheap to defer again"); they stay unselected and are
                    // picked up later by auto pickup instead
                    var selected = await WaitFor(
                        () => GetServerItemsByVersion().GetValueOrDefault(wanted.Version)?.IsSelected != false,
                        500);
                    if (!selected)
                    {
                        LogMessage($"could not defer '{wanted.Name}': {RitualWindow?.StatusText}");
                    }

                    await Task.Delay(Settings.ActionDelay + RandomDelay());
                }
                catch (Exception ex)
                {
                    LogError($"error selecting '{wanted.Name}' for deferring: {ex.Message}");
                }
            }
        }

        private string GetItemMatchName(Entity itemEntity, string fallbackName)
        {
            try
            {
                if (itemEntity.TryGetComponent<Mods>(out var mods))
                {
                    var uniqueName = mods.UniqueName?.Replace('\x2019', '\x27');
                    if (!string.IsNullOrWhiteSpace(uniqueName))
                    {
                        return uniqueName;
                    }

                    if (mods.ItemRarity == ItemRarity.Unique && !mods.Identified)
                    {
                        var artPath = itemEntity.GetComponent<RenderItem>()?.ResourcePath;
                        if (!string.IsNullOrWhiteSpace(artPath))
                        {
                            var mapping = GetUniqueArtMapping();
                            var candidate = mapping.GetValueOrDefault(artPath)?.FirstOrDefault();
                            if (!string.IsNullOrWhiteSpace(candidate))
                            {
                                return candidate.Replace('\x2019', '\x27');
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            return fallbackName;
        }

        private Dictionary<string, List<string>> GetUniqueArtMapping()
        {
            if (_uniqueArtMapping != null)
            {
                return _uniqueArtMapping;
            }

            try
            {
                GameController.Files.UniqueItemDescriptions.ReloadIfEmptyOrZero();

                _uniqueArtMapping = GameController.Files.ItemVisualIdentities.EntriesList
                    .Where(identity => identity.ArtPath != null)
                    .GroupJoin(
                        GameController.Files.UniqueItemDescriptions.EntriesList.Where(description => description.ItemVisualIdentity != null),
                        identity => identity,
                        description => description.ItemVisualIdentity,
                        (identity, descriptions) => new { identity.ArtPath, Descriptions = descriptions.ToList() })
                    .GroupBy(entry => entry.ArtPath, entry => entry.Descriptions)
                    .Select(group => new
                    {
                        ArtPath = group.Key,
                        Names = group.SelectMany(items => items)
                            .Select(item => item.UniqueName?.Text)
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .Select(name => name!)
                            .Distinct()
                            .ToList()
                    })
                    .Where(entry => entry.Names.Any())
                    .ToDictionary(entry => entry.ArtPath, entry => entry.Names);
            }
            catch (Exception ex)
            {
                LogError($"failed to build unique art mapping: {ex.Message}");
                _uniqueArtMapping = new Dictionary<string, List<string>>();
            }

            return _uniqueArtMapping;
        }

        private bool EnsureApiServiceAvailable()
        {
            if (_getNinjaEntityValue == null || _getNinjaBaseItemTypeValue == null)
            {
                if (!_hasLoggedMissingPluginBridge)
                {
                    LogError("NinjaPricer PluginBridge methods are unavailable");
                    _hasLoggedMissingPluginBridge = true;
                }

                return false;
            }

            _hasLoggedMissingPluginBridge = false;

            if (_apiService != null)
            {
                return true;
            }

            try
            {
                _apiService = new NinjaPricerBridgeService(
                    entity => _getNinjaEntityValue?.Invoke(entity),
                    baseItemType => _getNinjaBaseItemTypeValue?.Invoke(baseItemType),
                    FindBaseItemTypeByName,
                    null,
                    msg => LogError($"NinjaPricer: {msg}")
                );
                return true;
            }
            catch (Exception ex)
            {
                LogError($"failed to initialize NinjaPricer service: {ex.Message}");
                return false;
            }
        }

        private BaseItemType? FindBaseItemTypeByName(string baseName)
        {
            if (string.IsNullOrWhiteSpace(baseName))
            {
                return null;
            }

            return GameController.Files.BaseItemTypes.Contents.Values
                .FirstOrDefault(item => item != null &&
                                        string.Equals(item.BaseName, baseName, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsButtonPressed(RectangleF buttonRect)
        {
            var prevState = _mouseStateForRect.GetValueOrDefault(buttonRect);
            var cursorPos = Input.MousePosition;
            var windowOffset = GameController.Window.GetWindowRectangleTimeCache.TopLeft;
            var relativeCursorPos = new Vector2(cursorPos.X - windowOffset.X, cursorPos.Y - windowOffset.Y);

            var isHovered = buttonRect.Contains(relativeCursorPos);
            if (!isHovered)
            {
                _mouseStateForRect[buttonRect] = null;
                return false;
            }

            var isPressed = Control.MouseButtons == MouseButtons.Left;
            _mouseStateForRect[buttonRect] = isPressed;

            // button press detected on transition from not pressed to pressed
            return isPressed && prevState == false;
        }

        private void EnsureDeferItemsLoaded()
        {
            if (Settings?.DeferGroup?.Items == null) return;

            foreach (var item in Settings.DeferGroup.Items)
            {
                if (item != null)
                {
                    // ensure IsApiItem ToggleNode is initialized
                    if (item.IsApiItem == null)
                    {
                        item.IsApiItem = new ExileCore2.Shared.Nodes.ToggleNode(false);
                    }
                }
            }
        }

        private async Task ClickElement(Element element)
        {
            if (element == null)
            {
                LogError("attempted to click null element");
                return;
            }

            try
            {
                // capture original mouse position on first click
                if (!_originalMousePosition.HasValue)
                {
                    _originalMousePosition = Input.MousePosition;
                }

                var position = element.GetClientRectCache.Center +
                              GameController.Window.GetWindowRectangleTimeCache.TopLeft;
                Input.SetCursorPos(position);
                await Task.Delay(Settings.ActionDelay + RandomDelay());
                Input.Click(MouseButtons.Left);
                await Task.Delay(Settings.ActionDelay + RandomDelay());
            }
            catch (Exception ex)
            {
                LogError($"error clicking element: {ex.Message}");
            }
        }

        private async Task CtrlClickElement(Element element)
        {
            if (element == null)
            {
                LogError("attempted to ctrl+click null element");
                return;
            }

            try
            {
                if (!_originalMousePosition.HasValue)
                {
                    _originalMousePosition = Input.MousePosition;
                }

                var position = element.GetClientRectCache.Center +
                              GameController.Window.GetWindowRectangleTimeCache.TopLeft;
                Input.SetCursorPos(position);
                await Task.Delay(Settings.ActionDelay + RandomDelay());

                // hold ctrl and click
                Input.KeyDown(Keys.LControlKey);
                await Task.Delay(Settings.ActionDelay + RandomDelay());
                Input.Click(MouseButtons.Left);
                await Task.Delay(Settings.ActionDelay + RandomDelay());
                Input.KeyUp(Keys.LControlKey);
            }
            catch (Exception ex)
            {
                Input.KeyUp(Keys.LControlKey);
                LogError($"error ctrl+clicking element: {ex.Message}");
            }
        }

        // buys wanted items that are not deferred: ones the game refused to defer again (or that tribute ran out
        // for), and existing items when 'Defer existing items' is off. Successfully deferred items are left alone.
        private async Task AutoPickup(IReadOnlyCollection<WantedItem> wantedItems)
        {
            try
            {
                if (wantedItems.Count == 0)
                {
                    return;
                }

                // wait a moment for the server state to update after committing
                await Task.Delay(Settings.ActionDelay + RandomDelay());

                foreach (var wanted in wantedItems)
                {
                    if (MoveCancellationRequested)
                    {
                        break;
                    }

                    var serverItem = GetServerItemsByVersion().GetValueOrDefault(wanted.Version);
                    if (serverItem == null || serverItem.State == RitualServerDataItemState.Deferred)
                    {
                        continue;
                    }

                    var tribute = GetTribute();
                    if (serverItem.Price > tribute)
                    {
                        LogMessage($"not enough tribute to pick up '{wanted.Name}' ({serverItem.Price} > {tribute})");
                        continue;
                    }

                    // re-resolve the element: the window can re-layout after each purchase
                    var element = FindItemElement(wanted.Version);
                    if (element == null)
                    {
                        continue;
                    }

                    try
                    {
                        await CtrlClickElement(element);
                        await WaitFor(() => FindItemElement(wanted.Version) == null, 500);
                        await Task.Delay(Settings.ActionDelay + RandomDelay());
                    }
                    catch (Exception ex)
                    {
                        LogError($"error during auto pickup of '{wanted.Name}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LogError($"error during auto pickup: {ex.Message}");
            }
        }

        private async Task AutoReroll()
        {
            try
            {
                // wait a moment for the UI to update
                await Task.Delay(Settings.ActionDelay + RandomDelay());

                var rerollElement = RitualWindow?.RerollButton;
                if (rerollElement?.IsVisible == true)
                {
                    await ClickElement(rerollElement);
                    await Task.Delay(Settings.ActionDelay + RandomDelay());
                }
            }
            catch (Exception ex)
            {
                LogError($"error during auto reroll: {ex.Message}");
            }
        }

        private async Task RestoreMousePosition()
        {
            if (_originalMousePosition.HasValue)
            {
                try
                {
                    Input.SetCursorPos(_originalMousePosition.Value);
                    _originalMousePosition = null; // reset for next operation
                    await Task.Delay(Settings.ActionDelay + RandomDelay());
                }
                catch (Exception ex)
                {
                    LogError($"error restoring mouse position: {ex.Message}");
                }
            }
        }

        public override void OnPluginDestroyForHotReload()
        {
            base.OnPluginDestroyForHotReload();
            _apiService?.Dispose();
        }
    }
}
