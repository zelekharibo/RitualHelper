using System.Collections.Generic;
using System.Windows.Forms;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace RitualHelper
{
    public class Settings : ISettings
    {
        public ToggleNode Enable { get; set; } = new(true);
        
        [Menu("Action Delay (ms)", "Delay between actions to simulate human behavior")]
        public RangeNode<int> ActionDelay { get; set; } = new(75, 10, 1000);

        [Menu("Random Delay (ms)", "Random delay added to action delay (0-100ms)")]
        public RangeNode<int> RandomDelay { get; set; } = new(25, 0, 100);

        [Menu("Cancel With Right Mouse Button", "Cancel operation on manual right-click")]
        public ToggleNode CancelWithRightClick { get; set; } = new(true);

        [Menu("Defer existing items", "Defer every item deferred in an earlier ritual, even if it matches no rule")]
        public ToggleNode DeferExistingItems { get; set; } = new(true);

        [Menu("Auto Confirm", "Click 'defer item' to commit the selection; when off, defer mode stays open for review")]
        public ToggleNode AutoConfirm { get; set; } = new(false);

        [Menu("Auto Pickup", "After confirming, ctrl+click wanted items that could not be deferred (requires Auto Confirm)")]
        public ToggleNode AutoPickup { get; set; } = new(false);

        [Menu("Auto Reroll", "Automatically click reroll button after confirm/pickup (requires Auto Confirm)")]
        public ToggleNode AutoReroll { get; set; } = new(false);

        public ToggleNode IncludeCurrencyItems { get; set; } = new(true);

        public RangeNode<float> MinCurrencyValue { get; set; } = new(1.0f, 0.01f, 50f);

        public ToggleNode IncludeRitualItems { get; set; } = new(true);

        public RangeNode<float> MinRitualValue { get; set; } = new(1.0f, 0.01f, 50f);

        public ToggleNode IncludeUniqueAccessories { get; set; } = new(true);

        public RangeNode<float> MinUniqueAccessoriesValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueArmour { get; set; } = new(true);

        public RangeNode<float> MinUniqueArmourValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueCharms { get; set; } = new(true);

        public RangeNode<float> MinUniqueCharmsValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueFlasks { get; set; } = new(true);

        public RangeNode<float> MinUniqueFlasksValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueIdols { get; set; } = new(true);

        public RangeNode<float> MinUniqueIdolsValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueJewels { get; set; } = new(true);

        public RangeNode<float> MinUniqueJewelsValue { get; set; } = new(5.0f, 0.01f, 500f);

        public ToggleNode IncludeUniqueWeapons { get; set; } = new(true);

        public RangeNode<float> MinUniqueWeaponsValue { get; set; } = new(5.0f, 0.01f, 500f);

        [Menu("Quick Edit Hotkey", "Hover an item in the ritual window and press to add it to, edit or remove it from the defer list")]
        public HotkeyNodeV2 QuickEditHotkey { get; set; } = new(Keys.F2);

        [Menu("Draw Debug Overlay", "Draw ritual item debug rectangles and labels")]
        public ToggleNode DrawDebugOverlay { get; set; } = new(false);

        public DeferGroup DeferGroup { get; set; } = new();

        public Dictionary<string, decimal> GetEnabledUniqueCategoryThresholds()
        {
            var thresholds = new Dictionary<string, decimal>();

            AddUniqueCategoryThreshold(thresholds, IncludeUniqueAccessories, MinUniqueAccessoriesValue, "accessory");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueArmour, MinUniqueArmourValue, "armour");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueCharms, MinUniqueCharmsValue, "charm");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueFlasks, MinUniqueFlasksValue, "flask");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueIdols, MinUniqueIdolsValue, "idol");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueJewels, MinUniqueJewelsValue, "jewel");
            AddUniqueCategoryThreshold(thresholds, IncludeUniqueWeapons, MinUniqueWeaponsValue, "weapon");

            return thresholds;
        }

        public bool TryGetStackableCategoryThreshold(string categoryKey, out decimal minValue)
        {
            minValue = 0m;

            return categoryKey switch
            {
                "currency" when IncludeCurrencyItems.Value => TryGetRangeValue(MinCurrencyValue, out minValue),
                "ritual" when IncludeRitualItems.Value => TryGetRangeValue(MinRitualValue, out minValue),
                _ => false
            };
        }

        public bool HasAnyAutomaticPricingRuleEnabled()
        {
            return IncludeCurrencyItems.Value ||
                   IncludeRitualItems.Value ||
                   IncludeUniqueAccessories.Value ||
                   IncludeUniqueArmour.Value ||
                   IncludeUniqueCharms.Value ||
                   IncludeUniqueFlasks.Value ||
                   IncludeUniqueIdols.Value ||
                   IncludeUniqueJewels.Value ||
                   IncludeUniqueWeapons.Value;
        }

        private static void AddUniqueCategoryThreshold(
            IDictionary<string, decimal> thresholds,
            ToggleNode? enabledNode,
            RangeNode<float>? minValueNode,
            string categoryApiId)
        {
            if (enabledNode?.Value != true || minValueNode == null)
            {
                return;
            }

            thresholds[categoryApiId] = (decimal)minValueNode.Value;
        }

        private static bool TryGetRangeValue(RangeNode<float>? node, out decimal value)
        {
            value = 0m;
            if (node == null)
            {
                return false;
            }

            value = (decimal)node.Value;
            return true;
        }
    }
}
