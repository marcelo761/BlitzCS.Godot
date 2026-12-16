#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;

namespace BlitzCS.GodotHost;

internal sealed class BlitzTextureRecord
{
    public string Name { get; set; }
    public int Flags { get; set; }
    public int Blend { get; set; } = 2; // Blitz3D default: multiply
    public int CoordSet { get; set; }
    public float OffsetU { get; set; }
    public float OffsetV { get; set; }
    public float ScaleU { get; set; } = 1f;
    public float ScaleV { get; set; } = 1f;
    public float Angle { get; set; }
    public int PublicHandles;
    public BlitzPixelBuffer[] Frames { get; }
    public int Width => Frames[0].Width;
    public int Height => Frames[0].Height;
    public bool HasAlpha => (Flags & 6) != 0 || Frames[0].HasSourceAlpha;
    public bool Masked => (Flags & 4) != 0;

    public BlitzTextureRecord(string name, int flags, BlitzPixelBuffer[] frames)
    {
        Name = name;
        Flags = flags;
        Frames = frames;
    }

    public BlitzPixelBuffer GetFrame(int frame) => Frames[Math.Clamp(frame, 0, Frames.Length - 1)];

    public Texture2D GetGodotTextureMain(int frame)
    {
        var buf = GetFrame(frame);
        // Only persistent mesh materials need rebinding when feedback targets swap.
        if (buf.GpuBackingActive) buf.GpuTextureUsedByMaterial = true;
        return Masked ? buf.GetMaskedTextureMain() : buf.GetOpaqueTextureMain();
    }
}

internal sealed class BlitzMaterial
{
    public Godot.Color Color = Colors.White;
    public float Shininess;
    public int Blend = 1; // 1=alpha, 2=multiply, 3=add
    public int Effects;   // 1=fullbright, 2=vertex colors, 4=flat, 8=no fog, 16=double-sided, 32=force alpha
    public (BlitzTextureRecord? Texture, int Frame)[] Layers = new (BlitzTextureRecord?, int)[8];

    public BlitzMaterial Copy()
    {
        var copy = new BlitzMaterial
        {
            Color = Color,
            Shininess = Shininess,
            Blend = Blend,
            Effects = Effects
        };
        Array.Copy(Layers, copy.Layers, Layers.Length);
        return copy;
    }

    public bool Matches(BlitzMaterial other)
    {
        if (Color != other.Color || Shininess != other.Shininess || Blend != other.Blend || Effects != other.Effects)
            return false;
        for (int i = 0; i < Layers.Length; i++)
            if (!ReferenceEquals(Layers[i].Texture, other.Layers[i].Texture) || Layers[i].Frame != other.Layers[i].Frame)
                return false;
        return true;
    }
}

public static partial class Commands
{
    private static readonly object _texLock = new();
    private static readonly Dictionary<int, BlitzTextureRecord> Textures = [];
    private static readonly Dictionary<int, BlitzMaterial> Brushes = [];
    private static readonly Dictionary<(bool Unshaded, bool DoubleSided, int BlendMode, bool NoFog, bool Transparent), Shader> BlitzShaders = [];
    private static int nextTexture, nextBrush;
    private static float _textureLodBias;

    private static Shader GetOrCreateBlitzShaderMain(bool unshaded, bool doubleSided, int blendMode, bool noFog, bool transparent)
    {
        var key = (unshaded, doubleSided, blendMode, noFog, transparent);
        if (BlitzShaders.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached))
            return cached;

        var modes = new List<string>();
        if (unshaded) modes.Add("unshaded");
        if (doubleSided) modes.Add("cull_disabled");
        if (noFog) modes.Add("fog_disabled");
        if (blendMode == 2) modes.Add("blend_mul");
        else if (blendMode == 3) modes.Add("blend_add");
        else modes.Add("blend_mix");
        if (transparent || blendMode is 2 or 3) modes.Add("depth_draw_never");

