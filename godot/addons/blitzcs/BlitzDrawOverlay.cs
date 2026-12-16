#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Godot;

namespace BlitzCS.GodotHost;

internal enum BlitzDrawOpKind : byte
{
    Clear,
    Rect,
    Line,
    Oval,
    Plot,
    Text,
    DrawImage,
    DrawBlock,
    DrawImageRect,
    DrawBlockRect,
    DrawTriangles
}

internal sealed class BlitzImageRecord
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int HandleX { get; set; }
    public int HandleY { get; set; }
    public BlitzPixelBuffer[] Frames { get; }

    public BlitzImageRecord(int width, int height, BlitzPixelBuffer[] frames, int handleX = 0, int handleY = 0)
    {
        Width = width;
        Height = height;
        Frames = frames;
        HandleX = handleX;
        HandleY = handleY;
    }

    public void DisposeTextures()
    {
        for (int i = 0; i < Frames.Length; i++)
            Frames[i].DisposeTextures();
    }
}

internal sealed class BlitzOverlayTriangles
{
    public required Vector2[] Points { get; init; }
    public required Godot.Color[] Colors { get; init; }
    public required Vector2[] Uvs { get; init; }
    public BlitzPixelBuffer? Texture { get; init; }
    public Vector3 Additive { get; init; }
    public int BlendMode { get; init; } = 1; // 1=mix, 2=multiply, 3=add
}

internal readonly struct BlitzDrawOp
{
    public readonly BlitzDrawOpKind Kind;
    public readonly int A, B, C, D, E, F;
    public readonly byte R, G, Bl;
    public readonly string? Text;
    public readonly BlitzFontRecord? Font;
    public readonly BlitzPixelBuffer? Buffer;
    public readonly BlitzOverlayTriangles? Triangles;
    public readonly Texture2D? TextureOverride;

    public int BlendMode => Kind == BlitzDrawOpKind.DrawTriangles && Triangles != null ? Triangles.BlendMode : 1;

    private BlitzDrawOp(
        BlitzDrawOpKind kind,
        int a, int b, int c, int d, int e, int f,
        byte r, byte g, byte bl,
        string? text,
        BlitzFontRecord? font,
        BlitzPixelBuffer? buffer,
        BlitzOverlayTriangles? triangles, Texture2D? textureOverride = null)
    {
        Kind = kind;
        A = a; B = b; C = c; D = d; E = e; F = f;
        R = r; G = g; Bl = bl;
        Text = text;
        Font = font;
        Buffer = buffer;
        Triangles = triangles;
        TextureOverride = textureOverride;
    }

    public BlitzDrawOp SnapshotTexture(Texture2D texture) => new(
        Kind, A, B, C, D, E, F, R, G, Bl, Text, Font, Buffer, Triangles, texture);

    public static BlitzDrawOp Clear(byte r, byte g, byte b) =>
        new(BlitzDrawOpKind.Clear, 0, 0, 0, 0, 0, 0, r, g, b, null, null, null, null);

    public static BlitzDrawOp Rect(int x, int y, int width, int height, int solid, byte r, byte g, byte b) =>
        new(BlitzDrawOpKind.Rect, x, y, width, height, solid, 0, r, g, b, null, null, null, null);

    public static BlitzDrawOp Line(int x1, int y1, int x2, int y2, byte r, byte g, byte b) =>
        new(BlitzDrawOpKind.Line, x1, y1, x2, y2, 0, 0, r, g, b, null, null, null, null);

    public static BlitzDrawOp Oval(int x, int y, int width, int height, int solid, byte r, byte g, byte b) =>
        new(BlitzDrawOpKind.Oval, x, y, width, height, solid, 0, r, g, b, null, null, null, null);

    public static BlitzDrawOp Plot(int x, int y, byte r, byte g, byte b) =>
        new(BlitzDrawOpKind.Plot, x, y, 0, 0, 0, 0, r, g, b, null, null, null, null);

    public static BlitzDrawOp TextOp(int x, int y, string text, int centreX, int centreY, byte r, byte g, byte b, BlitzFontRecord font) =>
        new(BlitzDrawOpKind.Text, x, y, centreX, centreY, 0, 0, r, g, b, text, font, null, null);

    public static BlitzDrawOp DrawImageOp(BlitzPixelBuffer buffer, int x, int y, bool opaque) =>
        new(opaque ? BlitzDrawOpKind.DrawBlock : BlitzDrawOpKind.DrawImage, x, y, 0, 0, 0, 0, 255, 255, 255, null, null, buffer, null);

    public static BlitzDrawOp DrawImageRectOp(BlitzPixelBuffer buffer, int x, int y, int sx, int sy, int sw, int sh, bool opaque) =>
        new(opaque ? BlitzDrawOpKind.DrawBlockRect : BlitzDrawOpKind.DrawImageRect, x, y, sx, sy, sw, sh, 255, 255, 255, null, null, buffer, null);

    public static BlitzDrawOp TrianglesOp(BlitzOverlayTriangles triangles) =>
        new(BlitzDrawOpKind.DrawTriangles, 0, 0, 0, 0, 0, 0, 255, 255, 255, null, null, null, triangles);
}

/// <summary>Draws one contiguous blend-mode run (Mix, Multiply, or Add) inside a BlitzDrawOverlay.</summary>
public partial class BlitzDrawBatchNode : Node2D
{
    private List<BlitzDrawOp>? _commands;
    private int _start;
    private int _count;

    internal void SetSlice(List<BlitzDrawOp>? commands, int start, int count)
    {
        _commands = commands;
        _start = start;
        _count = count;
        Visible = commands != null && count > 0;
        QueueRedraw();
    }

    public override void _Draw()
    {
        List<BlitzDrawOp>? commands = _commands;
        if (commands == null || _count <= 0) return;
        int end = Math.Min(_start + _count, commands.Count);

        for (int i = _start; i < end; i++)
        {
            BlitzDrawOp op = commands[i];
            switch (op.Kind)
            {
                case BlitzDrawOpKind.Clear:
                {
                    Vector2 viewportSize = GetViewportRect().Size;
                    if (viewportSize.X > 0f && viewportSize.Y > 0f)
                        DrawRect(new Rect2(Vector2.Zero, viewportSize), ToColor(op.R, op.G, op.Bl), filled: true);
                    break;
                }
                case BlitzDrawOpKind.Rect:
                {
                    int x = op.A, y = op.B, w = op.C, h = op.D;
                    if (w <= 0 || h <= 0) break;
                    Godot.Color color = ToColor(op.R, op.G, op.Bl);
                    if (op.E != 0 || w <= 2 || h <= 2)
                        DrawRect(new Rect2(x, y, w, h), color, filled: true);
                    else
                    {
                        DrawRect(new Rect2(x, y, w, 1f), color, filled: true);
                        DrawRect(new Rect2(x, y + h - 1, w, 1f), color, filled: true);
                        DrawRect(new Rect2(x, y + 1, 1f, h - 2), color, filled: true);
                        DrawRect(new Rect2(x + w - 1, y + 1, 1f, h - 2), color, filled: true);
                    }
                    break;
                }
                case BlitzDrawOpKind.Line:
                {
                    Godot.Color color = ToColor(op.R, op.G, op.Bl);
                    if (op.A == op.C && op.B == op.D)
                        DrawRect(new Rect2(op.A, op.B, 1f, 1f), color, filled: true);
                    else
                        DrawLine(new Vector2(op.A + 0.5f, op.B + 0.5f), new Vector2(op.C + 0.5f, op.D + 0.5f), color, 1f, false);
                    break;
                }
                case BlitzDrawOpKind.Oval:
                    DrawOval(op.A, op.B, op.C, op.D, op.E != 0, ToColor(op.R, op.G, op.Bl));
                    break;
                case BlitzDrawOpKind.Plot:
                    DrawRect(new Rect2(op.A, op.B, 1f, 1f), ToColor(op.R, op.G, op.Bl), filled: true);
                    break;
                case BlitzDrawOpKind.Text:
                {
                    if (string.IsNullOrEmpty(op.Text) || op.Font == null || !GodotObject.IsInstanceValid(op.Font.Font))
                        break;
                    Font font = op.Font.Font;
                    int fontSize = op.Font.PixelSize;
                    float drawX = op.A;
                    float drawY = op.B;
                    if (op.C != 0)
                        drawX -= font.GetStringSize(op.Text, HorizontalAlignment.Left, -1f, fontSize).X * 0.5f;
                    if (op.D != 0)
                        drawY -= op.Font.LineHeight * 0.5f;
                    float baselineY = drawY + op.Font.Ascent;
                    DrawString(font, new Vector2(drawX, baselineY), op.Text, HorizontalAlignment.Left, -1f, fontSize, ToColor(op.R, op.G, op.Bl));
                    break;
                }
                case BlitzDrawOpKind.DrawImage:
                {
                    if (op.Buffer == null) break;
                    Texture2D tex = op.TextureOverride ?? op.Buffer.GetMaskedTextureMain();
                    if (GodotObject.IsInstanceValid(tex))
                        DrawTexture(tex, new Vector2(op.A, op.B));
                    break;
                }
                case BlitzDrawOpKind.DrawBlock:
                {
                    if (op.Buffer == null) break;
                    Texture2D tex = op.TextureOverride ?? op.Buffer.GetOpaqueTextureMain();
                    if (GodotObject.IsInstanceValid(tex))
                        DrawTexture(tex, new Vector2(op.A, op.B));
                    break;
                }
                case BlitzDrawOpKind.DrawImageRect:
                case BlitzDrawOpKind.DrawBlockRect:
                {
                    if (op.Buffer == null || op.E <= 0 || op.F <= 0) break;
                    Texture2D tex = op.TextureOverride ?? (op.Kind == BlitzDrawOpKind.DrawImageRect
                        ? op.Buffer.GetMaskedTextureMain()
                        : op.Buffer.GetOpaqueTextureMain());
                    if (GodotObject.IsInstanceValid(tex))
                        DrawTextureRectRegion(tex, new Rect2(op.A, op.B, op.E, op.F), new Rect2(op.C, op.D, op.E, op.F));
                    break;
                }
                case BlitzDrawOpKind.DrawTriangles:
                {
                    var tris = op.Triangles;
                    if (tris == null || tris.Points.Length < 3) break;
                    Texture2D? tex = op.TextureOverride ?? tris.Texture?.GetMaskedTextureMain();
                    for (int t = 0; t + 2 < tris.Points.Length; t += 3)
                    {
                        var pts = new[] { tris.Points[t], tris.Points[t + 1], tris.Points[t + 2] };
                        var cols = new[] { tris.Colors[t], tris.Colors[t + 1], tris.Colors[t + 2] };
                        var uvs = new[] { tris.Uvs[t], tris.Uvs[t + 1], tris.Uvs[t + 2] };
                        DrawPrimitive(pts, cols, uvs, tex);
                    }
                    break;
                }
            }
        }
    }

    private void DrawOval(int x, int y, int width, int height, bool solid, Godot.Color color)
    {
        if (width <= 0 || height <= 0) return;
        if (width <= 2 || height <= 2) { DrawRect(new Rect2(x, y, width, height), color, filled: true); return; }
        int segments = Math.Clamp((int)MathF.Ceiling(MathF.Max(width, height) * 0.75f), 16, 128);
        float cx = x + width * 0.5f, cy = y + height * 0.5f;
        float step = MathF.Tau / segments;
        if (solid)
        {
            float rx = width * 0.5f, ry = height * 0.5f;
            var points = new Vector2[segments];
            for (int i = 0; i < segments; i++) { float a = i * step; points[i] = new Vector2(cx + MathF.Cos(a) * rx, cy + MathF.Sin(a) * ry); }
            DrawColoredPolygon(points, color);
        }
        else
        {
            float rx = MathF.Max(0.5f, width * 0.5f - 0.5f), ry = MathF.Max(0.5f, height * 0.5f - 0.5f);
            var points = new Vector2[segments + 1];
            for (int i = 0; i < segments; i++) { float a = i * step; points[i] = new Vector2(cx + MathF.Cos(a) * rx, cy + MathF.Sin(a) * ry); }
            points[segments] = points[0];
            DrawPolyline(points, color, 1f, false);
        }
    }

