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

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Radegast.Veles.Plugins;

public partial class PluginManagerWindow : Window
{
    public PluginManagerWindow()
    {
        InitializeComponent();
    }

    public PluginManagerWindow(PluginManagerViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private async void OnLoadPluginClick(object? sender, RoutedEventArgs e)
    {
        var files = await GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Select plugin assembly to load",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Plugin assemblies")
                    {
                        Patterns = ["*.dll"]
                    },
                    new FilePickerFileType("All files") { Patterns = ["*.*"] }
                ]
            });

        if (files is [var file] && DataContext is PluginManagerViewModel vm)
        {
            vm.LoadPlugin(file.Path.LocalPath);
        }
    }
}
