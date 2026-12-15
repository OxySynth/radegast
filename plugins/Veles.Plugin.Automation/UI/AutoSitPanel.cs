/*
 * Radegast Metaverse Client
 * Copyright (c) 2026, Sjofn LLC
 * All rights reserved.
 *
 * Radegast is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Lesser General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Layout;
using LibreMetaverse;
using Radegast.Veles.PluginApi;

namespace Veles.Plugin.Automation.UI;

/// <summary>
/// Preference-tab panel for AutoSit. Built entirely in code to avoid AXAML
/// compilation dependencies on the host application.
/// Edits a working copy of the target list; the owning plugin applies it
/// (via the core AutoSit API) when the preferences dialog is confirmed.
/// </summary>
internal sealed class AutoSitPanel : UserControl
{
    private readonly CheckBox _enabledBox;
    private readonly TextBox _targetBox;
    private readonly TextBox _targetNameBox;
    private readonly StackPanel _targetsPanel;
    private readonly List<(UUID Id, string Name)> _workingTargets;

    public AutoSitPanel(IPluginContext ctx, bool enabled, IReadOnlyList<(UUID Id, string Name)> targets)
    {
        _workingTargets = new List<(UUID Id, string Name)>(targets);

        _enabledBox = new CheckBox
        {
            Content = "Automatically sit when standing",
            IsChecked = enabled,
        };

        _targetBox = new TextBox
        {
            PlaceholderText = "Object UUID",
        };

        _targetNameBox = new TextBox
        {
            PlaceholderText = "(name, optional)",
        };

        _targetsPanel = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 4,
        };

        var useSeatButton = new Button { Content = "Use current seat" };
        useSeatButton.Click += (_, _) =>
        {
            var sittingOn = ctx.Client.Self.SittingOn;
            if (sittingOn == 0)
            {
                ctx.LogToChat("[AutoSit] You aren't sitting on anything right now.");
                return;
            }

            var sim = ctx.Client.Network.CurrentSim;
            if (sim != null && sim.ObjectsPrimitives.TryGetValue(sittingOn, out var prim))
            {
                AddTarget(prim.ID, prim.Properties?.Name ?? "(unnamed)");
            }
            else
            {
                ctx.LogToChat("[AutoSit] Couldn't resolve the seat object yet — try again in a moment.");
            }
        };

        var addButton = new Button { Content = "Add target" };
        addButton.Click += (_, _) =>
        {
            if (!UUID.TryParse(_targetBox.Text ?? string.Empty, out var id) || id == UUID.Zero)
            {
                ctx.LogToChat("[AutoSit] Enter a valid object UUID first.");
                return;
            }

            AddTarget(id, _targetNameBox.Text ?? string.Empty);
            _targetBox.Text = string.Empty;
            _targetNameBox.Text = string.Empty;
        };

        var targetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        targetRow.Children.Add(_targetBox);
        targetRow.Children.Add(useSeatButton);
        targetRow.Children.Add(addButton);

        var root = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 8,
            Margin = new Avalonia.Thickness(8),
        };
        root.Children.Add(_enabledBox);
        root.Children.Add(new TextBlock { Text = "Target objects:" });
        root.Children.Add(_targetsPanel);
        root.Children.Add(new TextBlock { Text = "Object UUID:" });
        root.Children.Add(targetRow);
        root.Children.Add(new TextBlock { Text = "Target name:" });
        root.Children.Add(_targetNameBox);
        root.Children.Add(new TextBlock
        {
            Text = "Sit on an object you want first, then click \"Use current seat\" to add it — " +
                   "or type its UUID, press \"Add target\", and use the × buttons to remove targets. " +
                   "When standing, AutoSit sits on the first listed target present in the current region.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Opacity = 0.75,
            FontSize = 11,
        });

        Content = root;
        RebuildTargetsList();
    }

    private void AddTarget(UUID id, string name)
    {
        int index = _workingTargets.FindIndex(t => t.Id == id);
        if (index >= 0)
        {
            if (!string.IsNullOrEmpty(name))
                _workingTargets[index] = (id, name);
        }
        else
        {
            _workingTargets.Add((id, name ?? string.Empty));
        }
        RebuildTargetsList();
    }

    private void RebuildTargetsList()
    {
        _targetsPanel.Children.Clear();
        if (_workingTargets.Count == 0)
        {
            _targetsPanel.Children.Add(new TextBlock
            {
                Text = "(no targets)",
                Opacity = 0.75,
            });
            return;
        }

        foreach (var target in _workingTargets)
        {
            var removeButton = new Button { Content = "×" };
            removeButton.Click += (_, _) =>
            {
                _workingTargets.RemoveAll(t => t.Id == target.Id);
                RebuildTargetsList();
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(target.Name) ? target.Id.ToString() : $"{target.Name} ({target.Id})",
            });
            row.Children.Add(removeButton);
            _targetsPanel.Children.Add(row);
        }
    }

    public bool Enabled => _enabledBox.IsChecked == true;

    /// <summary>The working (not yet applied) target list.</summary>
    public IReadOnlyList<(UUID Id, string Name)> Targets => new List<(UUID Id, string Name)>(_workingTargets);
}
