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
 * This program is distributed in the hope that it will be useful, but WITHOUT
 * ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS
 * FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace Radegast.Veles.Rendering;

/// <summary>
/// CPU (Skia) implementation of <see cref="ISingleObjectViewport"/> for the
/// single-object preview panels (HUD viewer, prim viewer). The Vulkan-backed
/// <see cref="VkViewportControl"/> needs Avalonia's Vulkan compositor
/// interop, which is unavailable when the UI itself is software-rendered
/// (e.g. headless/remote-desktop sessions on llvmpipe, where Avalonia's
/// Vulkan backend presents black frames). This viewport draws flat-shaded,
/// textured triangles with the painter's algorithm instead: no PBR, no
/// SSAO/shadows, no flexi/animesh skinning animation — but orbit, zoom and
/// face-touch picking work everywhere, which is what HUD inspection needs.
/// Selected via the VELES_SOFTWARE_VIEWPORT=1 environment variable.
/// </summary>
public sealed class SoftwareSingleObjectViewport : Control, ISingleObjectViewport
{
    private const int Stride = 12; // pos3 + normal3 + uv2 + tangent4

    private readonly object _gate = new();
    private PrimRenderSubmission? _submission;
    private readonly Dictionary<int, SKBitmap> _patchedAlbedo = new();
    private bool _disposed;

    private bool _dragging;
    private Point _lastPoint;
    private Point _pressPoint;

    public Camera3D Camera { get; } = new();

    public bool Wireframe { get; set; }
    public bool SsaoEnabled { get; set; }
    public bool ShowSky { get; set; }
    public SkySettings Sky { get; set; }

    public event Action<string>? InitFailed;
    public event Action<uint, int, FaceHitInfo>? FaceClicked;

    public SoftwareSingleObjectViewport()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    // ── ISingleObjectViewport ───────────────────────────────────────────────

    public void Submit(PrimRenderSubmission submission)
    {
        ReplaceSubmission(submission);
        if (submission.Faces.Length > 0)
            Camera.FrameBounds(submission.BoundsMin, submission.BoundsMax);
        InvalidateSafe();
    }

    public void SubmitFront(PrimRenderSubmission submission)
    {
        ReplaceSubmission(submission);
        if (submission.Faces.Length > 0)
            Camera.FrameBoundsFront(submission.BoundsMin, submission.BoundsMax);
        InvalidateSafe();
    }

    public void SubmitAvatarFront(PrimRenderSubmission submission) => SubmitFront(submission);

    public void ResetCamera()
    {
        var sub = _submission;
        if (sub != null && sub.Faces.Length > 0)
            Camera.FrameBounds(sub.BoundsMin, sub.BoundsMax);
        InvalidateSafe();
    }

    public void ResetCameraFront()
    {
        var sub = _submission;
        if (sub != null && sub.Faces.Length > 0)
            Camera.FrameBoundsFront(sub.BoundsMin, sub.BoundsMax);
        InvalidateSafe();
    }

    public void OrbitStep(float dyaw, float dpitch)
    {
        Camera.OrbitStep(dyaw, dpitch);
        InvalidateSafe();
    }

    public void ZoomStep(float delta)
    {
        Camera.Zoom(delta);
        InvalidateSafe();
    }

    public void PatchSubmissionTexture(SceneTexturePatch patch)
    {
        lock (_gate)
        {
            if (patch.Slot == TextureSlot.Albedo && patch.Bitmap != null)
            {
                // Builders stream patches DURING the build, before Submit —
                // queue them and apply to the incoming submission (mirrors
                // VkViewportControl's pending-patch queue). Applying them
                // straight to the dict and clearing that dict on Submit
                // (the previous behaviour) discarded every streamed texture.
                _pendingPatches.Add(patch);
                if (_submission != null)
                    DrainPendingPatchesLocked();
            }
            else
            {
                // Normal/specular/ORM/emissive slots are not approximated in
                // software mode; ownership still transferred to us.
                patch.Bitmap?.Dispose();
            }
        }
        InvalidateSafe();
    }

    private readonly List<SceneTexturePatch> _pendingPatches = new();

    private void DrainPendingPatchesLocked()
    {
        var sub = _submission;
        foreach (var patch in _pendingPatches)
        {
            if (patch.Bitmap == null) continue;
            if (sub == null || patch.FaceIndex < 0 || patch.FaceIndex >= sub.Faces.Length)
            {
                patch.Bitmap.Dispose();
                continue;
            }
            if (_patchedAlbedo.TryGetValue(patch.FaceIndex, out var old))
                old.Dispose();
            _patchedAlbedo[patch.FaceIndex] = patch.Bitmap;
        }
        _pendingPatches.Clear();
    }