        var code = new StringBuilder();
        code.AppendLine("shader_type spatial;");
        code.Append("render_mode ").Append(string.Join(", ", modes)).AppendLine(";");
        code.AppendLine("uniform vec4 albedo_color = vec4(1.0, 1.0, 1.0, 1.0);");
        code.AppendLine("uniform bool use_vertex_color = false;");
        code.AppendLine("uniform bool alpha_scissor = false;");
        code.AppendLine("uniform int layer_count = 0;");
        for (int i = 0; i < 4; i++)
        {
            code.AppendLine($"uniform sampler2D tex{i} : source_color;");
            code.AppendLine($"uniform int blend{i} = 0;");
            code.AppendLine($"uniform int uvset{i} = 0;");
            code.AppendLine($"uniform vec2 uv_off{i} = vec2(0.0);");
            code.AppendLine($"uniform vec2 uv_scale{i} = vec2(1.0);");
            code.AppendLine($"uniform float uv_rot{i} = 0.0;");
        }
        code.AppendLine("vec2 xform_uv(vec2 uv, vec2 off, vec2 scl, float rot) {");
        code.AppendLine("    vec2 p = (uv - off) / max(abs(scl), vec2(0.0001)) * sign(scl);");
        code.AppendLine("    float c = cos(rot); float s = sin(rot);");
        code.AppendLine("    return vec2(p.x * c - p.y * s, p.x * s + p.y * c);");
        code.AppendLine("}");
        code.AppendLine("void fragment() {");
        code.AppendLine("    vec4 col = albedo_color;");
        code.AppendLine("    if (use_vertex_color) { col *= COLOR; }");
        for (int i = 0; i < 4; i++)
        {
            code.AppendLine($"    if (layer_count > {i} && blend{i} != 0) {{");
            code.AppendLine($"        vec2 u = xform_uv(uvset{i} == 0 ? UV : UV2, uv_off{i}, uv_scale{i}, uv_rot{i});");
            code.AppendLine($"        vec4 t = texture(tex{i}, u);");
            code.AppendLine($"        if (blend{i} == 1) {{ col.rgb = mix(col.rgb, t.rgb, t.a); col.a *= t.a; }}");
            code.AppendLine($"        else if (blend{i} == 2) {{ col.rgb *= t.rgb; col.a *= t.a; }}");
            code.AppendLine($"        else if (blend{i} == 3) {{ col.rgb += t.rgb; }}");
            code.AppendLine($"        else if (blend{i} == 5) {{ col.rgb *= t.rgb * 2.0; col.a *= t.a; }}");
            code.AppendLine("    }");
        }
        code.AppendLine("    if (alpha_scissor && col.a < 0.5) discard;");
        code.AppendLine("    ALBEDO = col.rgb;");
        if (transparent || blendMode is 2 or 3)
            code.AppendLine("    ALPHA = clamp(col.a, 0.0, 1.0);");
        code.AppendLine("}");

