using System;
using System.Drawing;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using RitualHelper.Utils;

namespace RitualHelper
{
    // Small window, opened by the quick edit hotkey over a ritual item, to add that item to the defer list or to
    // edit / remove the rule that already matches it.
    internal sealed class QuickEditPopup
    {
        private const int DefaultPriority = 5;

        private bool _open;
        private bool _placePending;
        private Vector2 _position;
        private string _itemName = string.Empty;
        private int _stackSize = 1;
        private string? _stateLabel;
        private string? _autoMatchLabel;

        // the rule being edited; null while the item is not in the list (add mode)
        private DeferItem? _rule;
        private DeferItem _draft = new();

        public bool IsOpen => _open;

        // ItemVersion of the ritual item the popup was opened on
        public int ItemVersion { get; private set; }

        public void Open(DeferGroup group, int itemVersion, string itemName, int stackSize, string? stateLabel,
            string? autoMatchLabel, Vector2 position)
        {
            ItemVersion = itemVersion;
            _itemName = itemName;
            _stackSize = stackSize;
            _stateLabel = stateLabel;
            _autoMatchLabel = autoMatchLabel;
            _position = position;
            _placePending = true;
            _rule = FindRule(group, itemName);
            _draft = new DeferItem(itemName, DefaultPriority);
            _open = true;
        }

        public void Close()
        {
            _open = false;
            _rule = null;
        }

        // an exact name match wins over a rule whose name is only part of the item's name
        public static DeferItem? FindRule(DeferGroup group, string itemName)
        {
            var items = group.Items;
            return items.FirstOrDefault(item => string.Equals(item.Name, itemName, StringComparison.OrdinalIgnoreCase))
                   ?? items.FirstOrDefault(item => !string.IsNullOrEmpty(item.Name) &&
                                                   itemName.Contains(item.Name, StringComparison.OrdinalIgnoreCase));
        }

        public void Draw(DeferGroup group)
        {
            if (!_open)
            {
                return;
            }

            // the rule may have been deleted from the settings window meanwhile
            if (_rule != null && !group.Items.Contains(_rule))
            {
                _rule = null;
            }

            if (_placePending)
            {
                ImGui.SetNextWindowPos(_position, ImGuiCond.Always);
                _placePending = false;
            }

            var open = true;
            const ImGuiWindowFlags flags = ImGuiWindowFlags.AlwaysAutoResize |
                                           ImGuiWindowFlags.NoCollapse |
                                           ImGuiWindowFlags.NoSavedSettings;
            if (ImGui.Begin("Ritual Helper - Quick Edit###RitualHelperQuickEdit", ref open, flags))
            {
                DrawItemInfo();
                ImGui.Separator();

                if (_rule != null)
                {
                    DrawEditMode(group, _rule);
                }
                else
                {
                    DrawAddMode(group);
                }

                ImGui.Separator();
                if (ImGui.Button("Close") || ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    open = false;
                }
            }

            ImGui.End();

            if (!open)
            {
                Close();
            }
        }

        private void DrawItemInfo()
        {
            ImGui.Text(_itemName);
            if (_stackSize > 1)
            {
                ImGui.SameLine();
                ImGui.TextColored(Color.Cyan.ToVector4(), $"x{_stackSize}");
            }

            if (_stateLabel != null)
            {
                ImGui.TextDisabled(_stateLabel);
            }

            if (_rule == null && _autoMatchLabel != null)
            {
                ImGui.TextColored(Color.LightBlue.ToVector4(), _autoMatchLabel);
            }
        }

        private void DrawEditMode(DeferGroup group, DeferItem rule)
        {
            if (!string.Equals(rule.Name, _itemName, StringComparison.OrdinalIgnoreCase))
            {
                ImGui.TextColored(Color.Yellow.ToVector4(), $"matched by rule '{rule.Name}'");
            }

            var enabled = rule.Enabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                rule.Enabled = enabled;
            }

            DrawRuleFields(rule);

            ImGui.PushStyleColor(ImGuiCol.Button, Color.DarkRed.ToVector4());
            if (ImGui.Button("Remove from list"))
            {
                group.Items.Remove(rule);
                _draft = new DeferItem(rule.Name, rule.Priority, rule.MinStackSize);
                _rule = null;
            }

            ImGui.PopStyleColor();
        }

        private void DrawAddMode(DeferGroup group)
        {
            ImGui.TextDisabled("not in the defer list");
            DrawRuleFields(_draft);

            ImGui.PushStyleColor(ImGuiCol.Button, Color.DarkGreen.ToVector4());
            if (ImGui.Button("Add to list") && !string.IsNullOrWhiteSpace(_draft.Name))
            {
                _draft.Name = _draft.Name.Trim();
                group.Items.Add(_draft);
                _rule = _draft;
                _draft = new DeferItem(_itemName, DefaultPriority);
            }

            ImGui.PopStyleColor();
        }

        private static void DrawRuleFields(DeferItem rule)
        {
            ImGui.SetNextItemWidth(220);
            var name = rule.Name;
            if (ImGui.InputText("Name", ref name, 100))
            {
                rule.Name = name;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("matches every item whose name contains this text");
            }

            ImGui.SetNextItemWidth(220);
            var priority = rule.Priority;
            if (ImGui.SliderInt("Priority", ref priority, 1, 10))
            {
                rule.Priority = priority;
            }

            ImGui.SetNextItemWidth(220);
            var minStackSize = rule.MinStackSize;
            if (ImGui.InputInt("Min Stack Size", ref minStackSize))
            {
                rule.MinStackSize = Math.Max(1, minStackSize);
            }
        }
    }
}
