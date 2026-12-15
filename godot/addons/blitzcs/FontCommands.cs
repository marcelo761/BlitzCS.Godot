#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

namespace BlitzCS.GodotHost;

internal sealed class BlitzFontRecord
{
    public Font Font { get; }
    public int PixelSize { get; }
    public int LineHeight { get; }
    public int MaxCharWidth { get; }
    public float Ascent { get; }
    public bool OwnsFont { get; }
    private readonly Dictionary<(Rid, long), GlyphBitmap> _glyphCache = new();
    private readonly Dictionary<string, PositionedGlyph[]> _layouts = new();

    internal readonly record struct GlyphBitmap(int Width, int Height, int OffsetX, int OffsetY, byte[]? Alpha);
    internal readonly record struct PositionedGlyph(GlyphBitmap Bitmap, Vector2 Position);

    public BlitzFontRecord(Font font, int pixelSize, bool ownsFont)
    {
        Font = font;
        PixelSize = Math.Max(1, pixelSize);
        OwnsFont = ownsFont;
        Ascent = font.GetAscent(PixelSize);
        LineHeight = Math.Max(1, (int)MathF.Ceiling(font.GetHeight(PixelSize)));
        int maxW = 1;
        for (int c = 32; c <= 126; c++)
        {
            int w = (int)MathF.Ceiling(font.GetStringSize(((char)c).ToString(), HorizontalAlignment.Left, -1f, PixelSize).X);
            if (w > maxW) maxW = w;
        }
        MaxCharWidth = maxW;
    }

    internal int MeasureWidthMain(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return (int)MathF.Ceiling(Font.GetStringSize(text, HorizontalAlignment.Left, -1f, PixelSize).X);
    }

    // Use the same whole-line shaping as DrawString. Rounding a separately
    // measured width for each character makes long strings grow by many pixels.
    internal PositionedGlyph[] LayoutMain(string text)
    {
        if (_layouts.TryGetValue(text, out var cached)) return cached;
        using var line = new TextLine();
        line.AddString(text, Font, PixelSize);
        var server = TextServerManager.GetPrimaryInterface();
        var glyphs = server.ShapedTextGetGlyphs(line.GetRid());
        var result = new List<PositionedGlyph>(glyphs.Count);
        float pen = 0;
        foreach (var item in glyphs)
        {
            var rid = item["font_rid"].AsRid();
            var index = item["index"].AsInt64();
            var offset = item["offset"].AsVector2();
            float advance = item["advance"].AsSingle();
            int repeat = item["repeat"].AsInt32();
            var bitmap = rid.IsValid && index != 0 ? GetGlyphMain(server, rid, index) : default;
            for (int i = 0; i < repeat; i++)
            {
                if (bitmap.Alpha != null)
                    result.Add(new PositionedGlyph(bitmap, new Vector2(pen, 0) + offset));
                pen += advance;
            }
        }
        var layout = result.ToArray();
        // Bound the cache for changing counters, chat and generated text.
        if (text.Length <= 256)
        {
            if (_layouts.Count >= 256) _layouts.Clear();
            _layouts[text] = layout;
        }
        return layout;
    }

    private GlyphBitmap GetGlyphMain(TextServer ts, Rid fontRid, long glyphIndex)
    {
        var key = (fontRid, glyphIndex);
        if (_glyphCache.TryGetValue(key, out var cached)) return cached;
        GlyphBitmap bitmap = default;
        var sizeVec = new Vector2I(PixelSize, 0);
        var glyphSize = ts.FontGetGlyphSize(fontRid, sizeVec, glyphIndex);
        int texIdx = (int)ts.FontGetGlyphTextureIdx(fontRid, sizeVec, glyphIndex);
        if (texIdx >= 0 && glyphSize.X > 0 && glyphSize.Y > 0)
        {
            using var atlas = ts.FontGetTextureImage(fontRid, sizeVec, texIdx);
            if (atlas != null && !atlas.IsEmpty())
            {
                var uv = ts.FontGetGlyphUVRect(fontRid, sizeVec, glyphIndex);
                var offset = ts.FontGetGlyphOffset(fontRid, sizeVec, glyphIndex);
                int ux = Math.Clamp((int)MathF.Floor(uv.Position.X), 0, atlas.GetWidth() - 1);
                int uy = Math.Clamp((int)MathF.Floor(uv.Position.Y), 0, atlas.GetHeight() - 1);
                int gw = Math.Clamp((int)MathF.Round(uv.Size.X), 0, atlas.GetWidth() - ux);
                int gh = Math.Clamp((int)MathF.Round(uv.Size.Y), 0, atlas.GetHeight() - uy);
                if (gw > 0 && gh > 0)
                {
                    var fmt = atlas.GetFormat();
                    var alpha = new byte[gw * gh];
                    for (int y = 0; y < gh; y++)
                    {
                        for (int x = 0; x < gw; x++)
                        {
                            var px = atlas.GetPixel(ux + x, uy + y);
                            float a = fmt is Godot.Image.Format.L8 or Godot.Image.Format.R8 ? px.R : px.A;
                            alpha[y * gw + x] = (byte)Math.Clamp((int)MathF.Round(a * 255f), 0, 255);
                        }
                    }
                    bitmap = new GlyphBitmap(gw, gh, (int)MathF.Round(offset.X), (int)MathF.Round(offset.Y), alpha);
                }
            }
        }
        _glyphCache[key] = bitmap;
        return bitmap;
    }

