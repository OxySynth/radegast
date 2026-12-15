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
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using LibreMetaverse;
using Radegast.Veles.PluginApi;
using Veles.Plugin.SimpleBuilder.UI;

namespace Veles.Plugin.SimpleBuilder;

/// <summary>
/// Create-prim half of the legacy Radegast.Plugin.SimpleBuilder, ported to the
/// Veles plugin API. (The legacy edit/transform half already exists in the Veles
/// core Objects panel, so it is intentionally not re-ported here.)
///
/// Rez flow follows the legacy plugin: <c>ObjectManager.BuildBasicShape</c> +
/// <c>Client.Objects.AddPrim</c>, then name the new prim from its
/// <c>CreateSelected</c> object update (<c>Client.Objects.SetName</c>), with a
/// timeout — the same pattern Veles.Plugin.ImportExport uses for its rezzes.
/// </summary>
[VelesPlugin("SimpleBuilder",
    Description = "Create basic prims (box, sphere, torus, tube, prism, cylinder) in front of your avatar.",
    Author = "Sjofn LLC",
    Version = "1.0.0",
    Url = "https://radegast.life/")]
public sealed class SimpleBuilderPlugin : IVelesPlugin
{
    /// <summary>Default distance in front of the avatar, metres.</summary>
    internal const float DefaultDistance = 2f;

    /// <summary>Default prim size (all dimensions), metres — legacy default.</summary>
    internal const float DefaultSize = 0.5f;

    private static readonly TimeSpan RezTimeout = TimeSpan.FromSeconds(10);

    private IPluginContext _ctx = null!;
    private Window? _window;
    private TaskCompletionSource<Primitive?>? _rezInProgress;
    private bool _disposed;

    public void Attach(IPluginContext context)
    {
        _ctx = context;

        _ctx.RegisterCommand("buildprim", "Create a basic prim in front of your avatar",
            "buildprim <box|sphere|torus|tube|prism|cylinder> [size] [name...]",
            OnBuildPrimCommand);

        _ctx.AddMenuItem(new PluginMenuItemInfo("simplebuilder_open", "SimpleBuilder…", OpenWindow));

        _ctx.LogToChat("[SimpleBuilder] Plugin attached. Use 'buildprim <shape> [size]' or Plugins ▸ SimpleBuilder…");
    }

    public void Detach()
    {
        _ctx.UnregisterCommand("buildprim");
        _ctx.RemoveMenuItem("simplebuilder_open");

        var window = _window;
        _window = null;
        if (window != null)
            Dispatcher.UIThread.Post(() => window.Close());

        _ctx.LogToChat("[SimpleBuilder] Plugin detached.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }

    // ── Chat command ─────────────────────────────────────────────────

    private void OnBuildPrimCommand(string[] args, Action<string> writeLine)
    {
        if (args.Length == 0 || !TryParsePrimType(args[0], out var primType))
        {
            writeLine("Usage: buildprim <box|sphere|torus|tube|prism|cylinder> [size] [name...]");
            return;
        }

        var size = DefaultSize;
        var nameIndex = 1;
        if (args.Length > 1
            && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSize))
        {
            size = parsedSize;
            nameIndex = 2;
        }

        string? objectName = args.Length > nameIndex
            ? string.Join(" ", args[nameIndex..])
            : null;

        _ = ReportBuildAsync(primType, size, DefaultDistance, objectName, writeLine);
    }

    private async Task ReportBuildAsync(PrimType primType, float size, float distance,
        string? objectName, Action<string> writeLine)
    {
        var (success, message) = await BuildAndRezAsync(primType, size, distance, objectName);
        // Not-connected / validation failures already carry the "[SimpleBuilder]" prefix.
        writeLine(success ? $"[SimpleBuilder] {message}" : message);
    }

    internal static bool TryParsePrimType(string text, out PrimType primType)
    {
        PrimType? parsed = text.Trim().ToLowerInvariant() switch
        {
            "box"      => PrimType.Box,
            "sphere"   => PrimType.Sphere,
            "torus"    => PrimType.Torus,
            "tube"     => PrimType.Tube,
            "prism"    => PrimType.Prism,
            "cylinder" => PrimType.Cylinder,
            _          => null,
        };
        primType = parsed ?? default;
        return parsed != null;
    }

    // ── Window (modelled on Veles.Plugin.Macros) ─────────────────────

    private void OpenWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window != null)
            {
                _window.Activate();
                return;
            }