    public void ScheduleVertexUpdate(int faceIndex, ReadOnlySpan<float> verts)
    {
        lock (_gate)
        {
            var sub = _submission;
            if (sub != null && faceIndex >= 0 && faceIndex < sub.Faces.Length)
                sub.Faces[faceIndex].Vertices = verts.ToArray();
        }
        InvalidateSafe();
    }

    public void ScheduleSkinCompute(VkSkinComputeJob job) { /* static pose in software mode */ }
    public void ScheduleFlexiCompute(VkFlexiComputeJob job) { /* static pose in software mode */ }

    public void ScheduleFaceTransformUpdate(int faceIndex, Matrix4x4 transform)
    {
        lock (_gate)
        {
            var sub = _submission;
            if (sub != null && faceIndex >= 0 && faceIndex < sub.Faces.Length)
                sub.Faces[faceIndex].Transform = transform;
        }
        InvalidateSafe();
    }

    // ── Submission lifetime ─────────────────────────────────────────────────

    private void ReplaceSubmission(PrimRenderSubmission submission)
    {
        lock (_gate)
        {
            var old = _submission;
            _submission = submission;

            // The incoming build's streamed patches (queued since the last
            // submit) are this submission's textures: drop the previous
            // build's patched set, then apply the queued ones.
            foreach (var bmp in _patchedAlbedo.Values)
                bmp.Dispose();
            _patchedAlbedo.Clear();
            DrainPendingPatchesLocked();

            if (old != null)
            {
                foreach (var face in old.Faces)
                    face.Texture?.Dispose();
            }
        }
    }

