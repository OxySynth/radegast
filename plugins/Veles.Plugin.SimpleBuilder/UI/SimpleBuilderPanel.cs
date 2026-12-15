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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LibreMetaverse;

namespace Veles.Plugin.SimpleBuilder.UI;

/// <summary>
/// Create-prim panel: size / distance / optional name plus a button per basic
/// shape. Built entirely in code (like the Macros panel) to avoid AXAML
/// compilation dependencies on the host application. Clicking a button asks
/// the plugin to rez that prim in front of the avatar; results (including
/// "not connected") are reported in the status line.
/// </summary>
internal sealed class SimpleBuilderPanel : UserControl
{
    private readonly Func<PrimType, float, float, string?, Task<(bool Success, string Message)>> _build;

    private readonly TextBox _sizeBox = new() { Text = "0.5", PlaceholderText = "Size (m)" };
    private readonly TextBox _distanceBox = new() { Text = "2", PlaceholderText = "Distance (m)" };
    private readonly TextBox _nameBox = new() { PlaceholderText = "Object name (optional)" };
    private readonly TextBlock _status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly List<Button> _buttons = [];
    private bool _building;

    public SimpleBuilderPanel(
        Func<PrimType, float, float, string?, Task<(bool Success, string Message)>> build)
    {
        _build = build;

        // ── Shape buttons (2 columns x 3 rows) ─────────────────────
        var shapes = new[]
        {
            ("Box",      PrimType.Box),
            ("Sphere",   PrimType.Sphere),
            ("Cylinder", PrimType.Cylinder),
            ("Torus",    PrimType.Torus),
            ("Prism",    PrimType.Prism),
            ("Tube",     PrimType.Tube),
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            Margin = new Thickness(0, 8),
        };

        for (var i = 0; i < shapes.Length; i++)
        {
            var (label, primType) = shapes[i];
            var button = new Button
            {
                Content = label,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(4),
            };
            var captured = primType;
            button.Click += async (_, _) => await OnBuildClickedAsync(captured);
            _buttons.Add(button);

            Grid.SetRow(button, i / 2);
            Grid.SetColumn(button, i % 2);
            grid.Children.Add(button);
        }

        // ── Layout ─────────────────────────────────────────────────
        TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 6, 0, 2) };

        var root = new StackPanel { Margin = new Thickness(12), Spacing = 2 };
        root.Children.Add(new TextBlock
        {
            Text = "Click a shape to create it in front of your avatar. Requires build/rez permission on the land.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        root.Children.Add(Label("Size (m)"));
        root.Children.Add(_sizeBox);
        root.Children.Add(Label("Distance in front (m)"));
        root.Children.Add(_distanceBox);
        root.Children.Add(Label("Object name"));
        root.Children.Add(_nameBox);
        root.Children.Add(grid);
        root.Children.Add(_status);
        root.Children.Add(new TextBlock
        {
            Text = "Tip: edit the prim afterwards in the Objects panel.",
            Opacity = 0.65,
            FontSize = 11,
        });

        Content = root;
    }

    private async Task OnBuildClickedAsync(PrimType primType)
    {
        if (_building) return;

        if (!float.TryParse(_sizeBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var size)
            || size <= 0f)
        {
            SetStatus("[SimpleBuilder] Enter a positive size, e.g. 0.5");
            return;
        }

        if (!float.TryParse(_distanceBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var distance)
            || distance < 0f)
        {
            SetStatus("[SimpleBuilder] Enter a distance of 0 or more, e.g. 2");
            return;
        }

        var objectName = string.IsNullOrWhiteSpace(_nameBox.Text) ? null : _nameBox.Text.Trim();

        _building = true;
        SetButtonsEnabled(false);
        SetStatus($"Building {primType.ToString().ToLowerInvariant()}…");

        try
        {
            var (_, message) = await _build(primType, size, distance, objectName);
            SetStatus(message);
        }
        catch (Exception ex)
        {
            SetStatus($"[SimpleBuilder] Build failed: {ex.Message}");
        }
        finally
        {
            _building = false;
            SetButtonsEnabled(true);
        }
    }

    private void SetButtonsEnabled(bool enabled)
    {
        foreach (var button in _buttons)
            button.IsEnabled = enabled;
    }

    private void SetStatus(string text)
    {
        if (Dispatcher.UIThread.CheckAccess())
            _status.Text = text;
        else
            Dispatcher.UIThread.Post(() => _status.Text = text);
    }
}
