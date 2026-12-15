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
using System.IO;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Radegast.Veles.ViewModels;
using SkiaSharp;

namespace Radegast.Veles.Views;

public partial class TextureViewerPanel : UserControl
{
    private TextureViewerViewModel? _vm;

    public event EventHandler? DetachRequested;
    public event EventHandler? CloseRequested;

    public TextureViewerPanel()
    {
        InitializeComponent();
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        _vm = DataContext as TextureViewerViewModel;
        if (_vm == null) return;

        _vm.SaveToFileRequested += OnSaveToFileRequested;
        _vm.CopyUuidRequested += OnCopyUuidRequested;

        var btnDetach = this.FindControl<Button>("BtnDetach");
        if (btnDetach != null) btnDetach.Click += (_, _) => DetachRequested?.Invoke(this, EventArgs.Empty);

        var btnClose = this.FindControl<Button>("BtnClose");
        if (btnClose != null) btnClose.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        if (_vm != null) _vm.SaveToFileRequested -= OnSaveToFileRequested;
        if (_vm != null) _vm.CopyUuidRequested -= OnCopyUuidRequested;
        _vm?.Dispose();
    }

    private async void OnSaveToFileRequested(object? sender, EventArgs e)
    {
        if (_vm?.TextureBitmap == null) return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Texture",
            SuggestedFileName = _vm.TextureName + ".png",
            FileTypeChoices =
            [
                new FilePickerFileType("PNG Image") { Patterns = ["*.png"] },
                new FilePickerFileType("JPEG Image") { Patterns = ["*.jpg", "*.jpeg"] },
                new FilePickerFileType("BMP Image") { Patterns = ["*.bmp"] }
            ]
        });

        if (file == null) return;

        try
        {
            await using var stream = await file.OpenWriteAsync();
            // Format follows the chosen file's extension (the picker appends the selected
            // type's extension when the user types none), not the picker's type choice.
            // No TGA: SKEncodedImageFormat has no Tga member in the referenced SkiaSharp.
            var ext = Path.GetExtension(file.Path.LocalPath);
            if (string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase))
                SaveAsBmp(_vm.TextureBitmap, stream);
            else if (string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
                _vm.TextureBitmap.Save(stream, Avalonia.Media.Imaging.JpegBitmapEncoderOptions.Default);
            else
                _vm.TextureBitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            _vm.StatusText = $"Saved {Path.GetFileName(file.Path.LocalPath)}.";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"Save failed: {ex.Message}";
        }
    }

    private static void SaveAsBmp(Avalonia.Media.Imaging.Bitmap bitmap, Stream stream)
    {
        // Avalonia's Bitmap.Save only offers PNG/JPEG encoder options (no BMP), so
        // round-trip through PNG into SkiaSharp's BMP encoder -- the same
        // SKBitmap.Encode(SKEncodedImageFormat...) pattern as UploadImageViewModel.
        using var png = new MemoryStream();
        bitmap.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        png.Position = 0;
        using var skBitmap = SKBitmap.Decode(png)
            ?? throw new InvalidOperationException("Failed to decode texture for BMP export.");
        using var encoded = skBitmap.Encode(SKEncodedImageFormat.Bmp, 100)
            ?? throw new InvalidOperationException("Failed to encode texture as BMP.");
        var bytes = encoded.ToArray();
        stream.Write(bytes, 0, bytes.Length);
    }

    private async void OnCopyUuidRequested(object? sender, EventArgs e)
    {
        if (_vm == null) return;

        // Same clipboard pattern as ChatPanel/AboutWindow: TopLevel clipboard + SetTextAsync.
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null)
        {
            _vm.StatusText = "Clipboard unavailable.";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(_vm.AssetIdText);
            _vm.StatusText = "UUID copied to clipboard.";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"Copy UUID failed: {ex.Message}";
        }
    }
}