    private static Godot.Color ToColor(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f, 1f);
}

/// <summary>Splits 2D and ortho-overlay commands into exact-order GPU Mix/Multiply/Add batch nodes.</summary>
public partial class BlitzDrawOverlay : Node2D
{
    private readonly List<BlitzDrawBatchNode> _batches = [];
    private ShaderMaterial? _mulMaterial;
    private CanvasItemMaterial? _addMaterial;

    private Material? MaterialForBlend(int blendMode) => blendMode switch
    {
        2 => _mulMaterial ??= CreateMultiplyMaterial(),
        3 => _addMaterial ??= new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add },
        _ => null
    };

    private static ShaderMaterial CreateMultiplyMaterial()
    {
        var shader = new Shader
        {
            Code = """
                shader_type canvas_item;
                render_mode blend_mul;
                void fragment() {
                    COLOR = vec4(mix(vec3(1.0), COLOR.rgb, COLOR.a), 1.0);
                }
                """
        };
        return new ShaderMaterial { Shader = shader };
    }

    private readonly Dictionary<int, ShaderMaterial> _layerMaterials = [];

    private ShaderMaterial LayerMaterial(int mode)
    {
        if (_layerMaterials.TryGetValue(mode, out var cached)) return cached;
        string blend = mode switch { 2 => "blend_mul", 3 => "blend_add", _ => "blend_mix" };
        var shader = new Shader
        {
            Code = $$"""
                shader_type canvas_item;
                render_mode {{blend}};
                instance uniform vec3 layer_rgb;
                void fragment() {
                    COLOR.rgb = min(COLOR.rgb + layer_rgb, vec3(1.0));
                    {{(mode == 2 ? "COLOR = vec4(mix(vec3(1.0), COLOR.rgb, COLOR.a), 1.0);" : "")}}
                }
                """
        };
        return _layerMaterials[mode] = new ShaderMaterial { Shader = shader };
    }

    internal void SetCommands(List<BlitzDrawOp>? commands)
    {
        int batchIndex = 0;
        if (commands != null && commands.Count > 0)
        {
            int i = 0;
            while (i < commands.Count)
            {
                int mode = commands[i].BlendMode;
                var rgb = commands[i].Triangles?.Additive ?? Vector3.Zero;
                int start = i;
                while (i < commands.Count && commands[i].BlendMode == mode &&
                       (commands[i].Triangles?.Additive ?? Vector3.Zero) == rgb) i++;

                BlitzDrawBatchNode batch;
                if (batchIndex < _batches.Count)
                {
                    batch = _batches[batchIndex];
                }
                else
                {
                    batch = new BlitzDrawBatchNode { Name = $"Batch_{batchIndex}" };
                    AddChild(batch);
                    _batches.Add(batch);
                }

                batch.Material = rgb == Vector3.Zero ? MaterialForBlend(mode) : LayerMaterial(mode);
                if (rgb != Vector3.Zero) batch.SetInstanceShaderParameter("layer_rgb", rgb);
                batch.ZIndex = batchIndex;
                batch.SetSlice(commands, start, i - start);
                batchIndex++;
            }
        }

        for (int b = batchIndex; b < _batches.Count; b++)
            _batches[b].SetSlice(null, 0, 0);
    }
}

public static partial class Commands
{
    private const int BackBufferHandle = 1;
    private static readonly object _drawLock = new();
    private static List<BlitzDrawOp> _drawPending = new(128);
    private static readonly List<BlitzDrawOp>[] _vpPresentedOps = [new(128), new(128)];
    private static readonly Dictionary<int, BlitzImageRecord> _drawImages = new();
    private static readonly Dictionary<int, BlitzPixelBuffer> _buffers = new();
    private static readonly List<BlitzImageRecord> _drawPendingFree = new();
    private static readonly List<BlitzImageRecord> _drawActiveFree = new();
    private static readonly List<BlitzPixelBuffer> _transientPendingFree = new();
    private static readonly List<BlitzPixelBuffer> _transientActiveFree = new();
    private static int _drawNextImageHandle = 1;
    private static int _nextBufferHandle = 2;
    private static int _currentBuffer = BackBufferHandle;
    private static bool _autoMidHandle;
    private static BlitzPixelBuffer? _lockedBackBuffer;

    private static byte _drawColorR = 255, _drawColorG = 255, _drawColorB = 255;
    private static byte _drawClsR, _drawClsG, _drawClsB;

    // Double-buffered presentation pipeline:
    // _vp[_backIdx] is the mutable offscreen backbuffer; _vp[1 - _backIdx] is the frozen
    // last-completed Flip frame displayed by _displayRect until the next Flip().
    private static readonly SubViewport?[] _vp = new SubViewport?[2];
    private static readonly Camera3D?[] _vpCam = new Camera3D?[2];
    private static readonly BlitzDrawOverlay?[] _vpOverlay = new BlitzDrawOverlay?[2];
    private static CanvasLayer? _displayLayer;
    private static TextureRect? _displayRect;
    private static int _backIdx;
    private static bool _hasPresentedFrame;
    private static int _presentedFlipNumber = -1;
    internal static bool InInternalForceDraw;
    internal static int ForceDrawCountSincePresent;
    internal static bool LastPresentedHas3D;
    internal static int LastPresentedCamId;
    internal static int LastPresentedOpCount;
    internal static int LastPresentedMulCount;
    internal static int LastPresentedAddCount;

    // Offscreen scratch viewport and zero-readback GPU pre-pass root (rendered BEFORE _vp[0..1]).
    private static Node? _prePassRoot;
    internal sealed class GpuCopyPass(SubViewport viewport, Camera3D camera, BlitzDrawOverlay overlay)
    {
        public SubViewport Viewport { get; } = viewport;
        public Camera3D Camera { get; } = camera;
        public BlitzDrawOverlay Overlay { get; } = overlay;
        public int SubmittedFlip { get; set; } = -1;
        public bool HasOverlay { get; set; }
    }

    private static readonly List<GpuCopyPass> GpuCopyPasses = [];
    private static SubViewport? _scratchVp;
    private static Camera3D? _scratchCam;

    internal static BlitzPixelBuffer RegisterBuffer(int width, int height, byte[]? rgba = null, bool hasSourceAlpha = false, bool colorKeyEnabled = false, bool generateMipmaps = false, bool expose = true)
    {
        lock (_drawLock)
        {
            int handle = _nextBufferHandle++;
            var buf = new BlitzPixelBuffer(handle, width, height, rgba, hasSourceAlpha, colorKeyEnabled, generateMipmaps);
            if (expose) _buffers[handle] = buf;
            return buf;
        }
    }

    internal static void UnregisterBuffer(int handle)
    {
        lock (_drawLock)
        {
            _buffers.Remove(handle);
            if (_currentBuffer == handle) _currentBuffer = BackBufferHandle;
        }
    }

    internal static BlitzPixelBuffer? TryGetBuffer(int handle)
    {
        int resolved = handle == 0 ? _currentBuffer : handle;
        lock (_drawLock) return _buffers.GetValueOrDefault(resolved);
    }

    internal static void ClearPendingOverlayFor3D()
    {
        lock (_drawLock) _drawPending.Clear();
    }