        var shader = new Shader { Code = code.ToString() };
        BlitzShaders[key] = shader;
        return shader;
    }

    internal static Material BuildGodotMaterialMain(BlitzMaterial surfaceMat, BlitzMeshRecord meshRec)
    {
        var color = surfaceMat.Color;
        if (meshRec.HasEntityColor)
            color = new Godot.Color(meshRec.EntityMaterial.Color.R, meshRec.EntityMaterial.Color.G, meshRec.EntityMaterial.Color.B, color.A);
        if (meshRec.HasEntityAlpha)
            color.A = meshRec.EntityMaterial.Color.A;

        int effects = surfaceMat.Effects | (meshRec.HasEntityFX ? meshRec.EntityMaterial.Effects : 0);
        int blend = meshRec.HasEntityBlend ? meshRec.EntityMaterial.Blend : surfaceMat.Blend;
        float shininess = MathF.Max(surfaceMat.Shininess, meshRec.EntityMaterial.Shininess);

        // Compose layers: entity texture slots override surface texture slots when set.
        var activeLayers = new List<(BlitzTextureRecord Tex, int Frame)>(4);
        for (int i = 0; i < 8 && activeLayers.Count < 4; i++)
        {
            var layer = meshRec.HasEntityTexture && meshRec.EntityMaterial.Layers[i].Texture != null
                ? meshRec.EntityMaterial.Layers[i]
                : surfaceMat.Layers[i];
            if (layer.Texture != null && layer.Texture.Blend != 0)
                activeLayers.Add((layer.Texture, layer.Frame));
        }

        bool unshaded = (effects & 1) != 0;
        bool useVertexColor = (effects & 2) != 0;
        bool noFog = (effects & 8) != 0;
        bool doubleSided = (effects & 16) != 0;
        bool forceAlpha = (effects & 32) != 0;
        bool masked = activeLayers.Count > 0 && activeLayers.Any(l => l.Tex.Masked);
        bool transparent = forceAlpha || color.A < 0.999f || blend is 2 or 3
            || activeLayers.Any(l => (l.Tex.Flags & 2) != 0);

        // Fast path: 0 or 1 standard layer with UV0 and no UV rotation -> StandardMaterial3D.
        if (activeLayers.Count <= 1 && (activeLayers.Count == 0
            || (activeLayers[0].Tex.CoordSet == 0 && activeLayers[0].Tex.Blend is 1 or 2 && MathF.Abs(activeLayers[0].Tex.Angle) < 0.001f)))
        {
            var std = new StandardMaterial3D
            {
                AlbedoColor = color,
                ShadingMode = unshaded ? BaseMaterial3D.ShadingModeEnum.Unshaded : BaseMaterial3D.ShadingModeEnum.PerPixel,
                CullMode = doubleSided ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back,
                VertexColorUseAsAlbedo = useVertexColor,
                DisableFog = noFog,
                Roughness = Math.Clamp(1f - shininess, 0.05f, 1f),
                BlendMode = blend switch
                {
                    2 => BaseMaterial3D.BlendModeEnum.Mul,
                    3 => BaseMaterial3D.BlendModeEnum.Add,
                    _ => BaseMaterial3D.BlendModeEnum.Mix
                },
                Transparency = masked && !transparent ? BaseMaterial3D.TransparencyEnum.AlphaScissor
                    : transparent ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled
            };
            if (meshRec.Order != 0)
            {
                std.RenderPriority = Math.Clamp(-meshRec.Order, -128, 127);
                if (meshRec.Order < 0) std.NoDepthTest = true;
            }
            if (activeLayers.Count == 1)
            {
                var (tex, frame) = activeLayers[0];
                std.AlbedoTexture = tex.GetGodotTextureMain(frame);
                if (tex.ScaleU != 1f || tex.ScaleV != 1f)
                    std.Uv1Scale = new Vector3(1f / MathF.Max(MathF.Abs(tex.ScaleU), 0.0001f) * MathF.Sign(tex.ScaleU),
                        1f / MathF.Max(MathF.Abs(tex.ScaleV), 0.0001f) * MathF.Sign(tex.ScaleV), 1f);
                if (tex.OffsetU != 0f || tex.OffsetV != 0f)
                    std.Uv1Offset = new Vector3(-tex.OffsetU, -tex.OffsetV, 0f);
            }
            return std;
        }

        // Multi-layer / custom TextureBlend / UV2 / rotated texture path -> Blitz3D spatial shader.
        var shader = GetOrCreateBlitzShaderMain(unshaded, doubleSided, blend, noFog, transparent);
        var sm = new ShaderMaterial { Shader = shader };
        if (meshRec.Order != 0) sm.RenderPriority = Math.Clamp(-meshRec.Order, -128, 127);
        sm.SetShaderParameter("albedo_color", color);
        sm.SetShaderParameter("use_vertex_color", useVertexColor);
        sm.SetShaderParameter("alpha_scissor", masked && !transparent);
        sm.SetShaderParameter("layer_count", activeLayers.Count);
        for (int i = 0; i < activeLayers.Count; i++)
        {
            var (tex, frame) = activeLayers[i];
            sm.SetShaderParameter($"tex{i}", tex.GetGodotTextureMain(frame));
            int effectiveBlend = tex.Blend == 4 ? 0 : tex.Blend; // DOT3 bump handled gracefully without darkening albedo
            sm.SetShaderParameter($"blend{i}", effectiveBlend);
            sm.SetShaderParameter($"uvset{i}", tex.CoordSet != 0 ? 1 : 0);
            sm.SetShaderParameter($"uv_off{i}", new Vector2(tex.OffsetU, tex.OffsetV));
            sm.SetShaderParameter($"uv_scale{i}", new Vector2(tex.ScaleU, tex.ScaleV));
            sm.SetShaderParameter($"uv_rot{i}", tex.Angle * MathF.PI / 180f);
        }
        return sm;
    }

    public static int CreateTexture(int texWidth, int texHeight, int flags = 0, int frames = 1)
    {
        if (texWidth <= 0 || texHeight <= 0 || frames <= 0)
            throw new ArgumentOutOfRangeException(nameof(texWidth));
        var buffers = new BlitzPixelBuffer[frames];
        bool hasAlpha = (flags & 2) != 0;
        bool masked = (flags & 4) != 0;
        bool mipmaps = (flags & 8) != 0;
        for (int i = 0; i < frames; i++)
        {
            var rgba = new byte[checked(texWidth * texHeight * 4)];
            if (!hasAlpha)
                for (int p = 3; p < rgba.Length; p += 4) rgba[p] = 255;
            buffers[i] = RegisterBuffer(texWidth, texHeight, rgba, hasSourceAlpha: hasAlpha, colorKeyEnabled: masked, generateMipmaps: mipmaps);
            buffers[i].OpaqueBlackPadding = !hasAlpha && !masked;
        }
        var rec = new BlitzTextureRecord("", flags, buffers);
        lock (_texLock)
        {
            rec.PublicHandles++;
            Textures.Add(++nextTexture, rec);
            return nextTexture;
        }
    }

    private static readonly Blitz3DCS.Engine.TextureFilters Filters = new();
    public static void TextureFilter(string match, int flags = 0) => Run(() => Filters.Add(match, flags));
    public static void ClearTextureFilters() => Run(Filters.Clear);

    public static int LoadTexture(string file, int flags = 1) => Call(() =>
    {
        if (string.IsNullOrWhiteSpace(file)) return 0;
        flags = Filters.Apply(file, flags);
        string path = PathFor(file);
        using var raw = Draw_TryLoadRawImageMain(path);
        if (raw == null || raw.GetWidth() <= 0 || raw.GetHeight() <= 0) return 0;
        int w = raw.GetWidth(), h = raw.GetHeight();
        bool hasAlpha = (flags & 2) != 0 || raw.DetectAlpha() != Godot.Image.AlphaMode.None;
        bool masked = (flags & 4) != 0;
        bool mipmaps = (flags & 8) != 0;
        raw.Convert(Godot.Image.Format.Rgba8);
        BlitzPixelBuffer buf;
        if (!masked && DisplayServer.GetName() != "headless")
        {
            lock (_drawLock) buf = new BlitzPixelBuffer(_nextBufferHandle++, raw, hasAlpha, mipmaps);
        }
        else
            buf = RegisterBuffer(w, h, raw.GetData(), hasSourceAlpha: hasAlpha, colorKeyEnabled: masked, generateMipmaps: mipmaps);
        var rec = new BlitzTextureRecord(file, flags, [buf]);
        lock (_texLock)
        {
            rec.PublicHandles++;
            Textures.Add(++nextTexture, rec);
            return nextTexture;
        }
    });

    public static int LoadAnimTexture(string file, int flags, int frameWidth, int frameHeight, int first, int count) => Call(() =>
    {
        if (string.IsNullOrWhiteSpace(file) || frameWidth <= 0 || frameHeight <= 0 || first < 0 || count <= 0) return 0;
        flags = Filters.Apply(file, flags);
        string path = PathFor(file);
        using var raw = Draw_TryLoadRawImageMain(path);
        if (raw == null || raw.GetWidth() <= 0 || raw.GetHeight() <= 0) return 0;
        int sw = raw.GetWidth(), sh = raw.GetHeight();
        int cols = sw / frameWidth, rows = sh / frameHeight;
        if (cols <= 0 || rows <= 0 || first + count > cols * rows) return 0;
        bool hasAlpha = (flags & 2) != 0 || raw.DetectAlpha() != Godot.Image.AlphaMode.None;
        bool masked = (flags & 4) != 0;
        bool mipmaps = (flags & 8) != 0;
        raw.Convert(Godot.Image.Format.Rgba8);
        byte[] srcRgba = raw.GetData();
        var frames = new BlitzPixelBuffer[count];
        for (int i = 0; i < count; i++)
        {
            int cell = first + i;
            int cx = (cell % cols) * frameWidth;
            int cy = (cell / cols) * frameHeight;
            var fb = RegisterBuffer(frameWidth, frameHeight, null, hasSourceAlpha: hasAlpha, colorKeyEnabled: masked, generateMipmaps: mipmaps);
            fb.CopyRectFrom(srcRgba, sw, sh, cx, cy, frameWidth, frameHeight, 0, 0, rawCopy: true);
            frames[i] = fb;
        }
        var rec = new BlitzTextureRecord(file, flags, frames);
        lock (_texLock)
        {
            rec.PublicHandles++;
            Textures.Add(++nextTexture, rec);
            return nextTexture;
        }
    });

    public static void FreeTexture(int texture)
    {
        if (texture <= 0) return;
        BlitzTextureRecord? removed;
        lock (_texLock)
        {
            if (!Textures.Remove(texture, out removed) || --removed.PublicHandles != 0) return;
            foreach (var f in removed.Frames) UnregisterBuffer(f.Handle);
        }
    }

    public static int TextureWidth(int texture) { lock (_texLock) return Textures.TryGetValue(texture, out var t) ? t.Width : 0; }
    public static int TextureHeight(int texture) { lock (_texLock) return Textures.TryGetValue(texture, out var t) ? t.Height : 0; }
    public static string TextureName(int texture) { lock (_texLock) return Textures.TryGetValue(texture, out var t) ? t.Name : ""; }
    public static int TextureBuffer(int texture, int frame = 0)
    {
        BlitzPixelBuffer buffer;
        lock (_texLock)
        {
            if (!Textures.TryGetValue(texture, out var t))
                throw new ArgumentException($"Texture {texture} does not exist.");
            buffer = t.GetFrame(frame);
        }
        return buffer.FileSource ? ExposeTextureBuffer(buffer) : buffer.Handle;
    }

    // Keep the common path free of dispatches and closure allocations. The
    // first request must materialize the pixels on the rendering thread.
    private static int ExposeTextureBuffer(BlitzPixelBuffer buffer) => Call(() =>
    {
        buffer.ExposePixelsMain();
        lock (_drawLock) _buffers[buffer.Handle] = buffer;
        return buffer.Handle;
    });

    public static void TextureBlend(int texture, int blend) => Run(() =>
    {
        BlitzTextureRecord? t;
        lock (_texLock) Textures.TryGetValue(texture, out t);
        if (t != null && t.Blend != blend) { t.Blend = blend; MarkMeshesUsingTextureDirtyMain(t); }
    });
    public static void TextureCoords(int texture, int coordSet) => Run(() =>
    {
        BlitzTextureRecord? t;
        lock (_texLock) Textures.TryGetValue(texture, out t);
        if (t != null && t.CoordSet != coordSet) { t.CoordSet = coordSet; MarkMeshesUsingTextureDirtyMain(t); }
    });
    public static void PositionTexture(int texture, float u, float v) => Run(() =>
    {
        BlitzTextureRecord? t;
        lock (_texLock) Textures.TryGetValue(texture, out t);
        if (t != null && (t.OffsetU != u || t.OffsetV != v)) { t.OffsetU = u; t.OffsetV = v; MarkMeshesUsingTextureDirtyMain(t); }
    });
    public static void ScaleTexture(int texture, float u, float v) => Run(() =>
    {
        BlitzTextureRecord? t;
        lock (_texLock) Textures.TryGetValue(texture, out t);
        if (t != null && (t.ScaleU != u || t.ScaleV != v)) { t.ScaleU = u; t.ScaleV = v; MarkMeshesUsingTextureDirtyMain(t); }
    });
    public static void RotateTexture(int texture, float angle) => Run(() =>
    {
        BlitzTextureRecord? t;
        lock (_texLock) Textures.TryGetValue(texture, out t);
        if (t != null && t.Angle != angle) { t.Angle = angle; MarkMeshesUsingTextureDirtyMain(t); }
    });

    public static void TextureBumpEnvMat(int texture, int x, int y, float value) { }
    public static void TextureBumpEnvScale(int texture, float scale) { }
    public static void TextureBumpEnvOffset(int texture, float offset) { }
    public static void TextureLodBias(float bias) => _textureLodBias = bias;

    public static int ActiveTextures() { lock (_texLock) return Textures.Count; }

    public static int TotalVidMem()
    {
        long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return (int)Math.Clamp(bytes > 0 ? bytes / 2 : 512L * 1024 * 1024, 64L * 1024 * 1024, int.MaxValue);
    }

    public static int AvailVidMem()
    {
        long total = TotalVidMem();
        long used;
        lock (_texLock) used = Textures.Values.Sum(t => (long)t.Width * t.Height * 4 * t.Frames.Length);
        return (int)Math.Clamp(Math.Max(total - used, 32L * 1024 * 1024), 0, int.MaxValue);
    }

    public static int CreateBrush(float red = 255, float green = 255, float blue = 255) => Call(() =>
    {
        var brush = new BlitzMaterial { Color = Rgb(red, green, blue) };
        Brushes.Add(++nextBrush, brush);
        return nextBrush;
    });

    public static int LoadBrush(string file, int flags = 1, float uScale = 1, float vScale = 1)
    {
        int tex = LoadTexture(file, flags);
        if (tex == 0) return 0;
        ScaleTexture(tex, uScale, vScale);
        int brush = CreateBrush();
        BrushTexture(brush, tex, 0, 0);
        FreeTexture(tex);
        return brush;
    }

    public static void FreeBrush(int brush) => Run(() =>
    {
        if (brush > 0) Brushes.Remove(brush);
    });

    public static void BrushColor(int brush, float red, float green, float blue) => Run(() =>
    {
        if (Brushes.TryGetValue(brush, out var b))
            b.Color = new Godot.Color(Rgb(red, green, blue), b.Color.A);
    });

    public static void BrushAlpha(int brush, float alpha) => Run(() =>
    {
        if (Brushes.TryGetValue(brush, out var b))
            b.Color = new Godot.Color(b.Color.R, b.Color.G, b.Color.B, Math.Clamp(alpha, 0f, 1f));
    });

    public static void BrushShininess(int brush, float shininess) => Run(() =>
    {
        if (Brushes.TryGetValue(brush, out var b)) b.Shininess = shininess;
    });

    public static void BrushBlend(int brush, int blend) => Run(() =>
    {
        if (Brushes.TryGetValue(brush, out var b)) b.Blend = blend;
    });

    public static void BrushFX(int brush, int effects) => Run(() =>
    {
        if (Brushes.TryGetValue(brush, out var b)) b.Effects = effects;
    });

    public static void BrushTexture(int brush, int texture, int frame = 0, int index = 0) => Run(() =>
    {
        if ((uint)index >= 8 || !Brushes.TryGetValue(brush, out var b)) return;
        BlitzTextureRecord? rec = null;
        if (texture != 0) lock (_texLock) Textures.TryGetValue(texture, out rec);
        b.Layers[index] = (rec, texture == 0 ? 0 : frame);
    });

    public static int GetBrushTexture(int brush, int index = 0) => Call(() =>
    {
        if ((uint)index >= 8 || !Brushes.TryGetValue(brush, out var b)) return 0;
        var tex = b.Layers[index].Texture;
        if (tex == null) return 0;
        lock (_texLock)
        {
            // Detach before exposing a mutable buffer, including when the original
            // model texture is still used by another independently loaded mesh.
            if (tex.Frames[0] is { ModelSource: true } source)
            {
                tex.Frames[0] = RegisterBuffer(source.Width, source.Height, source.CopyModelPixelsMain(),
                    source.HasSourceAlpha, source.ColorKeyEnabled, source.GenerateMipmaps, expose: false);
                MarkMeshesUsingTextureDirtyMain(tex);
            }
            if (tex.PublicHandles++ == 0)
            {
                lock (_drawLock)
                    foreach (var frame in tex.Frames)
                        if (!frame.FileSource) _buffers[frame.Handle] = frame;
            }
            Textures.Add(++nextTexture, tex);
            return nextTexture;
        }
    });

    public static int GetSurfaceBrush(int surface) => Call(() =>
    {
        if (!DynamicSurfaces.TryGetValue(surface, out var s)) return 0;
        Brushes.Add(++nextBrush, s.Material.Copy());
        return nextBrush;
    });

    public static int GetEntityBrush(int entity) => Call(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return 0;
        Brushes.Add(++nextBrush, m.EntityMaterial.Copy());
        return nextBrush;
    });

    public static void PaintSurface(int surface, int brush) => Run(() =>
    {
        if (!DynamicSurfaces.TryGetValue(surface, out var s) || !Brushes.TryGetValue(brush, out var b)) return;
        s.Material = b.Copy();
        if (Meshes.TryGetValue(s.EntityId, out var m)) MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void PaintMesh(int mesh, int brush) => Run(() =>
    {
        if (!Meshes.TryGetValue(mesh, out var m) || !Brushes.TryGetValue(brush, out var b)) return;
        foreach (var s in m.Surfaces) s.Material = b.Copy();
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void PaintEntity(int entity, int brush) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m) || !Brushes.TryGetValue(brush, out var b)) return;
        m.EntityMaterial = b.Copy();
        m.HasEntityColor = true;
        m.HasEntityAlpha = true;
        m.HasEntityFX = true;
        m.HasEntityBlend = true;
        m.HasEntityTexture = b.Layers.Any(l => l.Texture != null);
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    private static void MarkMeshesUsingTextureDirtyMain(BlitzTextureRecord tex)
    {
        foreach (var rec in Meshes.Values)
        {
            bool uses = false;
            if (rec.HasEntityTexture)
                for (int i = 0; i < 8; i++)
                    if (ReferenceEquals(rec.EntityMaterial.Layers[i].Texture, tex)) { uses = true; break; }
            if (!uses)
            {
                foreach (var s in rec.Surfaces)
                {
                    for (int i = 0; i < 8; i++)
                        if (ReferenceEquals(s.Material.Layers[i].Texture, tex)) { uses = true; break; }
                    if (uses) break;
                }
            }
            if (uses) MarkMeshMaterialDirty(rec, colorAlphaOnly: false);
        }
    }

    private static void ResetTexturesAndBrushes()
    {
        lock (_texLock)
        {
            foreach (var tex in Textures.Values.Distinct())
            {
                tex.PublicHandles = 0;
                foreach (var f in tex.Frames)
                {
                    f.DisposeTextures();
                    UnregisterBuffer(f.Handle);
                }
            }
            Filters.Reset();
            Textures.Clear();
        }
        Brushes.Clear();
        nextTexture = 0;
        nextBrush = 0;
        _textureLodBias = 0f;
    }
}