            var panel = new SimpleBuilderPanel(BuildAndRezAsync);
            var win = new Window
            {
                Title = "SimpleBuilder",
                Width = 340,
                Height = 380,
                Content = panel,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
            };
            win.Closed += (_, _) => _window = null;
            _window = win;
            win.Show();
        });
    }

    // ── Rez ──────────────────────────────────────────────────────────

    /// <summary>
    /// Builds a basic prim of <paramref name="primType"/> about
    /// <paramref name="distance"/> metres in front of the avatar, rotated to the
    /// avatar's facing, and names it. Returns (true, success message) or
    /// (false, "[SimpleBuilder] …" error message) — including when not logged in.
    /// </summary>
    internal async Task<(bool Success, string Message)> BuildAndRezAsync(
        PrimType primType, float size, float distance, string? objectName)
    {
        if (_disposed)
            return (false, "[SimpleBuilder] Plugin is not active.");

        if (!_ctx.Client.Network.Connected
            || _ctx.Client.Network.CurrentSim == null
            || _ctx.Client.Self.AgentID == UUID.Zero)
        {
            return (false, "[SimpleBuilder] Not connected — log in before building prims.");
        }

        if (!float.IsFinite(size) || size <= 0f)
            return (false, "[SimpleBuilder] Size must be a positive number.");
        if (!float.IsFinite(distance) || distance < 0f)
            return (false, "[SimpleBuilder] Distance must be zero or more.");

        // SL prims are 0.01–10 m per dimension.
        size = Math.Clamp(size, 0.01f, 10f);
        distance = Math.Clamp(distance, 0f, 20f);

        if (Interlocked.CompareExchange(ref _rezInProgress,
                new TaskCompletionSource<Primitive?>(TaskCreationOptions.RunContinuationsAsynchronously),
                null) != null)
        {
            return (false, "[SimpleBuilder] A prim build is already in progress — please wait.");
        }

        var rezDone = _rezInProgress!;
        var sim = _ctx.Client.Network.CurrentSim!;

        var name = string.IsNullOrWhiteSpace(objectName)
            ? $"SimpleBuilder {DateTime.Now:hhmmss}"
            : objectName.Trim();
        if (name.Length > 63) name = name[..63];

        // In front of the avatar: legacy offset along avatar facing.
        var bodyRotation = _ctx.Client.Self.Movement.BodyRotation;
        var rezPos = _ctx.Client.Self.SimPosition + new Vector3(distance, 0f, 0f) * bodyRotation;
        // Legacy parity: the prim itself is rezzed at identity rotation; only
        // the placement offset follows the avatar's facing (see above).
        var rezRotation = Quaternion.Identity;

        EventHandler<PrimEventArgs> onNewPrim = null!;
        onNewPrim = (_, e) =>
        {
            var prim = e.Prim;
            if ((prim.Flags & PrimFlags.CreateSelected) == 0) return; // not a prim we created

            try { _ctx.Client.Objects.SetName(sim, prim.LocalID, name); }
            catch { /* naming is best-effort; the prim itself was rezzed */ }

            _ctx.Client.Objects.ObjectUpdate -= onNewPrim;
            rezDone.TrySetResult(prim);
        };

        _ctx.Client.Objects.ObjectUpdate += onNewPrim;
        try
        {
            var primData = ObjectManager.BuildBasicShape(primType);
            _ctx.Client.Objects.AddPrim(sim, primData, UUID.Zero, rezPos, new Vector3(size), rezRotation);

            var completed = await Task.WhenAny(rezDone.Task, Task.Delay(RezTimeout));
            if (completed != rezDone.Task)
            {
                return (false, "[SimpleBuilder] Rez timed out — do you have build/rez rights here?");
            }

            return (true, $"Built '{name}' ({primType.ToString().ToLowerInvariant()}, {size:0.##}m) in front of you.");
        }
        catch (Exception ex)
        {
            return (false, $"[SimpleBuilder] Build failed: {ex.Message}");
        }
        finally
        {
            _ctx.Client.Objects.ObjectUpdate -= onNewPrim;
            Interlocked.CompareExchange(ref _rezInProgress, null, rezDone);
        }
    }
}