    private void DisposeSubmissionBitmaps(PrimRenderSubmission? sub)
    {
        if (sub != null)
        {
            foreach (var face in sub.Faces)
                face.Texture?.Dispose();
        }
        foreach (var bmp in _patchedAlbedo.Values)
            bmp.Dispose();
        _patchedAlbedo.Clear();
        foreach (var p in _pendingPatches)
            p.Bitmap?.Dispose();
        _pendingPatches.Clear();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            DisposeSubmissionBitmaps(_submission);
            _submission = null;
        }
    }

    private void InvalidateSafe()
    {
        if (Dispatcher.UIThread.CheckAccess())
            InvalidateVisual();
        else
            Dispatcher.UIThread.Post(InvalidateVisual);
    }

    // ── Pointer input: drag-orbit, wheel-zoom, click-to-touch ──────────────

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetCurrentPoint(this).Position;
        _dragging = true;
        _pressPoint = p;
        _lastPoint = p;
        e.Pointer.Capture(this);
        Focus();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        var p = e.GetCurrentPoint(this).Position;
        var dx = (float)(p.X - _lastPoint.X);
        var dy = (float)(p.Y - _lastPoint.Y);
        _lastPoint = p;
        if ((e.KeyModifiers & KeyModifiers.Control) != 0 && (e.KeyModifiers & KeyModifiers.Shift) != 0)
            Camera.PanDrag(dx, dy);
        else
            Camera.OrbitDrag(dx, dy);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        var p = e.GetCurrentPoint(this).Position;
        var moved = Math.Abs(p.X - _pressPoint.X) + Math.Abs(p.Y - _pressPoint.Y);
        if (moved < 6)
            TryPick(p);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Camera.Zoom((float)e.Delta.Y);
        InvalidateVisual();
        e.Handled = true;
    }

    // ── Rendering ───────────────────────────────────────────────────────────

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        PrimRenderSubmission? sub;
        Dictionary<int, SKBitmap> patched;
        lock (_gate)
        {
            sub = _submission;
            if (sub == null) return;
            patched = new Dictionary<int, SKBitmap>(_patchedAlbedo);
        }

        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var pxW = Math.Max(1, (int)Math.Round(Bounds.Width * scale));
        var pxH = Math.Max(1, (int)Math.Round(Bounds.Height * scale));

        using var bitmap = new SKBitmap(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            DrawScene(canvas, sub, patched, pxW, pxH);
        }

        var pixels = bitmap.GetPixelSpan().ToArray();
        // Avalonia 12's Bitmap copies the pixel data in this ctor, so the
        // pinned array only needs to live for the call.
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var avaloniaBitmap = new Avalonia.Media.Imaging.Bitmap(
                Avalonia.Platform.PixelFormat.Bgra8888,
                Avalonia.Platform.AlphaFormat.Premul,
                pin.AddrOfPinnedObject(),
                new PixelSize(pxW, pxH),
                new Avalonia.Vector(96, 96),
                bitmap.RowBytes);
            context.DrawImage(avaloniaBitmap, new Rect(Bounds.Size), new Rect(0, 0, pxW, pxH));
        }
        finally
        {
            pin.Free();
        }
    }

    private void DrawScene(SKCanvas canvas, PrimRenderSubmission sub, Dictionary<int, SKBitmap> patched, int w, int h)
    {
        // Studio-ish backdrop.
        using (var bgPaint = new SKPaint())
        {
            using var shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, h),
                [new SKColor(58, 58, 66), new SKColor(28, 28, 34)],
                [0f, 1f], SKShaderTileMode.Clamp);
            bgPaint.Shader = shader;
            canvas.DrawRect(0, 0, w, h, bgPaint);
        }

        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix((float)w / h);
        var viewProj = view * proj;
        var lightDir = Vector3.Normalize(new Vector3(-0.45f, -0.3f, 0.85f));

        var tris = new List<(float Depth, int FaceIdx, int TriIdx, bool Alpha)>(1024);

        // Pass 1: project everything, collect sortable triangles.
        var projected = new Dictionary<(int Face, int Tri), (Vector3[] Screen, Vector3[] World, Vector3[] Norm, Vector2[] Uv, float AvgViewZ)>();
        for (var fi = 0; fi < sub.Faces.Length; fi++)
        {
            var face = sub.Faces[fi];
            var verts = GetVerts(face);
            if (verts == null) continue;
            var model = face.Transform;

            for (var ti = 0; ti + 2 < face.Indices.Length; ti += 3)
            {
                var v = new Vector3[3];
                var n = new Vector3[3];
                var s = new Vector3[3];
                var uv = new Vector2[3];
                var viewZSum = 0f;
                var ok = true;
                for (var k = 0; k < 3; k++)
                {
                    var vi = face.Indices[ti + k] * Stride;
                    if (vi + 11 >= verts.Length) { ok = false; break; }
                    var local = new Vector3(verts[vi], verts[vi + 1], verts[vi + 2]);
                    var world4 = Vector4.Transform(new Vector4(local, 1f), model);
                    var world = new Vector3(world4.X, world4.Y, world4.Z);
                    var view4 = Vector4.Transform(new Vector4(world, 1f), view);
                    viewZSum += view4.Z;
                    var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
                    if (clip.W <= 0.01f) { ok = false; break; }
                    var ndcX = clip.X / clip.W;
                    var ndcY = clip.Y / clip.W;
                    s[k] = new Vector3((ndcX * 0.5f + 0.5f) * w, (1f - (ndcY * 0.5f + 0.5f)) * h, 0);
                    v[k] = world;
                    var ln = new Vector3(verts[vi + 3], verts[vi + 4], verts[vi + 5]);
                    var wn = Vector3.TransformNormal(ln, model);
                    n[k] = wn.LengthSquared() > 1e-12f ? Vector3.Normalize(wn) : Vector3.UnitZ;
                    uv[k] = new Vector2(verts[vi + 6], verts[vi + 7]);
                }
                if (!ok) continue;
                var avgViewZ = viewZSum / 3f;
                projected[(fi, ti)] = (s, v, n, uv, avgViewZ);
                tris.Add((avgViewZ, fi, ti, face.HasAlpha));
            }
            _ = patched;
        }

        // Painter's algorithm: opaque far-to-near first, then alpha far-to-near.
        tris.Sort(static (a, b) =>
        {
            var byPass = a.Alpha.CompareTo(b.Alpha);
            return byPass != 0 ? byPass : a.Depth.CompareTo(b.Depth);
        });

        var lightPos = lightDir;
        foreach (var t in tris)
        {
            if (!projected.TryGetValue((t.FaceIdx, t.TriIdx), out var tri)) continue;
            var face = sub.Faces[t.FaceIdx];
            var bitmap = patched.TryGetValue(t.FaceIdx, out var pb) ? pb : face.Texture;
            DrawTriangle(canvas, face, tri.Screen, tri.Norm, tri.Uv, bitmap, lightPos);
        }
    }

    private void DrawTriangle(SKCanvas canvas, PrimRenderFace face, Vector3[] s, Vector3[] n, Vector2[] uv, SKBitmap? bitmap, Vector3 lightDir)
    {
        using var path = new SKPath();
        path.MoveTo(s[0].X, s[0].Y);
        path.LineTo(s[1].X, s[1].Y);
        path.LineTo(s[2].X, s[2].Y);
        path.Close();

        // Average normal, flipped toward the viewer for two-sided lighting.
        var avgN = (n[0] + n[1] + n[2]) / 3f;
        if (avgN.LengthSquared() < 1e-12f) avgN = Vector3.UnitZ;
        avgN = Vector3.Normalize(avgN);
        var toCam = Vector3.Normalize(Camera.EyePosition - face.Transform.Translation);
        if (Vector3.Dot(avgN, toCam) < 0f) avgN = -avgN;

        var diffuse = Math.Max(0f, Vector3.Dot(avgN, lightDir));
        var light = face.Fullbright ? 1f : Math.Clamp(0.45f + 0.6f * diffuse + face.Glow * 0.35f, 0f, 1.4f);

        var tint = face.Color;
        byte Clamp255(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f);
        var shade = new SKColor(
            Clamp255(tint.X * light),
            Clamp255(tint.Y * light),
            Clamp255(tint.Z * light),
            Clamp255(tint.W));

        if (Wireframe)
        {
            using var paintWire = new SKPaint { Style = SKPaintStyle.Stroke, Color = new SKColor(190, 190, 200), StrokeWidth = 1f };
            canvas.DrawPath(path, paintWire);
            return;
        }

        if (bitmap == null)
        {
            using var paintSolid = new SKPaint { Color = shade };
            canvas.DrawPath(path, paintSolid);
            return;
        }

        // Map texture space (u, 1-v — bitmaps are top-down, UV origin bottom-left)
        // onto the screen triangle with an affine transform, clipped to the path.
        var q0 = new Vector2(uv[0].X, 1f - uv[0].Y);
        var q1 = new Vector2(uv[1].X, 1f - uv[1].Y);
        var q2 = new Vector2(uv[2].X, 1f - uv[2].Y);
        var det = (q1.X - q0.X) * (q2.Y - q0.Y) - (q2.X - q0.X) * (q1.Y - q0.Y);
        if (Math.Abs(det) < 1e-9f)
        {
            using var paintFlat = new SKPaint { Color = shade };
            canvas.DrawPath(path, paintFlat);
            return;
        }

        var e1x = q1.X - q0.X; var e1y = q1.Y - q0.Y;
        var e2x = q2.X - q0.X; var e2y = q2.Y - q0.Y;
        var p1x = s[1].X - s[0].X; var p1y = s[1].Y - s[0].Y;
        var p2x = s[2].X - s[0].X; var p2y = s[2].Y - s[0].Y;
        var invDet = 1f / det;
        var m11 = (p1x * e2y - p2x * e1y) * invDet;
        var m12 = (p2x * e1x - p1x * e2x) * invDet;
        var m21 = (p1y * e2y - p2y * e1y) * invDet;
        var m22 = (p2y * e1x - p1y * e2x) * invDet;
        var tx = s[0].X - (m11 * q0.X + m12 * q0.Y);
        var ty = s[0].Y - (m21 * q0.X + m22 * q0.Y);

        canvas.Save();
        canvas.ClipPath(path, SKClipOperation.Intersect, antialias: true);
        canvas.Concat(new SKMatrix
        {
            ScaleX = m11, SkewX = m12, TransX = tx,
            SkewY = m21, ScaleY = m22, TransY = ty,
            Persp0 = 0f, Persp1 = 0f, Persp2 = 1f,
        });
        using var paint = new SKPaint { Color = shade };
        canvas.DrawBitmap(bitmap, SKPoint.Empty,
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        canvas.Restore();
    }

    private static float[]? GetVerts(PrimRenderFace face) =>
        face.Vertices ?? face.PickerVertices;

    // ── Picking (face touch) ────────────────────────────────────────────────

    private void TryPick(Point point)
    {
        PrimRenderSubmission? sub;
        lock (_gate) sub = _submission;
        if (sub == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;

        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix((float)(Bounds.Width / Bounds.Height));
        if (!Matrix4x4.Invert(view * proj, out var invVP)) return;

        var ndcX = (float)(2.0 * point.X / Bounds.Width - 1.0);
        var ndcY = (float)(1.0 - 2.0 * point.Y / Bounds.Height);
        var nearH = Vector4.Transform(new Vector4(ndcX, ndcY, -1f, 1f), invVP);
        var farH = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), invVP);
        if (Math.Abs(nearH.W) < 1e-9f || Math.Abs(farH.W) < 1e-9f) return;
        var rayOrigin = new Vector3(nearH.X / nearH.W, nearH.Y / nearH.W, nearH.Z / nearH.W);
        var rayDir = Vector3.Normalize(new Vector3(farH.X / farH.W, farH.Y / farH.W, farH.Z / farH.W) - rayOrigin);

        var bestT = float.MaxValue;
        PrimRenderFace? bestFace = null;
        Vector3 bestPos = default, bestNormal = default, bestTangent = default;
        Vector2 bestUv = default;

        for (var fi = 0; fi < sub.Faces.Length; fi++)
        {
            var face = sub.Faces[fi];
            var verts = GetVerts(face);
            if (verts == null) continue;
            var pickerStride = face.Vertices != null ? Stride : 3;
            var hasNormals = face.Vertices != null;
            var model = face.Transform;

            for (var ti = 0; ti + 2 < face.Indices.Length; ti += 3)
            {
                var p = new Vector3[3];
                for (var k = 0; k < 3; k++)
                {
                    var vi = face.Indices[ti + k] * pickerStride;
                    if (vi + 2 >= verts.Length) { p = null!; break; }
                    var local = new Vector3(verts[vi], verts[vi + 1], verts[vi + 2]);
                    var w4 = Vector4.Transform(new Vector4(local, 1f), model);
                    p[k] = new Vector3(w4.X, w4.Y, w4.Z);
                }
                if (p == null) continue;

                var e1 = p[1] - p[0];
                var e2 = p[2] - p[0];
                var h = Vector3.Cross(rayDir, e2);
                var det = Vector3.Dot(e1, h);
                if (Math.Abs(det) < 1e-7f) continue;
                var invDet = 1f / det;
                var sv = rayOrigin - p[0];
                var u = Vector3.Dot(sv, h) * invDet;
                if (u < 0f || u > 1f) continue;
                var q = Vector3.Cross(sv, e1);
                var v = Vector3.Dot(rayDir, q) * invDet;
                if (v < 0f || u + v > 1f) continue;
                var t = Vector3.Dot(e2, q) * invDet;
                if (t < 0f || t >= bestT) continue;

                var w0 = 1f - u - v;
                Vector3 nrm = Vector3.UnitZ, tan = Vector3.UnitX;
                Vector2 uvw = default;
                if (hasNormals)
                {
                    var nAcc = Vector3.Zero;
                    var tAcc = Vector3.Zero;
                    var uvAcc = Vector2.Zero;
                    var weights = new[] { w0, u, v };
                    for (var k = 0; k < 3; k++)
                    {
                        var vi = face.Indices[ti + k] * Stride;
                        if (vi + 11 >= verts.Length) continue;
                        nAcc += new Vector3(verts[vi + 3], verts[vi + 4], verts[vi + 5]) * weights[k];
                        tAcc += new Vector3(verts[vi + 8], verts[vi + 9], verts[vi + 10]) * weights[k];
                        uvAcc += new Vector2(verts[vi + 6], verts[vi + 7]) * weights[k];
                    }
                    var wn = Vector3.TransformNormal(nAcc, model);
                    if (wn.LengthSquared() > 1e-12f) nrm = Vector3.Normalize(wn);
                    var wt = Vector3.TransformNormal(tAcc, model);
                    if (wt.LengthSquared() > 1e-12f) tan = Vector3.Normalize(wt);
                    uvw = uvAcc;
                }

                bestT = t;
                bestFace = face;
                bestPos = rayOrigin + rayDir * t;
                bestNormal = nrm;
                bestTangent = tan;
                bestUv = uvw;
            }
        }

        if (bestFace == null) return;

        var binormal = Vector3.Cross(bestNormal, bestTangent);
        if (binormal.LengthSquared() > 1e-12f)
            binormal = Vector3.Normalize(binormal);
        if (Vector3.Dot(binormal, Vector3.Cross(bestNormal, bestTangent)) < 0f)
            binormal = -binormal;

        var hit = new FaceHitInfo
        {
            UvCoord = new Vector3(bestUv.X, bestUv.Y, 0f),
            StCoord = new Vector3(bestUv.X, bestUv.Y, 0f),
            Position = bestPos,
            Normal = bestNormal,
            Binormal = binormal,
        };
        FaceClicked?.Invoke(bestFace.PrimLocalId, bestFace.FaceIndex, hit);
    }
}