    internal static void EnqueueOverlayTriangles(BlitzOverlayTriangles tris)
    {
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.TrianglesOp(tris));
    }

    public static int BackBuffer() => BackBufferHandle;
    public static int GraphicsBuffer() => _currentBuffer;

    public static void SetBuffer(int buffer)
    {
        if (buffer == BackBufferHandle)
        {
            _currentBuffer = BackBufferHandle;
            return;
        }
        lock (_drawLock)
        {
            if (!_buffers.ContainsKey(buffer))
                throw new ArgumentException($"Graphics buffer {buffer} does not exist.", nameof(buffer));
            _currentBuffer = buffer;
        }
    }

    public static void LockBuffer(int buffer = 0)
    {
        int resolved = buffer == 0 ? _currentBuffer : buffer;
        if (resolved == BackBufferHandle)
        {
            var pixels = Call(() => Draw_CaptureBackBufferMain(out int w, out int h) is { } data ? (data, w, h) : (new byte[Math.Max(1, width) * Math.Max(1, height) * 4], Math.Max(1, width), Math.Max(1, height)));
            _lockedBackBuffer = new BlitzPixelBuffer(BackBufferHandle, pixels.Item2, pixels.Item3, pixels.Item1) { Locked = true };
            return;
        }
        BlitzPixelBuffer? buf;
        lock (_drawLock) _buffers.TryGetValue(resolved, out buf);
        if (buf != null)
        {
            if (buf.CpuPixelsStale) Run(buf.EnsureCpuPixelsMain);
            buf.Locked = true;
        }
    }

    public static void UnlockBuffer(int buffer = 0)
    {
        int resolved = buffer == 0 ? _currentBuffer : buffer;
        if (resolved == BackBufferHandle)
        {
            var locked = _lockedBackBuffer;
            _lockedBackBuffer = null;
            if (locked != null && locked.Dirty)
            {
                lock (_drawLock)
                {
                    _transientPendingFree.Add(locked);
                    _drawPending.Clear();
                    _drawPending.Add(BlitzDrawOp.DrawImageOp(locked, 0, 0, opaque: true));
                }
            }
            return;
        }
        lock (_drawLock)
        {
            if (_buffers.TryGetValue(resolved, out var buf)) buf.Locked = false;
        }
    }

    public static int ReadPixel(int x, int y, int buffer = 0) => ReadPixelFast(x, y, buffer);

    public static int ReadPixelFast(int x, int y, int buffer = 0)
    {
        int resolved = buffer == 0 ? _currentBuffer : buffer;
        if (resolved == BackBufferHandle)
        {
            if (_lockedBackBuffer != null) return _lockedBackBuffer.ReadArgb(x, y);
            var captured = Call(() => Draw_CaptureBackBufferMain(out int w, out int h) is { } data ? (data, w, h) : default);
            if (captured.data == null || (uint)x >= (uint)captured.w || (uint)y >= (uint)captured.h) return 0;
            int idx = (y * captured.w + x) * 4;
            return (captured.data[idx + 3] << 24) | (captured.data[idx] << 16) | (captured.data[idx + 1] << 8) | captured.data[idx + 2];
        }
        BlitzPixelBuffer? buf;
        lock (_drawLock) _buffers.TryGetValue(resolved, out buf);
        if (buf != null && buf.CpuPixelsStale) Run(buf.EnsureCpuPixelsMain);
        return buf?.ReadArgb(x, y) ?? 0;
    }

    public static void WritePixel(int x, int y, int argb, int buffer = 0) => WritePixelFast(x, y, argb, buffer);

    public static void WritePixelFast(int x, int y, int argb, int buffer = 0)
    {
        int resolved = buffer == 0 ? _currentBuffer : buffer;
        if (resolved == BackBufferHandle)
        {
            if (_lockedBackBuffer != null) { _lockedBackBuffer.WriteArgb(x, y, argb); return; }
            lock (_drawLock)
                _drawPending.Add(BlitzDrawOp.Plot(x, y, (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF)));
            return;
        }
        BlitzPixelBuffer? buf;
        lock (_drawLock) _buffers.TryGetValue(resolved, out buf);
        if (buf == null || (uint)x >= (uint)buf.Width || (uint)y >= (uint)buf.Height) return;
        bool wasGpuBacked = buf.GpuBackingActive;
        if (buf.CpuPixelsStale) Run(buf.EnsureCpuPixelsMain);
        buf.WriteArgb(x, y, argb);
        if (wasGpuBacked) Run(() => MarkMeshesUsingBufferDirtyMain(buf));
    }

    public static void CopyPixel(int sx, int sy, int srcBuf, int dx, int dy, int dstBuf = 0) =>
        WritePixel(dx, dy, ReadPixel(sx, sy, srcBuf), dstBuf);

    public static void CopyPixelFast(int sx, int sy, int srcBuf, int dx, int dy, int dstBuf = 0) =>
        WritePixelFast(dx, dy, ReadPixelFast(sx, sy, srcBuf), dstBuf);

    public static void CopyRect(int sourceX, int sourceY, int copyWidth, int copyHeight, int destX, int destY, int sourceBuffer = 0, int destBuffer = 0)
    {
        if (copyWidth <= 0 || copyHeight <= 0) return;
        bool fullScreenCopy = sourceX == 0 && sourceY == 0 && copyWidth == width && copyHeight == height;
        int srcId = sourceBuffer == 0 ? _currentBuffer : sourceBuffer;
        int dstId = destBuffer == 0 ? _currentBuffer : destBuffer;

        byte[] srcRgba;
        int srcW, srcH;
        if (srcId == BackBufferHandle)
        {
            if (_lockedBackBuffer != null)
            {
                srcRgba = _lockedBackBuffer.Rgba;
                srcW = _lockedBackBuffer.Width;
                srcH = _lockedBackBuffer.Height;
            }
            else if (dstId != BackBufferHandle)
            {
                BlitzPixelBuffer? gpuDst;
                lock (_drawLock) _buffers.TryGetValue(dstId, out gpuDst);
                if (gpuDst != null && Call(() => Draw_TryCopyBackBufferToGpuTargetMain(gpuDst, sourceX, sourceY, copyWidth, copyHeight, destX, destY)))
                    return;

                var captured = Call(() => Draw_CaptureBackBufferRegionMain(sourceX, sourceY, copyWidth, copyHeight, out int w, out int h, reusable: true) is { } data ? (data, w, h) : default);
                if (captured.data == null) return;
                srcRgba = captured.data;
                srcW = captured.w;
                srcH = captured.h;
                sourceX = 0;
                sourceY = 0;
            }
            else
            {
                var captured = Call(() => Draw_CaptureBackBufferRegionMain(sourceX, sourceY, copyWidth, copyHeight, out int w, out int h, reusable: true) is { } data ? (data, w, h) : default);
                if (captured.data == null) return;
                srcRgba = captured.data;
                srcW = captured.w;
                srcH = captured.h;
                sourceX = 0;
                sourceY = 0;
            }
        }
        else
        {
            BlitzPixelBuffer? srcBuf;
            lock (_drawLock) _buffers.TryGetValue(srcId, out srcBuf);
            if (srcBuf == null) return;
            if (srcBuf.CpuPixelsStale) Run(srcBuf.EnsureCpuPixelsMain);
            srcRgba = srcBuf.Rgba;
            srcW = srcBuf.Width;
            srcH = srcBuf.Height;
        }

        if (dstId == BackBufferHandle)
        {
            if (_lockedBackBuffer != null)
            {
                _lockedBackBuffer.CopyRectFrom(srcRgba, srcW, srcH, sourceX, sourceY, copyWidth, copyHeight, destX, destY, rawCopy: true);
                return;
            }
            var patch = new BlitzPixelBuffer(0, copyWidth, copyHeight);
            patch.CopyRectFrom(srcRgba, srcW, srcH, sourceX, sourceY, copyWidth, copyHeight, 0, 0, rawCopy: true);
            lock (_drawLock)
            {
                _transientPendingFree.Add(patch);
                _drawPending.Add(BlitzDrawOp.DrawImageOp(patch, destX, destY, opaque: true));
            }
            return;
        }

        BlitzPixelBuffer? dstBuf;
        lock (_drawLock) _buffers.TryGetValue(dstId, out dstBuf);
        if (dstBuf == null) return;
        bool wasGpuBacked = dstBuf.GpuBackingActive;
        if (dstBuf.CpuPixelsStale) Run(dstBuf.EnsureCpuPixelsMain);
        dstBuf.CopyRectFrom(srcRgba, srcW, srcH, sourceX, sourceY, copyWidth, copyHeight, destX, destY, rawCopy: true);
        if (wasGpuBacked) Run(() => MarkMeshesUsingBufferDirtyMain(dstBuf));
        if (srcId == BackBufferHandle && fullScreenCopy)
            dstBuf.ScreenCopy = new Rect2I(destX, destY, copyWidth, copyHeight);
    }

    public static void Color(int red, int green, int blue)
    {
        lock (_drawLock)
        {
            _drawColorR = Draw_ClampByte(red);
            _drawColorG = Draw_ClampByte(green);
            _drawColorB = Draw_ClampByte(blue);
        }
    }

    public static int ColorRed() { lock (_drawLock) return _drawColorR; }
    public static int ColorGreen() { lock (_drawLock) return _drawColorG; }
    public static int ColorBlue() { lock (_drawLock) return _drawColorB; }

    public static void GetColor(int x, int y)
    {
        int argb = ReadPixel(x, y, 0);
        Color((argb >> 16) & 0xFF, (argb >> 8) & 0xFF, argb & 0xFF);
    }

    public static void ClsColor(int red, int green, int blue)
    {
        lock (_drawLock)
        {
            _drawClsR = Draw_ClampByte(red);
            _drawClsG = Draw_ClampByte(green);
            _drawClsB = Draw_ClampByte(blue);
        }
    }

    private static BlitzPixelBuffer? Draw_GetTargetForWrite(bool overwrite = false)
    {
        var target = TryGetBuffer(_currentBuffer);
        if (target is { GpuBackingActive: true })
            Run(() =>
            {
                if (!overwrite) target.EnsureCpuPixelsMain();
                MarkMeshesUsingBufferDirtyMain(target);
            });
        return target;
    }

    public static void Cls()
    {
        byte r, g, b;
        lock (_drawLock) { r = _drawClsR; g = _drawClsG; b = _drawClsB; }
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite(overwrite: true)?.Clear(r, g, b, 255);
            return;
        }
        _rendered3DThisFrame = false;
        _lastRendered3DCameraId = 0;
        lock (_drawLock)
        {
            _drawPending.Clear();
            _drawPending.Add(BlitzDrawOp.Clear(r, g, b));
        }
    }

    public static void Rect(int x, int y, int width, int height, int solid = 1)
    {
        if (width <= 0 || height <= 0) return;
        byte r, g, b;
        lock (_drawLock) { r = _drawColorR; g = _drawColorG; b = _drawColorB; }
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.FillRect(x, y, width, height, solid != 0, r, g, b);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.Rect(x, y, width, height, solid, r, g, b));
    }

    public static void Line(int x1, int y1, int x2, int y2)
    {
        byte r, g, b;
        lock (_drawLock) { r = _drawColorR; g = _drawColorG; b = _drawColorB; }
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.DrawLine(x1, y1, x2, y2, r, g, b);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.Line(x1, y1, x2, y2, r, g, b));
    }

    public static void Oval(int x, int y, int width, int height, int solid = 1)
    {
        if (width <= 0 || height <= 0) return;
        byte r, g, b;
        lock (_drawLock) { r = _drawColorR; g = _drawColorG; b = _drawColorB; }
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.DrawOval(x, y, width, height, solid != 0, r, g, b);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.Oval(x, y, width, height, solid, r, g, b));
    }

    public static void Plot(int x, int y)
    {
        byte r, g, b;
        lock (_drawLock) { r = _drawColorR; g = _drawColorG; b = _drawColorB; }
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.Plot(x, y, r, g, b);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.Plot(x, y, r, g, b));
    }

    public static void Text(int x, int y, string text, int centreX = 0, int centreY = 0)
    {
        if (string.IsNullOrEmpty(text)) return;
        byte r, g, b;
        lock (_drawLock) { r = _drawColorR; g = _drawColorG; b = _drawColorB; }
        var font = Call(Font_GetCurrentMain);

        if (_currentBuffer != BackBufferHandle)
        {
            var buf = Draw_GetTargetForWrite();
            if (buf == null) return;
            Run(() => Draw_RasterizeTextToBufferMain(buf, font, x, y, text, centreX != 0, centreY != 0, r, g, b));
            return;
        }

        lock (_drawLock) _drawPending.Add(BlitzDrawOp.TextOp(x, y, text, centreX, centreY, r, g, b, font));
    }

    public static int StringWidth(string text) => string.IsNullOrEmpty(text) ? 0 : Call(() => Font_GetCurrentMain().MeasureWidthMain(text));
    public static int StringHeight(string text) => FontHeight();

    public static int CreateImage(int imageWidth, int imageHeight, int frames = 1)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || frames <= 0)
            throw new ArgumentOutOfRangeException(nameof(imageWidth));
        var frameBuffers = new BlitzPixelBuffer[frames];
        for (int i = 0; i < frames; i++)
        {
            var rgba = new byte[checked(imageWidth * imageHeight * 4)];
            for (int p = 3; p < rgba.Length; p += 4) rgba[p] = 255;
            frameBuffers[i] = RegisterBuffer(imageWidth, imageHeight, rgba, hasSourceAlpha: false, colorKeyEnabled: true);
        }
        int hx = _autoMidHandle ? imageWidth / 2 : 0;
        int hy = _autoMidHandle ? imageHeight / 2 : 0;
        return Draw_RegisterImage(new BlitzImageRecord(imageWidth, imageHeight, frameBuffers, hx, hy));
    }

    public static int LoadImage(string bmpfile)
    {
        if (string.IsNullOrWhiteSpace(bmpfile)) return 0;
        return Call(() => Draw_LoadImageMain(bmpfile));
    }

    public static int LoadAnimImage(string file, int frameWidth, int frameHeight, int first, int count)
    {
        if (string.IsNullOrWhiteSpace(file) || frameWidth <= 0 || frameHeight <= 0 || first < 0 || count <= 0) return 0;
        return Call(() => Draw_LoadAnimImageMain(file, frameWidth, frameHeight, first, count));
    }

    public static int CopyImage(int image)
    {
        BlitzImageRecord? src;
        lock (_drawLock) _drawImages.TryGetValue(image, out src);
        if (src == null) return 0;
        var frames = new BlitzPixelBuffer[src.Frames.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            var sf = src.Frames[i];
            var clone = RegisterBuffer(sf.Width, sf.Height, (byte[])sf.Rgba.Clone(), sf.HasSourceAlpha, sf.ColorKeyEnabled);
            clone.MaskR = sf.MaskR; clone.MaskG = sf.MaskG; clone.MaskB = sf.MaskB;
            frames[i] = clone;
        }
        return Draw_RegisterImage(new BlitzImageRecord(src.Width, src.Height, frames, src.HandleX, src.HandleY));
    }

    public static int ImageWidth(int image) { lock (_drawLock) return _drawImages.TryGetValue(image, out var r) ? r.Width : 0; }
    public static int ImageHeight(int image) { lock (_drawLock) return _drawImages.TryGetValue(image, out var r) ? r.Height : 0; }
    public static int ImageXHandle(int image) { lock (_drawLock) return _drawImages.TryGetValue(image, out var r) ? r.HandleX : 0; }
    public static int ImageYHandle(int image) { lock (_drawLock) return _drawImages.TryGetValue(image, out var r) ? r.HandleY : 0; }

    public static void HandleImage(int image, int x, int y)
    {
        lock (_drawLock)
        {
            if (_drawImages.TryGetValue(image, out var r)) { r.HandleX = x; r.HandleY = y; }
        }
    }

    public static void MidHandle(int image)
    {
        lock (_drawLock)
        {
            if (_drawImages.TryGetValue(image, out var r)) { r.HandleX = r.Width / 2; r.HandleY = r.Height / 2; }
        }
    }

    public static void AutoMidHandle(int enable) => _autoMidHandle = enable != 0;

    public static void MaskImage(int image, int red, int green, int blue)
    {
        byte r = Draw_ClampByte(red), g = Draw_ClampByte(green), b = Draw_ClampByte(blue);
        lock (_drawLock)
        {
            if (!_drawImages.TryGetValue(image, out var rec)) return;
            foreach (var f in rec.Frames)
            {
                f.MaskR = r; f.MaskG = g; f.MaskB = b;
                f.ColorKeyEnabled = true;
                f.HasSourceAlpha = false;
                f.MarkDirty();
            }
        }
    }

    public static int ImageBuffer(int image, int frame = 0)
    {
        lock (_drawLock)
        {
            if (!_drawImages.TryGetValue(image, out var rec) || (uint)frame >= (uint)rec.Frames.Length)
                throw new ArgumentException($"Invalid image {image} or frame {frame}.");
            return rec.Frames[frame].Handle;
        }
    }

    private static bool? imageFilter;
    public static void TFormFilter(int enable) => imageFilter = enable != 0;

    public static void TFormImage(int image, float a, float b, float c, float d)
    {
        BlitzImageRecord? state;
        lock (_drawLock) _drawImages.TryGetValue(image, out state);
        if (state == null) return;
        var matrix = new Blitz3DCS.Engine.ImageTransform(state.Width, state.Height, state.HandleX, state.HandleY, a, b, c, d);
        foreach (var frame in state.Frames)
        {
            var pixels = matrix.Apply(frame.Rgba, imageFilter ?? true, frame.MaskR, frame.MaskG,
                frame.MaskB, frame.HasSourceAlpha ? (byte)0 : (byte)255);
            frame.ReplacePixels(matrix.Width, matrix.Height, pixels, frame.HasSourceAlpha);
        }
        state.Width = matrix.Width;
        state.Height = matrix.Height;
        state.HandleX = matrix.HandleX;
        state.HandleY = matrix.HandleY;
    }

    public static void ResizeImage(int image, float newWidth, float newHeight)
    {
        int w = Math.Max(1, (int)MathF.Round(MathF.Abs(newWidth)));
        int h = Math.Max(1, (int)MathF.Round(MathF.Abs(newHeight)));
        bool flipX = newWidth < 0, flipY = newHeight < 0;
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null) return;
        if (imageFilter.HasValue)
        {
            TFormImage(image, newWidth / rec.Width, 0, 0, newHeight / rec.Height);
            return;
        }
        float sx = (float)w / Math.Max(1, rec.Width);
        float sy = (float)h / Math.Max(1, rec.Height);
        foreach (var frame in rec.Frames)
        {
            using var img = Godot.Image.CreateFromData(frame.Width, frame.Height, false, Godot.Image.Format.Rgba8, frame.Rgba);
            if (flipX) img.FlipX();
            if (flipY) img.FlipY();
            img.Resize(w, h, Godot.Image.Interpolation.Bilinear);
            frame.ReplacePixels(w, h, img.GetData(), frame.HasSourceAlpha);
        }
        rec.Width = w;
        rec.Height = h;
        rec.HandleX = (int)MathF.Round(rec.HandleX * sx);
        rec.HandleY = (int)MathF.Round(rec.HandleY * sy);
    }

    public static void ScaleImage(int image, float xScale, float yScale)
    {
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null) return;
        ResizeImage(image, rec.Width * xScale, rec.Height * yScale);
    }

    public static void RotateImage(int image, float angle)
    {
        if (imageFilter.HasValue)
        {
            var (sin, cos) = float.SinCosPi(angle / 180f);
            TFormImage(image, cos, -sin, sin, cos);
            return;
        }
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null) return;
        float normalized = ((angle % 360f) + 360f) % 360f;
        if (MathF.Abs(normalized) < 0.001f) return;

        int rot90 = MathF.Abs(normalized - 90f) < 0.01f ? 1
            : MathF.Abs(normalized - 180f) < 0.01f ? 2
            : MathF.Abs(normalized - 270f) < 0.01f ? 3 : -1;

        foreach (var frame in rec.Frames)
        {
            int sw = frame.Width, sh = frame.Height;
            if (rot90 > 0)
            {
                int dw = (rot90 & 1) != 0 ? sh : sw;
                int dh = (rot90 & 1) != 0 ? sw : sh;
                byte[] dst = new byte[dw * dh * 4];
                for (int y = 0; y < sh; y++)
                {
                    for (int x = 0; x < sw; x++)
                    {
                        int nx = rot90 == 1 ? sh - 1 - y : rot90 == 2 ? sw - 1 - x : y;
                        int ny = rot90 == 1 ? x : rot90 == 2 ? sh - 1 - y : sw - 1 - x;
                        Buffer.BlockCopy(frame.Rgba, (y * sw + x) * 4, dst, (ny * dw + nx) * 4, 4);
                    }
                }
                frame.ReplacePixels(dw, dh, dst, frame.HasSourceAlpha);
            }
            else
            {
                float rad = angle * MathF.PI / 180f;
                float cos = MathF.Cos(rad), sin = MathF.Sin(rad);
                int dw = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(sw * cos) + MathF.Abs(sh * sin)));
                int dh = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(sw * sin) + MathF.Abs(sh * cos)));
                byte[] dst = new byte[dw * dh * 4];
                if (!frame.HasSourceAlpha)
                {
                    for (int i = 0; i < dst.Length; i += 4)
                    {
                        dst[i] = frame.MaskR; dst[i + 1] = frame.MaskG; dst[i + 2] = frame.MaskB; dst[i + 3] = 255;
                    }
                }
                float cx = sw * 0.5f, cy = sh * 0.5f, dcx = dw * 0.5f, dcy = dh * 0.5f;
                for (int y = 0; y < dh; y++)
                {
                    for (int x = 0; x < dw; x++)
                    {
                        float rx = x + 0.5f - dcx, ry = y + 0.5f - dcy;
                        int sx = (int)MathF.Floor(rx * cos + ry * sin + cx);
                        int sy = (int)MathF.Floor(-rx * sin + ry * cos + cy);
                        if ((uint)sx < (uint)sw && (uint)sy < (uint)sh)
                            Buffer.BlockCopy(frame.Rgba, (sy * sw + sx) * 4, dst, (y * dw + x) * 4, 4);
                    }
                }
                frame.ReplacePixels(dw, dh, dst, frame.HasSourceAlpha);
            }
        }
        rec.Width = rec.Frames[0].Width;
        rec.Height = rec.Frames[0].Height;
        rec.HandleX = rec.Width / 2;
        rec.HandleY = rec.Height / 2;
    }

    public static void DrawImage(int image, int x, int y, int frame = 0) => DrawImageCore(image, x, y, frame, opaque: false);
    public static void DrawBlock(int image, int x, int y, int frame = 0) => DrawImageCore(image, x, y, frame, opaque: true);

    private static void DrawImageCore(int image, int x, int y, int frame, bool opaque)
    {
        UpdateMovieTargetImage(image);
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null || (uint)frame >= (uint)rec.Frames.Length) return;
        var buf = rec.Frames[frame];
        int dx = x - rec.HandleX, dy = y - rec.HandleY;
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.CopyRectFrom(buf.Rgba, buf.Width, buf.Height, 0, 0, buf.Width, buf.Height, dx, dy,
                rawCopy: opaque, colorKey: !opaque && buf.ColorKeyEnabled, maskR: buf.MaskR, maskG: buf.MaskG, maskB: buf.MaskB, srcHasAlpha: !opaque && buf.HasSourceAlpha);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.DrawImageOp(buf, dx, dy, opaque));
    }

    public static void DrawImageRect(int image, int x, int y, int rectX, int rectY, int rectW, int rectH, int frame = 0) =>
        DrawImageRectCore(image, x, y, rectX, rectY, rectW, rectH, frame, opaque: false);

    public static void DrawBlockRect(int image, int x, int y, int rectX, int rectY, int rectW, int rectH, int frame = 0) =>
        DrawImageRectCore(image, x, y, rectX, rectY, rectW, rectH, frame, opaque: true);

    private static void DrawImageRectCore(int image, int x, int y, int sx, int sy, int sw, int sh, int frame, bool opaque)
    {
        if (sw <= 0 || sh <= 0) return;
        UpdateMovieTargetImage(image);
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null || (uint)frame >= (uint)rec.Frames.Length) return;
        var buf = rec.Frames[frame];
        int dx = x - rec.HandleX, dy = y - rec.HandleY;
        if (_currentBuffer != BackBufferHandle)
        {
            Draw_GetTargetForWrite()?.CopyRectFrom(buf.Rgba, buf.Width, buf.Height, sx, sy, sw, sh, dx, dy,
                rawCopy: opaque, colorKey: !opaque && buf.ColorKeyEnabled, maskR: buf.MaskR, maskG: buf.MaskG, maskB: buf.MaskB, srcHasAlpha: !opaque && buf.HasSourceAlpha);
            return;
        }
        lock (_drawLock) _drawPending.Add(BlitzDrawOp.DrawImageRectOp(buf, dx, dy, sx, sy, sw, sh, opaque));
    }

    public static void TileImage(int image, int x = 0, int y = 0, int frame = 0) => TileCore(image, x, y, frame, opaque: false);
    public static void TileBlock(int image, int x = 0, int y = 0, int frame = 0) => TileCore(image, x, y, frame, opaque: true);

    private static void TileCore(int image, int x, int y, int frame, bool opaque)
    {
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null || rec.Width <= 0 || rec.Height <= 0 || (uint)frame >= (uint)rec.Frames.Length) return;
        int tw = _currentBuffer == BackBufferHandle ? Math.Max(1, width) : (TryGetBuffer(_currentBuffer)?.Width ?? 1);
        int th = _currentBuffer == BackBufferHandle ? Math.Max(1, height) : (TryGetBuffer(_currentBuffer)?.Height ?? 1);
        int startX = ((x - rec.HandleX) % rec.Width + rec.Width) % rec.Width - rec.Width;
        int startY = ((y - rec.HandleY) % rec.Height + rec.Height) % rec.Height - rec.Height;
        for (int py = startY; py < th; py += rec.Height)
            for (int px = startX; px < tw; px += rec.Width)
                DrawImageCore(image, px + rec.HandleX, py + rec.HandleY, frame, opaque);
    }

    public static void GrabImage(int image, int x, int y, int frame = 0)
    {
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null || (uint)frame >= (uint)rec.Frames.Length) return;
        CopyRect(x, y, rec.Width, rec.Height, 0, 0, _currentBuffer, rec.Frames[frame].Handle);
    }

    public static int SaveImage(int image, string file, int frame = 0) => SaveBuffer(ImageBuffer(image, frame), file);

    public static int SaveBuffer(int buffer, string file)
    {
        try
        {
            int resolved = buffer == 0 ? _currentBuffer : buffer;
            byte[] rgba;
            int w, h;
            if (resolved == BackBufferHandle)
            {
                var cap = Call(() => Draw_CaptureBackBufferMain(out int bw, out int bh) is { } d ? (d, bw, bh) : default);
                if (cap.d == null) return 0;
                rgba = cap.d; w = cap.bw; h = cap.bh;
            }
            else
            {
                var buf = TryGetBuffer(resolved);
                if (buf == null) return 0;
                if (buf.CpuPixelsStale) Run(buf.EnsureCpuPixelsMain);
                rgba = buf.Rgba; w = buf.Width; h = buf.Height;
            }
            using var img = Godot.Image.CreateFromData(w, h, false, Godot.Image.Format.Rgba8, rgba);
            return img.SavePng(PathFor(file)) == Error.Ok ? 1 : 0;
        }
        catch { return 0; }
    }

    public static int LoadBuffer(int buffer, string file)
    {
        try
        {
            using var raw = Call(() => Draw_TryLoadRawImageMain(PathFor(file)));
            if (raw == null) return 0;
            int resolved = buffer == 0 ? _currentBuffer : buffer;
            var buf = TryGetBuffer(resolved);
            if (buf == null) return 0;
            raw.Convert(Godot.Image.Format.Rgba8);
            if (raw.GetWidth() != buf.Width || raw.GetHeight() != buf.Height)
                raw.Resize(buf.Width, buf.Height, Godot.Image.Interpolation.Bilinear);
            buf.ReplacePixels(buf.Width, buf.Height, raw.GetData(), buf.HasSourceAlpha);
            return 1;
        }
        catch { return 0; }
    }

    public static int RectsOverlap(int x1, int y1, int w1, int h1, int x2, int y2, int w2, int h2) =>
        w1 > 0 && h1 > 0 && w2 > 0 && h2 > 0 && x1 < x2 + w2 && x1 + w1 > x2 && y1 < y2 + h2 && y1 + h1 > y2 ? 1 : 0;

    public static int ImageRectOverlap(int image, int x, int y, int rx, int ry, int rw, int rh)
    {
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null) return 0;
        return RectsOverlap(x - rec.HandleX, y - rec.HandleY, rec.Width, rec.Height, rx, ry, rw, rh);
    }

    public static int ImagesOverlap(int img1, int x1, int y1, int img2, int x2, int y2)
    {
        BlitzImageRecord? r1, r2;
        lock (_drawLock) { _drawImages.TryGetValue(img1, out r1); _drawImages.TryGetValue(img2, out r2); }
        if (r1 == null || r2 == null) return 0;
        return RectsOverlap(x1 - r1.HandleX, y1 - r1.HandleY, r1.Width, r1.Height, x2 - r2.HandleX, y2 - r2.HandleY, r2.Width, r2.Height);
    }

    public static int ImageRectCollide(int image, int x, int y, int frame, int rx, int ry, int rw, int rh)
    {
        BlitzImageRecord? rec;
        lock (_drawLock) _drawImages.TryGetValue(image, out rec);
        if (rec == null || (uint)frame >= (uint)rec.Frames.Length) return 0;
        int ix = x - rec.HandleX, iy = y - rec.HandleY;
        int x0 = Math.Max(ix, rx), y0 = Math.Max(iy, ry);
        int x1 = Math.Min(ix + rec.Width, rx + rw), y1 = Math.Min(iy + rec.Height, ry + rh);
        if (x0 >= x1 || y0 >= y1) return 0;
        var buf = rec.Frames[frame];
        for (int py = y0; py < y1; py++)
            for (int px = x0; px < x1; px++)
                if (Draw_IsOpaquePixel(buf, px - ix, py - iy)) return 1;
        return 0;
    }

    public static int ImagesCollide(int img1, int x1, int y1, int frame1, int img2, int x2, int y2, int frame2)
    {
        BlitzImageRecord? r1, r2;
        lock (_drawLock) { _drawImages.TryGetValue(img1, out r1); _drawImages.TryGetValue(img2, out r2); }
        if (r1 == null || r2 == null || (uint)frame1 >= (uint)r1.Frames.Length || (uint)frame2 >= (uint)r2.Frames.Length) return 0;
        int ax = x1 - r1.HandleX, ay = y1 - r1.HandleY;
        int bx = x2 - r2.HandleX, by = y2 - r2.HandleY;
        int ox0 = Math.Max(ax, bx), oy0 = Math.Max(ay, by);
        int ox1 = Math.Min(ax + r1.Width, bx + r2.Width), oy1 = Math.Min(ay + r1.Height, by + r2.Height);
        if (ox0 >= ox1 || oy0 >= oy1) return 0;
        var b1 = r1.Frames[frame1]; var b2 = r2.Frames[frame2];
        for (int py = oy0; py < oy1; py++)
            for (int px = ox0; px < ox1; px++)
                if (Draw_IsOpaquePixel(b1, px - ax, py - ay) && Draw_IsOpaquePixel(b2, px - bx, py - by)) return 1;
        return 0;
    }

    private static bool Draw_IsOpaquePixel(BlitzPixelBuffer buf, int x, int y)
    {
        if ((uint)x >= (uint)buf.Width || (uint)y >= (uint)buf.Height) return false;
        int idx = (y * buf.Width + x) * 4;
        if (buf.HasSourceAlpha) return buf.Rgba[idx + 3] > 0;
        return !(buf.Rgba[idx] == buf.MaskR && buf.Rgba[idx + 1] == buf.MaskG && buf.Rgba[idx + 2] == buf.MaskB);
    }

    public static void FreeImage(int image)
    {
        if (image <= 0) return;
        lock (_drawLock)
        {
            if (!_drawImages.Remove(image, out var rec)) return;
            foreach (var f in rec.Frames)
            {
                _buffers.Remove(f.Handle);
                if (_currentBuffer == f.Handle) _currentBuffer = BackBufferHandle;
            }
            _drawPendingFree.Add(rec);
        }
    }

    internal static void Draw_EnsurePresentationMain()
    {
        BlitzGame? host = Host;
        if (host == null || !GodotObject.IsInstanceValid(host)) return;
        int targetW = Math.Max(1, width);
        int targetH = Math.Max(1, height);
        var size = new Vector2I(targetW, targetH);

        if (_displayLayer == null || !GodotObject.IsInstanceValid(_displayLayer) || _displayLayer.GetParent() != host)
        {
            var world3d = host.GetWorld3D();
            _prePassRoot = new Node { Name = "BlitzPrePassViewports" };
            host.AddChild(_prePassRoot);
            for (int i = 0; i < 2; i++)
            {
                var svp = new SubViewport
                {
                    Name = $"BlitzFrameViewport_{i}",
                    World3D = world3d,
                    Size = size,
                    RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                    RenderTargetClearMode = SubViewport.ClearMode.Always,
                    TransparentBg = false
                };
                var cam = new Camera3D
                {
                    Name = $"BlitzFrameCamera_{i}",
                    Current = false,
                    KeepAspect = Camera3D.KeepAspectEnum.Width,
                    Fov = 90f,
                    Near = 0.05f,
                    Far = 1000f
                };
                var overlayLayer = new CanvasLayer { Name = $"BlitzFrameCanvas_{i}", Layer = 100 };
                var overlay = new BlitzDrawOverlay { Name = $"BlitzDrawOverlay_{i}" };
                overlayLayer.AddChild(overlay);
                svp.AddChild(cam);
                svp.AddChild(overlayLayer);
                host.AddChild(svp);
                _vp[i] = svp;
                _vpCam[i] = cam;
                _vpOverlay[i] = overlay;
            }

            _displayLayer = new CanvasLayer { Name = "BlitzDisplayLayer", Layer = 100 };
            _displayRect = new TextureRect
            {
                Name = "BlitzDisplayRect",
                Position = Vector2.Zero,
                Size = new Vector2(targetW, targetH),
                StretchMode = TextureRect.StretchModeEnum.Scale,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            _displayRect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _displayLayer.AddChild(_displayRect);
            host.AddChild(_displayLayer);
            _backIdx = 0;
            _hasPresentedFrame = false;
        }
        else
        {
            // The other slot is still on screen. Resizing it before the next
            // Flip would replace its presented texture with a fresh render target.
            if (_vp[_backIdx] is { } back && GodotObject.IsInstanceValid(back) && back.Size != size)
                back.Size = size;
            if (_displayRect != null && GodotObject.IsInstanceValid(_displayRect))
                _displayRect.Size = new Vector2(targetW, targetH);
        }
        Draw_ApplyBackViewportSettingsMain();
    }

    internal static void Draw_ApplyViewportSettingsMain()
    {
        Draw_ApplyBackViewportSettingsMain();
        if (_scratchVp != null && GodotObject.IsInstanceValid(_scratchVp))
        {
            _scratchVp.DebugDraw = _viewportDebugDraw;
            _scratchVp.Msaa3D = _viewportMsaa;
        }
    }

    private static void Draw_ApplyBackViewportSettingsMain()
    {
        if (_vp[_backIdx] is not { } back || !GodotObject.IsInstanceValid(back)) return;
        if (back.DebugDraw != _viewportDebugDraw) back.DebugDraw = _viewportDebugDraw;
        if (back.Msaa3D != _viewportMsaa) back.Msaa3D = _viewportMsaa;
    }

    internal static void Draw_SyncCameraToSubViewportMain(Camera3D dst, int srcCameraId)
    {
        if (!Nodes.TryGetValue(srcCameraId, out var node) || node is not Camera3D src)
        {
            dst.Current = false;
            return;
        }
        dst.GlobalTransform = src.GlobalTransform;
        dst.Projection = src.Projection;
        dst.Fov = src.Fov;
        dst.Size = src.Size;
        dst.Near = src.Near;
        dst.Far = src.Far;
        dst.KeepAspect = src.KeepAspect;
        dst.Environment = src.Environment;
        dst.Current = true;
    }

    internal static void PresentDraw()
    {
        List<BlitzImageRecord>? toDispose = null;
        List<BlitzPixelBuffer>? snapshotsToDispose = null;
        List<BlitzDrawOp> frameOps;

        int slot = _backIdx;
        lock (_drawLock)
        {
            frameOps = _vpPresentedOps[slot];
            frameOps.Clear();
            frameOps.AddRange(_drawPending);
            _drawPending.Clear();

            if (_drawActiveFree.Count > 0)
            {
                toDispose = new List<BlitzImageRecord>(_drawActiveFree);
                _drawActiveFree.Clear();
            }
            if (_drawPendingFree.Count > 0)
            {
                _drawActiveFree.AddRange(_drawPendingFree);
                _drawPendingFree.Clear();
            }
            if (_transientActiveFree.Count > 0)
            {
                snapshotsToDispose = new List<BlitzPixelBuffer>(_transientActiveFree);
                _transientActiveFree.Clear();
            }
            if (_transientPendingFree.Count > 0)
            {
                _transientActiveFree.AddRange(_transientPendingFree);
                _transientPendingFree.Clear();
            }
        }

        foreach (var pass in GpuCopyPasses)
        {
            if (!pass.HasOverlay || pass.SubmittedFlip == Game.Flips) continue;
            pass.Overlay.SetCommands(null);
            pass.HasOverlay = false;
        }

        Draw_EnsurePresentationMain();

        var svp = _vp[slot];
        var vpCam = _vpCam[slot];
        var overlay = _vpOverlay[slot];

        if (svp != null && vpCam != null && overlay != null && GodotObject.IsInstanceValid(svp))
        {
            bool has3D = _rendered3DThisFrame && _lastRendered3DCameraId != 0 && Nodes.ContainsKey(_lastRendered3DCameraId);
            svp.Disable3D = !has3D;
            if (has3D)
            {
                Draw_SyncCameraToSubViewportMain(vpCam, _lastRendered3DCameraId);
            }
            else
            {
                vpCam.Current = false;
                // On pure 2D frames without an explicit full clear, prepend black so Godot never
                // leaks its default #4D4D4D gray or stale 3D behind 2D overlays (e.g., Menu.bb:1115).
                if (frameOps.Count == 0 || !OpFullyCoversOpaque(frameOps[0], 0, 0, Math.Max(1, width), Math.Max(1, height)))
                    frameOps.Insert(0, BlitzDrawOp.Clear(0, 0, 0));
            }

            overlay.SetCommands(frameOps);
            svp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;

            if (_displayRect != null && GodotObject.IsInstanceValid(_displayRect))
                _displayRect.Texture = svp.GetTexture();

            _hasPresentedFrame = true;
            _presentedFlipNumber = Game.Flips + 1;
            _backIdx = 1 - slot;

            int mix = 0, mul = 0, add = 0;
            for (int i = 0; i < frameOps.Count; i++)
            {
                int b = frameOps[i].BlendMode;
                if (b == 2) mul++; else if (b == 3) add++; else mix++;
            }
            LastPresentedHas3D = has3D;
            LastPresentedCamId = has3D ? _lastRendered3DCameraId : 0;
            LastPresentedOpCount = frameOps.Count;
            LastPresentedMulCount = mul;
            LastPresentedAddCount = add;

            if (Host.TraceFrames)
                GD.Print($"[BLITZ_FRAME] flip={_presentedFlipNumber} slot={slot} has3D={has3D} cam={LastPresentedCamId} ops={frameOps.Count} (mix={mix},mul={mul},add={add}) tris={triangles}");
        }

        if (toDispose != null)
            for (int i = 0; i < toDispose.Count; i++) toDispose[i].DisposeTextures();
        if (snapshotsToDispose != null)
            for (int i = 0; i < snapshotsToDispose.Count; i++) snapshotsToDispose[i].DisposeTextures();
    }

    internal static Godot.Image? CapturePresentedFrameMain()
    {
        if (_hasPresentedFrame && _displayRect?.Texture != null && GodotObject.IsInstanceValid(_displayRect.Texture))
            return _displayRect.Texture.GetImage();
        return Host.GetViewport().GetTexture().GetImage();
    }

    internal static void ResetDraw()
    {
        _copyScratch = null;
        imageFilter = null;
        var toDispose = new List<BlitzImageRecord>();
        var snapshots = new List<BlitzPixelBuffer>();

        for (int i = 0; i < 2; i++)
        {
            if (_vpOverlay[i] != null && GodotObject.IsInstanceValid(_vpOverlay[i]!))
                _vpOverlay[i]!.SetCommands(null);
            if (_vp[i] != null && GodotObject.IsInstanceValid(_vp[i]!))
            {
                _vp[i]!.GetParent()?.RemoveChild(_vp[i]!);
                _vp[i]!.QueueFree();
            }
            _vp[i] = null;
            _vpCam[i] = null;
            _vpOverlay[i] = null;
            _vpPresentedOps[i].Clear();
        }
        GpuCopyPasses.Clear();
        if (_prePassRoot != null && GodotObject.IsInstanceValid(_prePassRoot))
        {
            _prePassRoot.GetParent()?.RemoveChild(_prePassRoot);
            _prePassRoot.QueueFree();
        }
        _prePassRoot = null;
        if (_scratchVp != null && GodotObject.IsInstanceValid(_scratchVp))
        {
            _scratchVp.GetParent()?.RemoveChild(_scratchVp);
            _scratchVp.QueueFree();
        }
        _scratchVp = null;
        _scratchCam = null;

        if (_displayLayer != null && GodotObject.IsInstanceValid(_displayLayer))
        {
            _displayLayer.GetParent()?.RemoveChild(_displayLayer);
            _displayLayer.QueueFree();
        }
        _displayLayer = null;
        _displayRect = null;
        _backIdx = 0;
        _hasPresentedFrame = false;
        _presentedFlipNumber = -1;
        InInternalForceDraw = false;
        ForceDrawCountSincePresent = 0;
        LastPresentedHas3D = false;
        LastPresentedCamId = 0;
        LastPresentedOpCount = 0;
        LastPresentedMulCount = 0;
        LastPresentedAddCount = 0;

        lock (_drawLock)
        {
            _drawPending.Clear();
            toDispose.AddRange(_drawImages.Values);
            _drawImages.Clear();
            toDispose.AddRange(_drawPendingFree);
            _drawPendingFree.Clear();
            toDispose.AddRange(_drawActiveFree);
            _drawActiveFree.Clear();
            snapshots.AddRange(_transientPendingFree);
            _transientPendingFree.Clear();
            snapshots.AddRange(_transientActiveFree);
            _transientActiveFree.Clear();
            _buffers.Clear();
            _lockedBackBuffer = null;
            _drawNextImageHandle = 1;
            _nextBufferHandle = 2;
            _currentBuffer = BackBufferHandle;
            _autoMidHandle = false;
            _drawColorR = _drawColorG = _drawColorB = 255;
            _drawClsR = _drawClsG = _drawClsB = 0;
        }

        foreach (var rec in toDispose) rec.DisposeTextures();
        foreach (var snap in snapshots) snap.DisposeTextures();
        ResetFonts();
    }

    private static byte Draw_ClampByte(int value) => (byte)Math.Clamp(value, 0, 255);

    private static int Draw_RegisterImage(BlitzImageRecord record)
    {
        lock (_drawLock)
        {
            int handle = _drawNextImageHandle++;
            _drawImages[handle] = record;
            return handle;
        }
    }

    private static void Draw_RasterizeTextToBufferMain(BlitzPixelBuffer buf, BlitzFontRecord font, int x, int y, string text, bool cx, bool cy, byte r, byte g, byte b)
    {
        float drawX = x - (cx ? font.MeasureWidthMain(text) * 0.5f : 0f);
        float baseline = y + font.Ascent - (cy ? font.LineHeight * 0.5f : 0f);
        foreach (var placed in font.LayoutMain(text))
        {
            var glyph = placed.Bitmap;
            int px = (int)MathF.Round(drawX + placed.Position.X) + glyph.OffsetX;
            int py = (int)MathF.Round(baseline + placed.Position.Y) + glyph.OffsetY;
            buf.BlitGlyphAlpha(glyph.Alpha!, glyph.Width, glyph.Height, px, py, r, g, b);
        }
    }

    private static bool Draw_TryCopyBackBufferToGpuTargetMain(BlitzPixelBuffer dstBuf, int sx, int sy, int cw, int ch, int dx, int dy)
    {
        if (DisplayServer.GetName() == "headless") return false;
        bool hasCamera = _rendered3DThisFrame && _lastRendered3DCameraId != 0 && Nodes.ContainsKey(_lastRendered3DCameraId);
        bool wholeScreen = sx == 0 && sy == 0 && cw == width && ch == height &&
            dx >= 0 && dy >= 0 && dx <= dstBuf.Width - cw && dy <= dstBuf.Height - ch;
        var region = new Rect2I(dx, dy, cw, ch);
        // This path clears the destination. Only use it when the copy replaces
        // the whole texture or a full-screen capture has known black padding.
        bool fillsTarget = dx == 0 && dy == 0 && cw == dstBuf.Width && ch == dstBuf.Height;
        bool preservesPadding = wholeScreen && dstBuf.HasBlackPadding(region);
        if (dstBuf.Locked || dstBuf.GenerateMipmaps || dstBuf.ColorKeyEnabled ||
            (!fillsTarget && !preservesPadding) || (!hasCamera && !wholeScreen)) return false;
        // Blitz semantics: a BackBuffer copy includes the 2D drawn so far (e.g. the
        // ortho blur overlay drawn by RenderWorld). The full-screen GPU path renders
        // those pending commands into the copy source; other paths fall back.
        List<BlitzDrawOp>? pendingOverlay = null;
        lock (_drawLock)
            if (_drawPending.Count > 0) pendingOverlay = new List<BlitzDrawOp>(_drawPending);

        if (!hasCamera)
        {
            if (pendingOverlay == null)
                return false;
            // Match the software copy's black backing for menus without an explicit Cls.
            if (!OpFullyCoversOpaque(pendingOverlay[0], 0, 0, cw, ch))
                pendingOverlay.Insert(0, BlitzDrawOp.Clear(0, 0, 0));
        }

        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        Game.ProfCopyRectCount++;
        Draw_EnsurePresentationMain();
        if (_prePassRoot == null || !GodotObject.IsInstanceValid(_prePassRoot)) return false;

        int fullW = Math.Max(1, width);
        int fullH = Math.Max(1, height);
        bool wasGpuActive = dstBuf.GpuBackingActive;
        var camState = Cameras.GetValueOrDefault(_lastRendered3DCameraId);
        bool partialViewport = camState?.Viewport is { } vp && (vp.W < fullW || vp.H < fullH);

        bool directCameraCopy = partialViewport && sx == 0 && sy == 0 && fillsTarget &&
            camState!.Viewport!.Value.W == cw && camState.Viewport.Value.H == ch;
        // A partial camera copy captures that camera's 3D only (as the CPU scratch path does);
        // other partial copies with pending 2D need the CPU path.
        if (partialViewport && !directCameraCopy) return false;
        bool samplesDestination = !directCameraCopy &&
            pendingOverlay?.Any(op => op.Buffer == dstBuf || op.Triangles?.Texture == dstBuf) == true;
        bool rebindMaterials = !wasGpuActive;
        if (samplesDestination)
        {
            // The blur pass combines the current 3D scene with the previous blur
            // texture. Freeze that input and render into a different GPU target.
            // A capture already submitted in this Flip may still need both slots.
            if (!hasCamera || !wholeScreen || dstBuf.GpuSubmissionFlip == Game.Flips) return false;
            var previousTexture = dstBuf.GetOpaqueTextureMain();
            for (int i = 0; i < pendingOverlay!.Count; i++)
            {
                var op = pendingOverlay[i];
                if (op.Buffer == dstBuf || op.Triangles?.Texture == dstBuf)
                    pendingOverlay[i] = op.SnapshotTexture(previousTexture);
            }
            if (wasGpuActive)
            {
                dstBuf.SwapGpuBlitTarget();
                rebindMaterials = dstBuf.GpuTextureUsedByMaterial;
            }
        }
        if (directCameraCopy)
        {
            // Direct 3D camera render into the destination texture's GPU SubViewport (e.g. 512x512 security cam).
            dstBuf.UpdateGpuCameraTargetMain(_prePassRoot, Host.GetWorld3D(), _lastRendered3DCameraId, _vp[_backIdx]!);
        }
        else
        {
            // Each pending capture needs its own source until the renderer
            // consumes it. Reprogramming a pending source gives an earlier
            // destination the next camera or the next frame's overlay.
            var pass = Draw_RentGpuCopyPassMain(_prePassRoot, new Vector2I(fullW, fullH));
            pass.Viewport.Disable3D = !hasCamera;
            if (hasCamera) Draw_SyncCameraToSubViewportMain(pass.Camera, _lastRendered3DCameraId);
            else pass.Camera.Current = false;
            pass.Overlay.SetCommands(pendingOverlay);
            pass.HasOverlay = pendingOverlay != null;
            pass.SubmittedFlip = Game.Flips;
            pass.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
            dstBuf.UpdateGpuBlitTargetMain(_prePassRoot, pass.Viewport.GetTexture(), sx, sy, cw, ch, dx, dy);
            dstBuf.OrderGpuPasses(pass.Viewport, _vp[_backIdx]!, pass);
        }

        dstBuf.GpuSubmissionFlip = Game.Flips;
        if (wholeScreen) dstBuf.ScreenCopy = region;
        if (rebindMaterials && dstBuf.GpuBackingActive)
            MarkMeshesUsingBufferDirtyMain(dstBuf);

        Game.ProfCopyRectMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return true;
    }

    private static GpuCopyPass Draw_RentGpuCopyPassMain(Node prePassRoot, Vector2I size)
    {
        foreach (var pass in GpuCopyPasses)
        {
            if (pass.SubmittedFlip == Game.Flips) continue;
            if (pass.Viewport.Size != size) pass.Viewport.Size = size;
            if (pass.Viewport.DebugDraw != _viewportDebugDraw) pass.Viewport.DebugDraw = _viewportDebugDraw;
            if (pass.Viewport.Msaa3D != _viewportMsaa) pass.Viewport.Msaa3D = _viewportMsaa;
            return pass;
        }

        var viewport = new SubViewport
        {
            Name = $"BlitzGpuCopySource_{GpuCopyPasses.Count}",
            World3D = Host.GetWorld3D(),
            Size = size,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
            DebugDraw = _viewportDebugDraw,
            Msaa3D = _viewportMsaa
        };
        var camera = new Camera3D { Current = false };
        var canvas = new CanvasLayer { Layer = 100 };
        var overlay = new BlitzDrawOverlay();
        canvas.AddChild(overlay);
        viewport.AddChild(camera);
        viewport.AddChild(canvas);
        prePassRoot.AddChild(viewport);
        prePassRoot.MoveChild(viewport, 0);

        var created = new GpuCopyPass(viewport, camera, overlay);
        GpuCopyPasses.Add(created);
        return created;
    }

    private static byte[]? Draw_CaptureBackBufferMain(out int w, out int h)
    {
        w = Math.Max(1, width);
        h = Math.Max(1, height);
        return Draw_CaptureBackBufferRegionMain(0, 0, w, h, out w, out h);
    }

    private static byte[]? Draw_CaptureBackBufferRegionMain(int reqX, int reqY, int reqW, int reqH, out int outW, out int outH, bool reusable = false)
    {
        long tCr0 = System.Diagnostics.Stopwatch.GetTimestamp();
        Game.ProfCopyRectCount++;
        int fullW = Math.Max(1, width);
        int fullH = Math.Max(1, height);
        outW = Math.Max(1, reqW);
        outH = Math.Max(1, reqH);

        List<BlitzDrawOp> pendingCopy;
        bool rendered3D = _rendered3DThisFrame && _lastRendered3DCameraId != 0 && Nodes.ContainsKey(_lastRendered3DCameraId);
        lock (_drawLock) pendingCopy = new List<BlitzDrawOp>(_drawPending);

        // Pure 2D / ortho pass (e.g., ResizeImage2 / ScaleRender): fast clipped software rasterization,
        // never touching any displayed viewport or stalling Vulkan.
        if (!rendered3D)
            return Draw_SoftwareRasterizeOpsRegion(pendingCopy, reqX, reqY, outW, outH, reusable);

        // 3D scene capture (e.g., UpdateBlur or UpdateSecurityCams): render strictly into the
        // OFFSCREEN backbuffer SubViewport (_vp[_backIdx] or _scratchVp), NEVER mutating the
        // currently displayed frozen frontbuffer (_vp[1 - _backIdx])!
        if (DisplayServer.GetName() != "headless")
        {
            Draw_EnsurePresentationMain();
            var camState = Cameras.GetValueOrDefault(_lastRendered3DCameraId);
            bool partialViewport = camState?.Viewport is { } vp && (vp.W < fullW || vp.H < fullH);
            if (partialViewport)
            {
                int cw = Math.Max(1, camState!.Viewport!.Value.W);
                int ch = Math.Max(1, camState.Viewport.Value.H);
                if (_scratchVp == null || !GodotObject.IsInstanceValid(_scratchVp))
                {
                    _scratchVp = new SubViewport
                    {
                        Name = "BlitzScratchViewport",
                        World3D = Host.GetWorld3D(),
                        Size = new Vector2I(cw, ch),
                        RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                        RenderTargetClearMode = SubViewport.ClearMode.Always
                    };
                    _scratchCam = new Camera3D { Name = "BlitzScratchCamera", Current = false };
                    _scratchVp.AddChild(_scratchCam);
                    Host.AddChild(_scratchVp);
                }
                else if (_scratchVp.Size != new Vector2I(cw, ch))
                {
                    _scratchVp.Size = new Vector2I(cw, ch);
                }
                Draw_SyncCameraToSubViewportMain(_scratchCam!, _lastRendered3DCameraId);
                _scratchVp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                long tFd0 = System.Diagnostics.Stopwatch.GetTimestamp();
                InInternalForceDraw = true;
                ForceDrawCountSincePresent++;
                try { RenderingServer.ForceDraw(false); }
                finally { InInternalForceDraw = false; }
                long tRb0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Game.ProfForceDrawMs += System.Diagnostics.Stopwatch.GetElapsedTime(tFd0, tRb0).TotalMilliseconds;
                using var sImg = _scratchVp.GetTexture().GetImage();
                Game.ProfReadbackMs += System.Diagnostics.Stopwatch.GetElapsedTime(tRb0).TotalMilliseconds;
                if (sImg != null && !sImg.IsEmpty())
                {
                    sImg.Convert(Godot.Image.Format.Rgba8);
                    if (sImg.HasMipmaps()) sImg.ClearMipmaps();
                    var crop = new BlitzPixelBuffer(0, outW, outH);
                    crop.CopyRectFrom(sImg.GetData(), sImg.GetWidth(), sImg.GetHeight(), reqX, reqY, outW, outH, 0, 0, rawCopy: true);
                    Game.ProfCopyRectMs += System.Diagnostics.Stopwatch.GetElapsedTime(tCr0).TotalMilliseconds;
                    return crop.Rgba;
                }
            }
            else
            {
                // Render the current frame's 3D + pending overlay strictly into the offscreen back slot.
                int slot = _backIdx;
                var svp = _vp[slot];
                var vpCam = _vpCam[slot];
                var overlay = _vpOverlay[slot];
                if (svp != null && vpCam != null && overlay != null && GodotObject.IsInstanceValid(svp))
                {
                    svp.Disable3D = false;
                    Draw_SyncCameraToSubViewportMain(vpCam, _lastRendered3DCameraId);
                    overlay.SetCommands(pendingCopy);
                    svp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                    long tFd0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    InInternalForceDraw = true;
                    ForceDrawCountSincePresent++;
                    try { RenderingServer.ForceDraw(false); }
                    finally { InInternalForceDraw = false; }
                    long tRb0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    Game.ProfForceDrawMs += System.Diagnostics.Stopwatch.GetElapsedTime(tFd0, tRb0).TotalMilliseconds;
                    using var vpImg = svp.GetTexture().GetImage();
                    Game.ProfReadbackMs += System.Diagnostics.Stopwatch.GetElapsedTime(tRb0).TotalMilliseconds;
                    if (vpImg != null && !vpImg.IsEmpty())
                    {
                        vpImg.Convert(Godot.Image.Format.Rgba8);
                        if (vpImg.HasMipmaps()) vpImg.ClearMipmaps();
                        if (reqX == 0 && reqY == 0 && outW == vpImg.GetWidth() && outH == vpImg.GetHeight())
                        {
                            Game.ProfCopyRectMs += System.Diagnostics.Stopwatch.GetElapsedTime(tCr0).TotalMilliseconds;
                            return vpImg.GetData();
                        }
                        var crop = new BlitzPixelBuffer(0, outW, outH);
                        crop.CopyRectFrom(vpImg.GetData(), vpImg.GetWidth(), vpImg.GetHeight(), reqX, reqY, outW, outH, 0, 0, rawCopy: true);
                        Game.ProfCopyRectMs += System.Diagnostics.Stopwatch.GetElapsedTime(tCr0).TotalMilliseconds;
                        return crop.Rgba;
                    }
                }
            }
        }

        var res = Draw_SoftwareRasterizeOpsRegion(pendingCopy, reqX, reqY, outW, outH, reusable);
        Game.ProfCopyRectMs += System.Diagnostics.Stopwatch.GetElapsedTime(tCr0).TotalMilliseconds;
        return res;
    }

    private static bool OpFullyCoversOpaque(BlitzDrawOp op, int rx, int ry, int rw, int rh)
    {
        if (op.Kind == BlitzDrawOpKind.Clear) return true;
        if (op.Kind == BlitzDrawOpKind.Rect && op.E != 0)
            return op.A <= rx && op.B <= ry && op.A + op.C >= rx + rw && op.B + op.D >= ry + rh;
        if (op.Kind == BlitzDrawOpKind.DrawTriangles && op.Triangles is { } tris && tris.Points.Length >= 6)
        {
            if (tris.BlendMode != 1) return false;
            if (tris.Texture != null && tris.Texture.HasSourceAlpha) return false;
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
            float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < tris.Points.Length; i++)
            {
                if (tris.Colors[i].A < 0.999f) return false;
                var p = tris.Points[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return minX <= rx && minY <= ry && maxX >= rx + rw && maxY >= ry + rh;
        }
        return false;
    }

    private static BlitzPixelBuffer? _copyScratch;

    private static byte[] Draw_SoftwareRasterizeOpsRegion(List<BlitzDrawOp> ops, int ox, int oy, int w, int h, bool reusable)
    {
        // CopyRect consumes its bytes synchronously. LockBuffer and snapshots own theirs.
        var surface = reusable && _copyScratch is { } cached && cached.Width == w && cached.Height == h
            ? cached : new BlitzPixelBuffer(0, w, h);
        if (reusable) _copyScratch = surface;
        surface.Clear(0, 0, 0, 255);

        int startIndex = 0;
        for (int i = ops.Count - 1; i >= 0; i--)
        {
            if (OpFullyCoversOpaque(ops[i], ox, oy, w, h))
            {
                startIndex = i;
                break;
            }
        }

        for (int i = startIndex; i < ops.Count; i++)
        {
            var op = ops[i];
            op.Buffer?.EnsureCpuPixelsMain();
            op.Triangles?.Texture?.EnsureCpuPixelsMain();
            switch (op.Kind)
            {
                case BlitzDrawOpKind.Clear:
                    surface.Clear(op.R, op.G, op.Bl, 255);
                    break;
                case BlitzDrawOpKind.Rect:
                    surface.FillRect(op.A - ox, op.B - oy, op.C, op.D, op.E != 0, op.R, op.G, op.Bl);
                    break;
                case BlitzDrawOpKind.Line:
                    surface.DrawLine(op.A - ox, op.B - oy, op.C - ox, op.D - oy, op.R, op.G, op.Bl);
                    break;
                case BlitzDrawOpKind.Oval:
                    surface.DrawOval(op.A - ox, op.B - oy, op.C, op.D, op.E != 0, op.R, op.G, op.Bl);
                    break;
                case BlitzDrawOpKind.Plot:
                    surface.Plot(op.A - ox, op.B - oy, op.R, op.G, op.Bl);
                    break;
                case BlitzDrawOpKind.Text when op.Text != null && op.Font != null:
                    Draw_RasterizeTextToBufferMain(surface, op.Font, op.A - ox, op.B - oy, op.Text, op.C != 0, op.D != 0, op.R, op.G, op.Bl);
                    break;
                case BlitzDrawOpKind.DrawImage when op.Buffer != null:
                    surface.CopyRectFrom(op.Buffer.Rgba, op.Buffer.Width, op.Buffer.Height, 0, 0, op.Buffer.Width, op.Buffer.Height, op.A - ox, op.B - oy,
                        false, op.Buffer.ColorKeyEnabled, op.Buffer.MaskR, op.Buffer.MaskG, op.Buffer.MaskB, op.Buffer.HasSourceAlpha);
                    break;
                case BlitzDrawOpKind.DrawBlock when op.Buffer != null:
                    surface.CopyRectFrom(op.Buffer.Rgba, op.Buffer.Width, op.Buffer.Height, 0, 0, op.Buffer.Width, op.Buffer.Height, op.A - ox, op.B - oy, true);
                    break;
                case BlitzDrawOpKind.DrawImageRect when op.Buffer != null:
                    surface.CopyRectFrom(op.Buffer.Rgba, op.Buffer.Width, op.Buffer.Height, op.C, op.D, op.E, op.F, op.A - ox, op.B - oy,
                        false, op.Buffer.ColorKeyEnabled, op.Buffer.MaskR, op.Buffer.MaskG, op.Buffer.MaskB, op.Buffer.HasSourceAlpha);
                    break;
                case BlitzDrawOpKind.DrawBlockRect when op.Buffer != null:
                    surface.CopyRectFrom(op.Buffer.Rgba, op.Buffer.Width, op.Buffer.Height, op.C, op.D, op.E, op.F, op.A - ox, op.B - oy, true);
                    break;
                case BlitzDrawOpKind.DrawTriangles when op.Triangles != null:
                    Draw_SoftwareRasterizeTriangles(surface, op.Triangles, ox, oy);
                    break;
            }
        }
        return surface.Rgba;
    }

    private static void Draw_SoftwareRasterizeTriangles(BlitzPixelBuffer dst, BlitzOverlayTriangles tris, int ox, int oy)
    {
        var tex = tris.Texture;
        int blend = tris.BlendMode;
        for (int t = 0; t + 2 < tris.Points.Length; t += 3)
        {
            Vector2 p0 = new(tris.Points[t].X - ox, tris.Points[t].Y - oy);
            Vector2 p1 = new(tris.Points[t + 1].X - ox, tris.Points[t + 1].Y - oy);
            Vector2 p2 = new(tris.Points[t + 2].X - ox, tris.Points[t + 2].Y - oy);
            Vector2 uv0 = tris.Uvs[t], uv1 = tris.Uvs[t + 1], uv2 = tris.Uvs[t + 2];
            Godot.Color c0 = tris.Colors[t], c1 = tris.Colors[t + 1], c2 = tris.Colors[t + 2];

            float area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
            if (MathF.Abs(area) < 1e-5f) continue;
            float invArea = 1f / area;

            int minX = Math.Clamp((int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))), 0, dst.Width - 1);
            int maxX = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))), 0, dst.Width - 1);
            int minY = Math.Clamp((int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))), 0, dst.Height - 1);
            int maxY = Math.Clamp((int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))), 0, dst.Height - 1);

            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    float px = x + 0.5f;
                    float w0 = ((p1.X - px) * (p2.Y - py) - (p2.X - px) * (p1.Y - py)) * invArea;
                    float w1 = ((p2.X - px) * (p0.Y - py) - (p0.X - px) * (p2.Y - py)) * invArea;
                    float w2 = 1f - w0 - w1;
                    if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;

                    float r = c0.R * w0 + c1.R * w1 + c2.R * w2;
                    float g = c0.G * w0 + c1.G * w1 + c2.G * w2;
                    float b = c0.B * w0 + c1.B * w1 + c2.B * w2;
                    float a = c0.A * w0 + c1.A * w1 + c2.A * w2;

                    if (tex != null)
                    {
                        float u = uv0.X * w0 + uv1.X * w1 + uv2.X * w2;
                        float v = uv0.Y * w0 + uv1.Y * w1 + uv2.Y * w2;
                        SampleBilinear(tex, u, v, out float tr, out float tg, out float tb, out float ta);
                        r = Math.Min(1, r * tr + tris.Additive.X);
                        g = Math.Min(1, g * tg + tris.Additive.Y);
                        b = Math.Min(1, b * tb + tris.Additive.Z);
                        a *= ta;
                    }

                    int idx = (y * dst.Width + x) * 4;
                    float alpha = Math.Clamp(a, 0f, 1f);
                    if (blend == 2)
                    {
                        float mr = 1f - alpha + r * alpha;
                        float mg = 1f - alpha + g * alpha;
                        float mb = 1f - alpha + b * alpha;
                        dst.Rgba[idx] = (byte)Math.Clamp((int)(dst.Rgba[idx] * mr), 0, 255);
                        dst.Rgba[idx + 1] = (byte)Math.Clamp((int)(dst.Rgba[idx + 1] * mg), 0, 255);
                        dst.Rgba[idx + 2] = (byte)Math.Clamp((int)(dst.Rgba[idx + 2] * mb), 0, 255);
                        dst.Rgba[idx + 3] = 255;
                    }
                    else if (blend == 3)
                    {
                        dst.Rgba[idx] = (byte)Math.Clamp(dst.Rgba[idx] + (int)(r * 255f * alpha), 0, 255);
                        dst.Rgba[idx + 1] = (byte)Math.Clamp(dst.Rgba[idx + 1] + (int)(g * 255f * alpha), 0, 255);
                        dst.Rgba[idx + 2] = (byte)Math.Clamp(dst.Rgba[idx + 2] + (int)(b * 255f * alpha), 0, 255);
                        dst.Rgba[idx + 3] = 255;
                    }
                    else if (alpha >= 0.999f)
                    {
                        dst.Rgba[idx] = (byte)Math.Clamp((int)(r * 255f), 0, 255);
                        dst.Rgba[idx + 1] = (byte)Math.Clamp((int)(g * 255f), 0, 255);
                        dst.Rgba[idx + 2] = (byte)Math.Clamp((int)(b * 255f), 0, 255);
                        dst.Rgba[idx + 3] = 255;
                    }
                    else if (alpha > 0f)
                    {
                        float inv = 1f - alpha;
                        dst.Rgba[idx] = (byte)Math.Clamp((int)(r * 255f * alpha + dst.Rgba[idx] * inv), 0, 255);
                        dst.Rgba[idx + 1] = (byte)Math.Clamp((int)(g * 255f * alpha + dst.Rgba[idx + 1] * inv), 0, 255);
                        dst.Rgba[idx + 2] = (byte)Math.Clamp((int)(b * 255f * alpha + dst.Rgba[idx + 2] * inv), 0, 255);
                        dst.Rgba[idx + 3] = 255;
                    }
                }
            }
        }
    }

    private static void SampleBilinear(BlitzPixelBuffer tex, float u, float v, out float r, out float g, out float b, out float a)
    {
        float fu = u * tex.Width - 0.5f;
        float fv = v * tex.Height - 0.5f;
        int x0 = Math.Clamp((int)MathF.Floor(fu), 0, tex.Width - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fv), 0, tex.Height - 1);
        int x1 = Math.Min(x0 + 1, tex.Width - 1);
        int y1 = Math.Min(y0 + 1, tex.Height - 1);
        float fx = Math.Clamp(fu - x0, 0f, 1f);
        float fy = Math.Clamp(fv - y0, 0f, 1f);
        int i00 = (y0 * tex.Width + x0) * 4, i10 = (y0 * tex.Width + x1) * 4;
        int i01 = (y1 * tex.Width + x0) * 4, i11 = (y1 * tex.Width + x1) * 4;
        var d = tex.Rgba;
        float w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
        r = (d[i00] * w00 + d[i10] * w10 + d[i01] * w01 + d[i11] * w11) / 255f;
        g = (d[i00 + 1] * w00 + d[i10 + 1] * w10 + d[i01 + 1] * w01 + d[i11 + 1] * w11) / 255f;
        b = (d[i00 + 2] * w00 + d[i10 + 2] * w10 + d[i01 + 2] * w01 + d[i11 + 2] * w11) / 255f;
        a = (d[i00 + 3] * w00 + d[i10 + 3] * w10 + d[i01 + 3] * w01 + d[i11 + 3] * w11) / 255f;
    }

    private static int Draw_LoadImageMain(string bmpfile)
    {
        using Godot.Image? raw = Draw_TryLoadRawImageMain(PathFor(bmpfile));
        if (raw == null || raw.GetWidth() <= 0 || raw.GetHeight() <= 0) return 0;
        int w = raw.GetWidth(), h = raw.GetHeight();
        bool hasAlpha = raw.DetectAlpha() != Godot.Image.AlphaMode.None;
        raw.Convert(Godot.Image.Format.Rgba8);
        var buf = RegisterBuffer(w, h, raw.GetData(), hasSourceAlpha: hasAlpha, colorKeyEnabled: !hasAlpha);
        int hx = _autoMidHandle ? w / 2 : 0;
        int hy = _autoMidHandle ? h / 2 : 0;
        return Draw_RegisterImage(new BlitzImageRecord(w, h, [buf], hx, hy));
    }

    private static int Draw_LoadAnimImageMain(string file, int fw, int fh, int first, int count)
    {
        using Godot.Image? raw = Draw_TryLoadRawImageMain(PathFor(file));
        if (raw == null || raw.GetWidth() <= 0 || raw.GetHeight() <= 0) return 0;
        int sw = raw.GetWidth(), sh = raw.GetHeight();
        int cols = sw / fw, rows = sh / fh;
        if (cols <= 0 || rows <= 0 || first + count > cols * rows) return 0;
        bool hasAlpha = raw.DetectAlpha() != Godot.Image.AlphaMode.None;
        raw.Convert(Godot.Image.Format.Rgba8);
        byte[] srcRgba = raw.GetData();
        var frames = new BlitzPixelBuffer[count];
        for (int i = 0; i < count; i++)
        {
            int cell = first + i;
            int cx = (cell % cols) * fw;
            int cy = (cell / cols) * fh;
            var fb = RegisterBuffer(fw, fh, null, hasSourceAlpha: hasAlpha, colorKeyEnabled: !hasAlpha);
            fb.CopyRectFrom(srcRgba, sw, sh, cx, cy, fw, fh, 0, 0, rawCopy: true);
            frames[i] = fb;
        }
        int hx = _autoMidHandle ? fw / 2 : 0;
        int hy = _autoMidHandle ? fh / 2 : 0;
        return Draw_RegisterImage(new BlitzImageRecord(fw, fh, frames, hx, hy));
    }

    internal static Godot.Image? Draw_TryLoadRawImageMain(string resolved)
    {
        string? candidate = Draw_FindReadablePathMain(resolved);
        if (candidate == null) return null;

        byte[]? bytes = null;
        try
        {
            if (File.Exists(candidate)) bytes = File.ReadAllBytes(candidate);
            else if (Godot.FileAccess.FileExists(candidate)) bytes = Godot.FileAccess.GetFileAsBytes(candidate);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (bytes is { Length: >= 4 })
        {
            var fromBytes = Draw_DecodeImageBytesMain(bytes);
            if (fromBytes != null) return fromBytes;
        }

        var image = new Godot.Image();
        if (image.Load(candidate) == Error.Ok && !image.IsEmpty())
        {
            if (image.IsCompressed()) image.Decompress();
            if (image.HasMipmaps()) image.ClearMipmaps();
            return image;
        }
        image.Dispose();
        return null;
    }

    private static Godot.Image? Draw_DecodeImageBytesMain(byte[] bytes)
    {
        var image = new Godot.Image();
        Error err = Error.FileUnrecognized;

        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G')
            err = image.LoadPngFromBuffer(bytes);
        else if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            err = image.LoadJpgFromBuffer(bytes);
        else if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            err = image.LoadBmpFromBuffer(bytes);
        else if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
            err = image.LoadWebpFromBuffer(bytes);
        else if (bytes.Length >= 4 && bytes[0] == (byte)'D' && bytes[1] == (byte)'D' && bytes[2] == (byte)'S' && bytes[3] == (byte)' ')
            err = image.LoadDdsFromBuffer(bytes);

        if (err == Error.Ok && !image.IsEmpty())
        {
            if (image.IsCompressed()) image.Decompress();
            if (image.HasMipmaps()) image.ClearMipmaps();
            return image;
        }

        if (bytes.Length >= 18 && (bytes[2] is 1 or 2 or 3 or 9 or 10 or 11))
        {
            err = image.LoadTgaFromBuffer(bytes);
            if (err == Error.Ok && !image.IsEmpty())
            {
                if (image.IsCompressed()) image.Decompress();
                if (image.HasMipmaps()) image.ClearMipmaps();
                return image;
            }
        }

        image.Dispose();
        return null;
    }

    private static string? Draw_FindReadablePathMain(string resolved)
    {
        if (File.Exists(resolved) || Godot.FileAccess.FileExists(resolved)) return resolved;
        string normalized = resolved.Replace('\\', '/');
        if (!string.Equals(normalized, resolved, StringComparison.Ordinal) && (File.Exists(normalized) || Godot.FileAccess.FileExists(normalized)))
            return normalized;
        if (normalized.StartsWith("res://", StringComparison.OrdinalIgnoreCase) || normalized.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
        {
            string globalized = ProjectSettings.GlobalizePath(normalized);
            if (!string.IsNullOrWhiteSpace(globalized) && File.Exists(globalized)) return globalized;
        }
        return null;
    }
}
