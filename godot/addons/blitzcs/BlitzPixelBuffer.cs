#nullable enable

using System;
using Godot;

namespace BlitzCS.GodotHost;

internal sealed class BlitzPixelBuffer
{
    public int Handle { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    private byte[]? _rgba;
    // Until TextureBuffer is requested, file textures can upload directly from
    // the decoded image. Mutable BASIC buffers always have worker-owned pixels.
    private Godot.Image? _pendingUpload;
    internal bool FileSource { get; private set; }
    internal bool ModelSource { get; set; }
    internal int ResidentBytes => _rgba?.Length ?? 0;
    public byte[] Rgba
    {
        get => _rgba ??= (ModelSource || FileSource) ? ReadTexturePixelsMain() : new byte[checked(Width * Height * 4)];
        private set => _rgba = value;
    }

    private byte[] ReadTexturePixelsMain()
    {
        using var image = _pendingUpload ?? _opaqueTexture!.GetImage();
        _pendingUpload = null;
        if (image == null || image.IsEmpty()) throw new InvalidOperationException("Missing texture pixels.");
        if (image.HasMipmaps()) image.ClearMipmaps();
        return image.GetData();
    }

    internal byte[] CopyModelPixelsMain() => _rgba == null ? ReadTexturePixelsMain() : (byte[])_rgba.Clone();

    internal void ExposePixelsMain()
    {
        _ = Rgba;
        FileSource = false;
    }

    public bool HasSourceAlpha { get; set; }
    public bool ColorKeyEnabled { get; set; }
    public byte MaskR { get; set; }
    public byte MaskG { get; set; }
    public byte MaskB { get; set; }
    public bool GenerateMipmaps { get; set; }
    public bool Locked { get; set; }
    public bool Dirty { get; set; } = true;

    private ImageTexture? _opaqueTexture;
    private ImageTexture? _maskedTexture;
    private int _opaqueW, _opaqueH;
    private int _maskedW, _maskedH;
    private bool _opaqueDirty = true;
    private bool _maskedDirty = true;

    // Optional zero-readback GPU render target (for CopyRect from BackBuffer -> TextureBuffer).
    private SubViewport? _gpuTargetVp;
    private Camera3D? _gpuTargetCam;
    private SubViewport? _gpuCamSrcVp;
    private SubViewport? _gpuSourceVp;
    private Commands.GpuCopyPass? _gpuSourcePass;
    private int _gpuSourcePassFlip;
    private Rect2I _gpuSourceRegion;
    private Vector2I _gpuDestination;
    private TextureRect? _gpuBlitRect;
    private ColorRect? _gpuBlitBackground;
    private AtlasTexture? _gpuBlitAtlas;
    private (SubViewport? Viewport, TextureRect? Rect, ColorRect? Background, AtlasTexture? Atlas) _alternateBlitTarget;
    internal bool GpuTextureUsedByMaterial { get; set; }
    internal int GpuSubmissionFlip { get; set; } = -1;

    internal void SwapGpuBlitTarget()
    {
        var previous = (_gpuTargetVp, _gpuBlitRect, _gpuBlitBackground, _gpuBlitAtlas);
        (_gpuTargetVp, _gpuBlitRect, _gpuBlitBackground, _gpuBlitAtlas) = _alternateBlitTarget;
        _alternateBlitTarget = previous;
    }

    internal bool GpuBackingActive { get; private set; }
    internal bool CpuPixelsStale { get; private set; }

    public BlitzPixelBuffer(int handle, int width, int height, byte[]? initialRgba = null, bool hasSourceAlpha = false, bool colorKeyEnabled = false, bool generateMipmaps = false)
    {
        Handle = handle;
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Rgba = NormalizeRgbaSize(Width, Height, initialRgba);
        HasSourceAlpha = hasSourceAlpha;
        ColorKeyEnabled = colorKeyEnabled;
        GenerateMipmaps = generateMipmaps;
        MarkDirty();
    }

    internal BlitzPixelBuffer(int handle, Godot.Image image, bool hasAlpha, bool mipmaps)
    {
        Handle = handle;
        Width = image.GetWidth();
        Height = image.GetHeight();
        HasSourceAlpha = hasAlpha;
        GenerateMipmaps = mipmaps;
        FileSource = true;
        _pendingUpload = new Godot.Image();
        _pendingUpload.CopyFrom(image);
    }

    private static byte[] NormalizeRgbaSize(int w, int h, byte[]? data)
    {
        int expected = checked(w * h * 4);
        if (data == null) return new byte[expected];
        if (data.Length == expected) return data;
        var trimmed = new byte[expected];
        Buffer.BlockCopy(data, 0, trimmed, 0, Math.Min(data.Length, expected));
        return trimmed;
    }

    internal bool OpaqueBlackPadding { get; set; }
    internal Rect2I? ScreenCopy { get; set; }
    internal Vector3? SolidRgb { get; private set; }

    internal bool HasBlackPadding(Rect2I region)
    {
        if (OpaqueBlackPadding && (!ScreenCopy.HasValue || ScreenCopy == region)) return true;
        if (CpuPixelsStale || _rgba == null) return false;

        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(_rgba.AsSpan());
        const uint opaqueBlack = 0xff000000; // RGBA8 on the supported little-endian platforms.
        int right = region.End.X;
        int bottom = region.End.Y;
        for (int y = 0; y < Height; y++)
        {
            var row = pixels.Slice(y * Width, Width);
            if (y < region.Position.Y || y >= bottom)
            {
                if (row.ContainsAnyExcept(opaqueBlack)) return false;
            }
            else if (row[..region.Position.X].ContainsAnyExcept(opaqueBlack) ||
                     row[right..].ContainsAnyExcept(opaqueBlack))
            {
                return false;
            }
        }
        return true;
    }

    public void MarkDirty()
    {
        OpaqueBlackPadding = false;
        ScreenCopy = null;
        SolidRgb = null;
        Dirty = true;
        _opaqueDirty = true;
        _maskedDirty = true;
        GpuBackingActive = false;
        CpuPixelsStale = false;
    }

    // Render a camera into its own viewport, then blit it into the target. Rendering
    // straight into the target would sample the target while it is the framebuffer when
    // the camera sees a surface using this texture (e.g. a security monitor).
    internal void UpdateGpuCameraTargetMain(Node prePassRoot, World3D world3d, int srcCameraId, SubViewport frame)
    {
        if (_gpuCamSrcVp == null || !GodotObject.IsInstanceValid(_gpuCamSrcVp))
        {
            _gpuCamSrcVp = new SubViewport
            {
                Name = $"BlitzTexCamVp_{Handle}",
                World3D = world3d,
                Size = new Vector2I(Width, Height),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always,
                TransparentBg = false,
                Disable3D = false
            };
            _gpuTargetCam = new Camera3D { Name = $"BlitzTexCam_{Handle}", Current = false };
            _gpuCamSrcVp.AddChild(_gpuTargetCam);
            prePassRoot.AddChild(_gpuCamSrcVp);
            prePassRoot.MoveChild(_gpuCamSrcVp, 0);
        }
        else if (_gpuCamSrcVp.Size != new Vector2I(Width, Height))
        {
            _gpuCamSrcVp.Size = new Vector2I(Width, Height);
        }
        Commands.Draw_SyncCameraToSubViewportMain(_gpuTargetCam!, srcCameraId);
        _gpuCamSrcVp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        UpdateGpuBlitTargetMain(prePassRoot, _gpuCamSrcVp.GetTexture(), 0, 0, Width, Height, 0, 0);
        OrderGpuPasses(_gpuCamSrcVp, frame);
    }

    internal void UpdateGpuBlitTargetMain(Node prePassRoot, Texture2D sourceTex, int sx, int sy, int sw, int sh, int dx, int dy)
    {
        if (_gpuTargetVp == null || !GodotObject.IsInstanceValid(_gpuTargetVp))
        {
            _gpuTargetVp = new SubViewport
            {
                Name = $"BlitzTexBlitVp_{Handle}",
                Size = new Vector2I(Width, Height),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always,
                TransparentBg = false,
                Disable3D = true
            };
            _gpuBlitBackground = null;
            _gpuBlitRect = new TextureRect
            {
                Name = $"BlitzTexBlitRect_{Handle}",
                StretchMode = TextureRect.StretchModeEnum.Scale,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            _gpuTargetVp.AddChild(_gpuBlitRect);
            prePassRoot.AddChild(_gpuTargetVp);
        }
        else
        {
            _gpuTargetVp.Disable3D = true;
            if (_gpuTargetVp.Size != new Vector2I(Width, Height))
                _gpuTargetVp.Size = new Vector2I(Width, Height);
            if (_gpuBlitRect == null || !GodotObject.IsInstanceValid(_gpuBlitRect))
            {
                _gpuBlitRect = new TextureRect
                {
                    Name = $"BlitzTexBlitRect_{Handle}",
                    StretchMode = TextureRect.StretchModeEnum.Scale,
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                    MouseFilter = Control.MouseFilterEnum.Ignore
                };
                _gpuTargetVp.AddChild(_gpuBlitRect);
            }
        }

        if (sx == 0 && sy == 0 && sw == sourceTex.GetWidth() && sh == sourceTex.GetHeight())
        {
            _gpuBlitRect!.Texture = sourceTex;
        }
        else
        {
            _gpuBlitAtlas ??= new AtlasTexture();
            _gpuBlitAtlas.Atlas = sourceTex;
            _gpuBlitAtlas.Region = new Rect2(sx, sy, sw, sh);
            _gpuBlitRect!.Texture = _gpuBlitAtlas;
        }
        bool hasPadding = dx != 0 || dy != 0 || sw != Width || sh != Height;
        if (hasPadding && _gpuBlitBackground == null)
        {
            _gpuBlitBackground = new ColorRect
            {
                Color = Colors.Black,
                MouseFilter = Control.MouseFilterEnum.Ignore,
                ZIndex = -1
            };
            _gpuTargetVp.AddChild(_gpuBlitBackground);
        }
        if (_gpuBlitBackground != null)
        {
            _gpuBlitBackground.Visible = hasPadding;
            _gpuBlitBackground.Size = new Vector2(Width, Height);
        }
        _gpuBlitRect.Visible = true;
        _gpuBlitRect.Position = new Vector2(dx, dy);
        _gpuBlitRect.Size = new Vector2(sw, sh);
        _gpuSourceRegion = new Rect2I(sx, sy, sw, sh);
        _gpuDestination = new Vector2I(dx, dy);
        _gpuTargetVp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        ScreenCopy = null;
        SolidRgb = null;
        OpaqueBlackPadding = hasPadding;
        GpuBackingActive = true;
        CpuPixelsStale = true;
        _rgba = null;
    }

    internal void OrderGpuPasses(SubViewport source, SubViewport frame, Commands.GpuCopyPass? pass = null)
    {
        // RenderingServer orders nested viewports before their consumers. Scene
        // tree sibling order alone can leave the presentation one frame behind.
        _gpuSourceVp = source;
        _gpuSourcePass = pass;
        _gpuSourcePassFlip = pass?.SubmittedFlip ?? -1;
        var target = _gpuTargetVp!.GetViewportRid();
        RenderingServer.ViewportSetParentViewport(target, frame.GetViewportRid());
        RenderingServer.ViewportSetParentViewport(source.GetViewportRid(), target);
    }

    internal void EnsureCpuPixelsMain()
    {
        if (!CpuPixelsStale) return;
        CpuPixelsStale = false;
        if (_gpuTargetVp == null || !GodotObject.IsInstanceValid(_gpuTargetVp)) return;
        if (DisplayServer.GetName() == "headless") return;
        Commands.InInternalForceDraw = true;
        Commands.ForceDrawCountSincePresent++;
        // A nested blit may still hold the previous frame until the next normal
        // draw. A synchronous CPU read can reconstruct it from its source pass.
        var pendingSource = _gpuSourceVp is { } source && GodotObject.IsInstanceValid(source) &&
            (_gpuSourcePass == null || _gpuSourcePass.SubmittedFlip == _gpuSourcePassFlip) &&
            source.RenderTargetUpdateMode == SubViewport.UpdateMode.Once ? source : null;
        try { RenderingServer.ForceDraw(false); }
        finally { Commands.InInternalForceDraw = false; }
        using var img = (pendingSource ?? _gpuTargetVp).GetTexture().GetImage();
        if (img == null || img.IsEmpty()) return;
        if (img.GetFormat() != Godot.Image.Format.Rgba8) img.Convert(Godot.Image.Format.Rgba8);
        if (img.HasMipmaps()) img.ClearMipmaps();
        byte[] data = img.GetData();
        if (pendingSource != null && (_gpuSourceRegion != new Rect2I(0, 0, Width, Height) ||
            _gpuDestination != Vector2I.Zero || img.GetWidth() != Width || img.GetHeight() != Height))
        {
            // Match the GPU blit's opaque black border without changing its backing.
            var snapshot = new BlitzPixelBuffer(0, Width, Height);
            snapshot.Clear(0, 0, 0);
            snapshot.CopyRectFrom(data, img.GetWidth(), img.GetHeight(),
                _gpuSourceRegion.Position.X, _gpuSourceRegion.Position.Y,
                _gpuSourceRegion.Size.X, _gpuSourceRegion.Size.Y, _gpuDestination.X, _gpuDestination.Y, rawCopy: true);
            Rgba = snapshot.Rgba;
        }
        else if (data.Length == checked(Width * Height * 4))
            Rgba = data;
        else
            CopyRectFrom(data, img.GetWidth(), img.GetHeight(), 0, 0, Math.Min(Width, img.GetWidth()), Math.Min(Height, img.GetHeight()), 0, 0, rawCopy: true);
    }

    public void ReplacePixels(int newWidth, int newHeight, byte[] newRgba, bool hasSourceAlpha)
    {
        Width = Math.Max(1, newWidth);
        Height = Math.Max(1, newHeight);
        Rgba = NormalizeRgbaSize(Width, Height, newRgba);
        HasSourceAlpha = hasSourceAlpha;
        MarkDirty();
    }

    public int ReadArgb(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return 0;
        int idx = (y * Width + x) * 4;
        return (Rgba[idx + 3] << 24) | (Rgba[idx] << 16) | (Rgba[idx + 1] << 8) | Rgba[idx + 2];
    }

    public void WriteArgb(int x, int y, int argb)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int idx = (y * Width + x) * 4;
        Rgba[idx] = (byte)((argb >> 16) & 0xFF);
        Rgba[idx + 1] = (byte)((argb >> 8) & 0xFF);
        Rgba[idx + 2] = (byte)(argb & 0xFF);
        Rgba[idx + 3] = (byte)((argb >> 24) & 0xFF);
        MarkDirty();
    }

    public void Clear(byte r, byte g, byte b, byte a = 255)
    {
        Span<byte> pixel = stackalloc byte[] { r, g, b, a };
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(Rgba.AsSpan())
            .Fill(System.Runtime.InteropServices.MemoryMarshal.Read<uint>(pixel));
        MarkDirty();
        SolidRgb = new Vector3(r / 255f, g / 255f, b / 255f);
        OpaqueBlackPadding = r == 0 && g == 0 && b == 0 && a == 255;
    }

    public void Plot(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int idx = (y * Width + x) * 4;
        Rgba[idx] = r;
        Rgba[idx + 1] = g;
        Rgba[idx + 2] = b;
        Rgba[idx + 3] = a;
        MarkDirty();
    }

    public void FillRect(int x, int y, int w, int h, bool solid, byte r, byte g, byte b)
    {
        if (w <= 0 || h <= 0) return;
        if (solid || w <= 2 || h <= 2)
        {
            int x0 = Math.Max(0, x);
            int y0 = Math.Max(0, y);
            int x1 = Math.Min(Width, x + w);
            int y1 = Math.Min(Height, y + h);
            for (int py = y0; py < y1; py++)
            {
                int row = py * Width * 4;
                for (int px = x0; px < x1; px++)
                {
                    int idx = row + px * 4;
                    Rgba[idx] = r;
                    Rgba[idx + 1] = g;
                    Rgba[idx + 2] = b;
                    Rgba[idx + 3] = 255;
                }
            }
        }
        else
        {
            FillRect(x, y, w, 1, true, r, g, b);
            FillRect(x, y + h - 1, w, 1, true, r, g, b);
            FillRect(x, y + 1, 1, h - 2, true, r, g, b);
            FillRect(x + w - 1, y + 1, 1, h - 2, true, r, g, b);
        }
        MarkDirty();
    }

    public void DrawLine(int x1, int y1, int x2, int y2, byte r, byte g, byte b)
    {
        int dx = Math.Abs(x2 - x1), sx = x1 < x2 ? 1 : -1;
        int dy = -Math.Abs(y2 - y1), sy = y1 < y2 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            if ((uint)x1 < (uint)Width && (uint)y1 < (uint)Height)
            {
                int idx = (y1 * Width + x1) * 4;
                Rgba[idx] = r;
                Rgba[idx + 1] = g;
                Rgba[idx + 2] = b;
                Rgba[idx + 3] = 255;
            }
            if (x1 == x2 && y1 == y2) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x1 += sx; }
            if (e2 <= dx) { err += dx; y1 += sy; }
        }
        MarkDirty();
    }

    public void DrawOval(int x, int y, int w, int h, bool solid, byte r, byte g, byte b)
    {
        if (w <= 0 || h <= 0) return;
        float cx = x + w * 0.5f;
        float cy = y + h * 0.5f;
        float rx = w * 0.5f;
        float ry = h * 0.5f;
        int x0 = Math.Max(0, x);
        int y0 = Math.Max(0, y);
        int x1 = Math.Min(Width, x + w);
        int y1 = Math.Min(Height, y + h);
        for (int py = y0; py < y1; py++)
        {
            float ny = (py + 0.5f - cy) / ry;
            for (int px = x0; px < x1; px++)
            {
                float nx = (px + 0.5f - cx) / rx;
                float d = nx * nx + ny * ny;
                if (solid ? d <= 1.0f : MathF.Abs(MathF.Sqrt(d) - 1.0f) <= MathF.Max(1f / rx, 1f / ry))
                {
                    int idx = (py * Width + px) * 4;
                    Rgba[idx] = r;
                    Rgba[idx + 1] = g;
                    Rgba[idx + 2] = b;
                    Rgba[idx + 3] = 255;
                }
            }
        }
        MarkDirty();
    }

    public void BlitGlyphAlpha(byte[] alpha, int gw, int gh, int dstX, int dstY, byte r, byte g, byte b)
    {
        for (int gy = 0; gy < gh; gy++)
        {
            int py = dstY + gy;
            if ((uint)py >= (uint)Height) continue;
            for (int gx = 0; gx < gw; gx++)
            {
                int px = dstX + gx;
                if ((uint)px >= (uint)Width) continue;
                int a = alpha[gy * gw + gx];
                if (a == 0) continue;
                int idx = (py * Width + px) * 4;
                if (a == 255)
                {
                    Rgba[idx] = r;
                    Rgba[idx + 1] = g;
                    Rgba[idx + 2] = b;
                    Rgba[idx + 3] = 255;
                }
                else
                {
                    int inv = 255 - a;
                    Rgba[idx] = (byte)((r * a + Rgba[idx] * inv) / 255);
                    Rgba[idx + 1] = (byte)((g * a + Rgba[idx + 1] * inv) / 255);
                    Rgba[idx + 2] = (byte)((b * a + Rgba[idx + 2] * inv) / 255);
                    Rgba[idx + 3] = (byte)Math.Min(255, a + Rgba[idx + 3] * inv / 255);
                }
            }
        }
        MarkDirty();
    }

    public void CopyRectFrom(byte[] srcRgba, int srcW, int srcH, int sx, int sy, int w, int h, int dx, int dy, bool rawCopy, bool colorKey = false, byte maskR = 0, byte maskG = 0, byte maskB = 0, bool srcHasAlpha = false)
    {
        if (w <= 0 || h <= 0) return;
        if (sx < 0) { dx -= sx; w += sx; sx = 0; }
        if (sy < 0) { dy -= sy; h += sy; sy = 0; }
        if (dx < 0) { sx -= dx; w += dx; dx = 0; }
        if (dy < 0) { sy -= dy; h += dy; dy = 0; }
        if (sx + w > srcW) w = srcW - sx;
        if (sy + h > srcH) h = srcH - sy;
        if (dx + w > Width) w = Width - dx;
        if (dy + h > Height) h = Height - dy;
        if (w <= 0 || h <= 0) return;

        bool selfOverlap = ReferenceEquals(srcRgba, Rgba);
        byte[] source = selfOverlap ? (byte[])srcRgba.Clone() : srcRgba;

        if (rawCopy)
        {
            int rowBytes = w * 4;
            for (int row = 0; row < h; row++)
            {
                Buffer.BlockCopy(source, ((sy + row) * srcW + sx) * 4, Rgba, ((dy + row) * Width + dx) * 4, rowBytes);
            }
        }
        else
        {
            for (int row = 0; row < h; row++)
            {
                int srcRow = ((sy + row) * srcW + sx) * 4;
                int dstRow = ((dy + row) * Width + dx) * 4;
                for (int col = 0; col < w; col++)
                {
                    int si = srcRow + col * 4;
                    int di = dstRow + col * 4;
                    byte sr = source[si], sg = source[si + 1], sb = source[si + 2], sa = source[si + 3];
                    if (colorKey && !srcHasAlpha && sr == maskR && sg == maskG && sb == maskB)
                        continue;
                    if (!srcHasAlpha || sa == 255)
                    {
                        Rgba[di] = sr; Rgba[di + 1] = sg; Rgba[di + 2] = sb; Rgba[di + 3] = 255;
                    }
                    else if (sa > 0)
                    {
                        int inv = 255 - sa;
                        Rgba[di] = (byte)((sr * sa + Rgba[di] * inv) / 255);
                        Rgba[di + 1] = (byte)((sg * sa + Rgba[di + 1] * inv) / 255);
                        Rgba[di + 2] = (byte)((sb * sa + Rgba[di + 2] * inv) / 255);
                        Rgba[di + 3] = (byte)Math.Min(255, sa + Rgba[di + 3] * inv / 255);
                    }
                }
            }
        }
        MarkDirty();
    }

    public Texture2D GetOpaqueTextureMain()
    {
        if (GpuBackingActive && _gpuTargetVp != null && GodotObject.IsInstanceValid(_gpuTargetVp))
            return _gpuTargetVp.GetTexture();

        if (!_opaqueDirty && _opaqueTexture != null && GodotObject.IsInstanceValid(_opaqueTexture))
            return _opaqueTexture;

        using var img = _pendingUpload ?? Godot.Image.CreateFromData(Width, Height, false, Godot.Image.Format.Rgba8, Rgba);
        _pendingUpload = null;
        if (GenerateMipmaps) img.GenerateMipmaps();

        if (_opaqueTexture != null && GodotObject.IsInstanceValid(_opaqueTexture) && _opaqueW == Width && _opaqueH == Height && !GenerateMipmaps)
        {
            _opaqueTexture.Update(img);
        }
        else
        {
            if (_opaqueTexture != null && GodotObject.IsInstanceValid(_opaqueTexture))
                _opaqueTexture.Dispose();
            _opaqueTexture = ImageTexture.CreateFromImage(img);
            _opaqueW = Width;
            _opaqueH = Height;
        }
        if (ModelSource && !ColorKeyEnabled && DisplayServer.GetName() != "headless")
            _rgba = null;
        _opaqueDirty = false;
        Dirty = _maskedDirty;
        return _opaqueTexture;
    }

    public Texture2D GetMaskedTextureMain()
    {
        if (GpuBackingActive && _gpuTargetVp != null && GodotObject.IsInstanceValid(_gpuTargetVp))
            return _gpuTargetVp.GetTexture();

        if (HasSourceAlpha || !ColorKeyEnabled)
            return GetOpaqueTextureMain();

        if (!_maskedDirty && _maskedTexture != null && GodotObject.IsInstanceValid(_maskedTexture))
            return _maskedTexture;

        byte[] keyed = new byte[Rgba.Length];
        for (int i = 0; i < Rgba.Length; i += 4)
        {
            byte r = Rgba[i], g = Rgba[i + 1], b = Rgba[i + 2];
            keyed[i] = r;
            keyed[i + 1] = g;
            keyed[i + 2] = b;
            keyed[i + 3] = (r == MaskR && g == MaskG && b == MaskB) ? (byte)0 : (byte)255;
        }
        using var img = Godot.Image.CreateFromData(Width, Height, false, Godot.Image.Format.Rgba8, keyed);
        if (GenerateMipmaps) img.GenerateMipmaps();

        if (_maskedTexture != null && GodotObject.IsInstanceValid(_maskedTexture) && _maskedW == Width && _maskedH == Height && !GenerateMipmaps)
        {
            _maskedTexture.Update(img);
        }
        else
        {
            if (_maskedTexture != null && GodotObject.IsInstanceValid(_maskedTexture))
                _maskedTexture.Dispose();
            _maskedTexture = ImageTexture.CreateFromImage(img);
            _maskedW = Width;
            _maskedH = Height;
        }
        _maskedDirty = false;
        Dirty = _opaqueDirty;
        return _maskedTexture;
    }

    public void DisposeTextures()
    {
        // ClearWorld can leave a brush holding the only copy of this image.
        // Let the last material release its reference-counted source.
        if (FileSource) return;
        if (_opaqueTexture != null && GodotObject.IsInstanceValid(_opaqueTexture))
            _opaqueTexture.Dispose();
        if (_maskedTexture != null && !ReferenceEquals(_maskedTexture, _opaqueTexture) && GodotObject.IsInstanceValid(_maskedTexture))
            _maskedTexture.Dispose();
        if (_gpuBlitAtlas != null && GodotObject.IsInstanceValid(_gpuBlitAtlas))
            _gpuBlitAtlas.Dispose();
        if (_gpuTargetVp != null && GodotObject.IsInstanceValid(_gpuTargetVp))
        {
            _gpuTargetVp.GetParent()?.RemoveChild(_gpuTargetVp);
            _gpuTargetVp.QueueFree();
        }
        if (_alternateBlitTarget.Atlas != null && GodotObject.IsInstanceValid(_alternateBlitTarget.Atlas))
            _alternateBlitTarget.Atlas.Dispose();
        if (_alternateBlitTarget.Viewport is { } alternate && GodotObject.IsInstanceValid(alternate))
        {
            alternate.GetParent()?.RemoveChild(alternate);
            alternate.QueueFree();
        }
        _alternateBlitTarget = default;
        if (_gpuCamSrcVp != null && GodotObject.IsInstanceValid(_gpuCamSrcVp))
        {
            _gpuCamSrcVp.GetParent()?.RemoveChild(_gpuCamSrcVp);
            _gpuCamSrcVp.QueueFree();
        }
        _gpuCamSrcVp = null;
        _gpuSourceVp = null;
        _gpuSourcePass = null;
        _opaqueTexture = null;
        _maskedTexture = null;
        _gpuBlitAtlas = null;
        _gpuBlitRect = null;
        _gpuBlitBackground = null;
        _gpuTargetCam = null;
        _gpuTargetVp = null;
        GpuBackingActive = false;
        CpuPixelsStale = false;
        _opaqueDirty = true;
        _maskedDirty = true;
    }
}