    public void DisposeFont()
    {
        _layouts.Clear();
        _glyphCache.Clear();
        if (OwnsFont && GodotObject.IsInstanceValid(Font))
            Font.Dispose();
    }
}

public static partial class Commands
{
    private static readonly Dictionary<int, BlitzFontRecord> _fonts = new();
    private static int _nextFontHandle = 1;
    private static int _defaultFontHandle;
    private static int _currentFontHandle;
    private static string? _fallbackSystemTtf;

    public static int LoadFont(string name, int height = 12, int bold = 0, int italic = 0, int underline = 0)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Call(() => Font_LoadMain(name, height, bold != 0, italic != 0));
    }

    public static void FreeFont(int font)
    {
        if (font <= 0) return;
        Run(() =>
        {
            if (font == _defaultFontHandle || !_fonts.Remove(font, out var record)) return;
            if (_currentFontHandle == font) _currentFontHandle = _defaultFontHandle;
            record.DisposeFont();
        });
    }

    public static void SetFont(int font)
    {
        Run(() =>
        {
            if (!_fonts.ContainsKey(font))
                throw new ArgumentException($"Font {font} does not exist.", nameof(font));
            _currentFontHandle = font;
        });
    }

    public static int GetFont() => Call(() =>
    {
        Font_EnsureDefaultMain();
        return _currentFontHandle;
    });

    public static int FontWidth() => Call(() => Font_GetCurrentMain().MaxCharWidth);
    public static int FontHeight() => Call(() => Font_GetCurrentMain().LineHeight);

    internal static BlitzFontRecord Font_GetCurrentMain()
    {
        Font_EnsureDefaultMain();
        return _fonts.TryGetValue(_currentFontHandle, out var record) ? record : _fonts[_defaultFontHandle];
    }

    private static void Font_EnsureDefaultMain()
    {
        if (_defaultFontHandle != 0 && _fonts.ContainsKey(_defaultFontHandle)) return;
        int handle = Font_LoadMain("Courier New", 16, false, false);
        _defaultFontHandle = handle;
        if (_currentFontHandle == 0) _currentFontHandle = handle;
    }

    private static int Font_LoadMain(string name, int height, bool bold, bool italic)
    {
        // Blitz3D font height is full cell height; scale to FreeType pixel size so metrics match legacy UI boxes.
        int pixelSize = Math.Max(1, (int)MathF.Round(Math.Max(height, 1) * 0.82f));
        Font? loaded = Font_TryLoadFontResourceMain(name, bold, italic);
        bool owns = loaded != null;
        loaded ??= ThemeDB.FallbackFont;
        if (loaded == null) throw new InvalidOperationException("Godot fallback font is unavailable.");

        if (bold || italic)
        {
            var variation = new FontVariation { BaseFont = loaded };
            if (bold) variation.VariationEmbolden = 0.35f;
            if (italic) variation.VariationTransform = new Transform2D(1f, 0f, -0.25f, 1f, 0f, 0f);
            loaded = variation;
            owns = true;
        }

        int handle = _nextFontHandle++;
        _fonts[handle] = new BlitzFontRecord(loaded, pixelSize, owns);
        return handle;
    }

    private static Font? Font_TryLoadFontResourceMain(string name, bool bold, bool italic)
    {
        string? file = Font_ResolveFilePath(name);
        if (file != null)
        {
            var fontFile = new FontFile();
            if (fontFile.LoadDynamicFont(file) == Error.Ok)
                return fontFile;
            fontFile.Dispose();
        }

        // Try Godot's OS font discovery by family name.
        if (!string.IsNullOrWhiteSpace(name))
        {
            string family = Path.GetFileNameWithoutExtension(name);
            string sysPath = OS.GetSystemFontPath(family, bold ? 700 : 400, 100, italic);
            if (!string.IsNullOrWhiteSpace(sysPath) && File.Exists(sysPath))
            {
                var fontFile = new FontFile();
                if (fontFile.LoadDynamicFont(sysPath) == Error.Ok)
                    return fontFile;
                fontFile.Dispose();
            }
        }

        // Fallback to a reliable local system TTF so TextServer glyph rasterization works even headless.
        string? fallback = Font_FindFallbackSystemTtf();
        if (fallback != null)
        {
            var fontFile = new FontFile();
            if (fontFile.LoadDynamicFont(fallback) == Error.Ok)
                return fontFile;
            fontFile.Dispose();
        }

        return null;
    }

    private static string? Font_ResolveFilePath(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string candidate = PathFor(name);
        if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static string? Font_FindFallbackSystemTtf()
    {
        if (_fallbackSystemTtf != null) return _fallbackSystemTtf.Length > 0 ? _fallbackSystemTtf : null;
        try
        {
            if (Directory.Exists("/usr/share/fonts"))
            {
                var ttf = Directory.EnumerateFiles("/usr/share/fonts", "*.ttf", SearchOption.AllDirectories)
                    .OrderByDescending(p => p.Contains("Mono", StringComparison.OrdinalIgnoreCase) || p.Contains("Cour", StringComparison.OrdinalIgnoreCase))
                    .ThenBy(p => p.Length)
                    .FirstOrDefault();
                _fallbackSystemTtf = ttf ?? "";
                return ttf;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _fallbackSystemTtf = "";
        return null;
    }

    private static void ResetFonts()
    {
        foreach (var record in _fonts.Values) record.DisposeFont();
        _fonts.Clear();
        _nextFontHandle = 1;
        _defaultFontHandle = 0;
        _currentFontHandle = 0;
    }
}
