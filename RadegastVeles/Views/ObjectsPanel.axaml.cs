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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Radegast.Veles.ViewModels;

namespace Radegast.Veles.Views;

public partial class ObjectsPanel : UserControl
{
    private ObjectsViewModel? _vm;
    private readonly ListTypeAheadNavigator _listTypeAhead = new();

    public ObjectsPanel()
    {
        InitializeComponent();
    }

    private ObjectsViewModel? _shownVm;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        DataContextChanged += OnDataContextChangedWhileAttached;
        TrackShown(DataContext as ObjectsViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DataContextChanged -= OnDataContextChangedWhileAttached;
        TrackShown(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnDataContextChangedWhileAttached(object? sender, System.EventArgs e)
        => TrackShown(DataContext as ObjectsViewModel);

    private void TrackShown(ObjectsViewModel? vm)
    {
        if (ReferenceEquals(vm, _shownVm)) return;
        _shownVm?.PanelHidden();
        _shownVm = vm;
        _shownVm?.PanelShown();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        _vm = DataContext as ObjectsViewModel;
        if (_vm == null) return;

        var searchBox = this.FindControl<TextBox>("TxtObjectSearch");
        if (searchBox != null)
        {
            searchBox.KeyDown += SearchBox_KeyDown;
        }

        // First-letter navigation (#235): hand-rolled via the shared
        // ListTypeAheadNavigator (see InventoryPanel.axaml.cs) because
        // Avalonia's built-in TextSearch does not cycle on a repeated letter.
        // ObjectsPanel.axaml therefore sets IsTextSearchEnabled="False".
        var objectsList = this.FindControl<ListBox>("ObjectsList");
        if (objectsList != null)
        {
            // -= first: this panel has no OnUnloaded to balance the += (unlike
            // InventoryPanel), and OnLoaded can fire again when the panel is
            // re-attached on a tab switch — a duplicate subscription would
            // advance the type-ahead buffer twice per keystroke.
            objectsList.KeyDown -= ObjectsList_KeyDown;
            objectsList.KeyDown += ObjectsList_KeyDown;
        }
    }

    private void ObjectsList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm == null || sender is not ListBox lb) return;
        if (_listTypeAhead.TryHandle(lb, e, _vm.Objects,
                static item => (item as ObjectEntry)?.DisplayText))
            e.Handled = true;
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm != null)
        {
            _vm.RefreshCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ObjectsList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(null).Properties.IsRightButtonPressed) return;
        if (sender is not ListBox lb) return;

        // Ensure the item under the pointer is selected before the context menu fires.
        var source = e.Source as Control;
        while (source is not null)
        {
            if (source is ListBoxItem item)
            {
                lb.SelectedItem = item.DataContext;
                return;
            }
            source = source.Parent as Control;
        }
    }
}
