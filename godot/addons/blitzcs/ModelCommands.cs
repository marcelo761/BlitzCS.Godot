#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Blitz3DCS.Engine;
using Blitz3DCS.Runtime;
using Godot;
using Matrix = System.Numerics.Matrix4x4;
using Vec = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private static readonly Dictionary<int, ModelPlayer> Players = [];

    public static int LoadMesh(string file, int parent = 0) => LoadModel(file, parent, false);
    public static int LoadAnimMesh(string file, int parent = 0) => LoadModel(file, parent, true);

    private static int LoadModel(string file, int parent, bool animated)
    {
        if (string.IsNullOrWhiteSpace(file)) return 0;
        var path = PathFor(file);
        if (!File.Exists(path)) return 0;
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[4];
        int headerRead = stream.Read(header);
        stream.Position = 0;
        bool isB3d = headerRead == 4 && header[0] == (byte)'B' && header[1] == (byte)'B' && header[2] == (byte)'3' && header[3] == (byte)'D';
        bool isX = headerRead == 4 && header[0] == (byte)'x' && header[1] == (byte)'o' && header[2] == (byte)'f' && header[3] == (byte)' ';
        B3dModel model;
        try
        {
            if (isB3d) model = B3dLoader.Load(stream);
            else if (isX) model = XModelLoader.Load(stream, animated);
            else model = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".b3d" => B3dLoader.Load(stream),
                ".x" => XModelLoader.Load(stream, animated),
                _ => throw new NotSupportedException($"Expected a B3D or X model, received {file}.")
            };
        }
        catch (InvalidDataException)
        {
            return 0;
        }
        return Call(() =>
        {
            var materials = BuildB3dMaterialsMain(model, path);
            var player = new ModelPlayer(model, materials, new B3dAnimationPlayback(model));
            var rec = CreateMeshRecordMain(parent);
            player.PopulateSurfaces(rec, createSurfaces: true);
            if (rec.Surfaces.Count == 0)
            {
                FreeEntityMain(rec.EntityId);
                return 0;
            }
            Scene.NameEntity(rec.EntityId, model.Root.Name);
            SyncMeshMain(rec);
            if (animated && player.Playback.SequenceCount > 0) Players.Add(rec.EntityId, player);
            return rec.EntityId;
        });
    }

    // Only pixel storage is shared. Each model keeps its own blend and UV state.
    private static readonly Dictionary<(string Path, int Flags, long Size, long Modified),
        WeakReference<BlitzPixelBuffer>> ModelImages = [];

    private static BlitzPixelBuffer? ModelImageMain(string path, int flags)
    {
        var file = new FileInfo(path);
        var key = (file.FullName, flags & 14, file.Length, file.LastWriteTimeUtc.Ticks);
        if (ModelImages.TryGetValue(key, out var weak) && weak.TryGetTarget(out var cached)) return cached;
        using var raw = Draw_TryLoadRawImageMain(path);
        if (raw == null || raw.GetWidth() <= 0 || raw.GetHeight() <= 0) return null;
        bool alpha = (flags & 2) != 0 || raw.DetectAlpha() != Godot.Image.AlphaMode.None;
        raw.Convert(Godot.Image.Format.Rgba8);
        var buffer = RegisterBuffer(raw.GetWidth(), raw.GetHeight(), raw.GetData(), hasSourceAlpha: alpha,
            colorKeyEnabled: (flags & 4) != 0, generateMipmaps: (flags & 8) != 0, expose: false);
        buffer.ModelSource = true;
        ModelImages[key] = new(buffer);
        return buffer;
    }

    private static BlitzMaterial[] BuildB3dMaterialsMain(B3dModel model, string path)
    {
        var texRecords = new BlitzTextureRecord?[model.Textures.Count];
        string dir = Path.GetDirectoryName(path)!;
        for (int i = 0; i < texRecords.Length; i++)
        {
            var b3dTex = model.Textures[i];
            var name = b3dTex.Name.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(name)) continue;
            var local = LegacyFiles.AssetPath(Path.Combine(dir, Path.GetFileName(name)));
            if (!File.Exists(local)) local = PathFor(name);
            if (!File.Exists(local)) continue;
            int flags = Filters.Apply(name, b3dTex.Flags);
            var buf = ModelImageMain(local, flags);
            if (buf == null) continue;
            var tr = new BlitzTextureRecord(name, flags, [buf])
            {
                Blend = b3dTex.Blend,
                CoordSet = (b3dTex.Flags & 0x10000) != 0 ? 1 : 0,
                OffsetU = b3dTex.Position.X,
                OffsetV = b3dTex.Position.Y,
                ScaleU = b3dTex.Scale.X == 0 ? 1f : b3dTex.Scale.X,
                ScaleV = b3dTex.Scale.Y == 0 ? 1f : b3dTex.Scale.Y,
                Angle = b3dTex.Rotation * 180f / MathF.PI
            };
            texRecords[i] = tr;
        }

        return model.Brushes.Select(brush =>
        {
            var c = brush.Color;
            var mat = new BlitzMaterial
            {
                Color = new Godot.Color(c.R, c.G, c.B, c.A),
                Shininess = brush.Shininess,
                Blend = brush.Blend == 0 ? 1 : brush.Blend,
                Effects = brush.Effects
            };
            for (int l = 0; l < Math.Min(8, brush.TextureIds.Count); l++)
            {
                int tid = brush.TextureIds[l];
                if (tid >= 0 && tid < texRecords.Length && texRecords[tid] != null)
                    mat.Layers[l] = (texRecords[tid], 0);
            }
            return mat;
        }).ToArray();
    }

    private sealed class ModelPlayer(B3dModel model, BlitzMaterial[] materials, B3dAnimationPlayback playback)
    {
        internal B3dAnimationPlayback Playback { get; } = playback;
        private readonly B3dPose pose = new(model);
        private readonly Dictionary<B3dNode, B3dSkinningBuffer> skins = [];
        private readonly Dictionary<B3dNode, (B3dVector3[] Pos, B3dVector3[] Norm, BlitzVertex[] Verts)> scratch = [];
        private float lastTime = float.NaN;
        private int lastSeq = -1;
        public ModelPlayer Copy() => new(model, materials, Playback.Copy());

        internal void PopulateSurfaces(BlitzMeshRecord rec, bool createSurfaces)
        {
            if (Playback.SequenceCount > 0) Playback.EvaluateInto(pose);
            else B3dAnimationEvaluator.EvaluateInto(model, 0, pose);
            lastTime = Playback.SequenceTime;
            lastSeq = Playback.SequenceIndex;

            int surfaceCursor = 0;
            foreach (var node in pose.Nodes)
            {
                if (node.Source.Mesh is not { } source) continue;
                Matrix normalMatrix = Matrix.Invert(node.ModelMatrix, out var inverse)
                    ? Matrix.Transpose(inverse)
                    : Matrix.Identity;

                int count = source.Vertices.Count;
                if (!skins.TryGetValue(node.Source, out var skin))
                    skins.Add(node.Source, skin = new B3dSkinningBuffer(pose, node.Source));
                var initialize = !scratch.TryGetValue(node.Source, out var buf) || buf.Pos.Length != count;
                if (initialize)
                    scratch[node.Source] = buf = (new B3dVector3[count], new B3dVector3[count], new BlitzVertex[count]);
                var positions = buf.Pos;
                var normals = buf.Norm;
                var verts = buf.Verts;
                skin.DeformInto(pose, positions, normals);

                for (int i = 0; i < count; i++)
                {
                    var p = positions[i];
                    var n = normals[i];
                    Vec pt = Vec.Transform(new Vec(p.X, p.Y, p.Z), node.ModelMatrix);
                    Vec dir = Vec.TransformNormal(new Vec(n.X, n.Y, n.Z), normalMatrix);
                    if (dir.LengthSquared() > 1e-12f) dir = Vec.Normalize(dir);
                    else dir = Vec.Zero;
                    if (!initialize)
                    {
                        verts[i].Pos = pt;
                        verts[i].Normal = dir;
                        continue;
                    }
                    var v = source.Vertices[i];
                    var col = v.Color is { } c ? new Godot.Color(c.R, c.G, c.B, c.A) : Colors.White;
                    Vector2 uv0 = v.TextureCoordinates.Count > 0 && v.TextureCoordinates[0] is [var u0, var t0, ..] ? new Vector2(u0, t0) : Vector2.Zero;
                    Vector2 uv1 = v.TextureCoordinates.Count > 1 && v.TextureCoordinates[1] is [var u1, var t1, ..] ? new Vector2(u1, t1) : uv0;
                    verts[i] = new BlitzVertex(pt, dir, col, uv0, uv1);
                }

                foreach (var group in source.TriangleGroups)
                {
                    if (group.Triangles.Count == 0) continue;
                    BlitzSurface surf;
                    if (createSurfaces)
                    {
                        int brushId = group.BrushId >= 0 ? group.BrushId : source.BrushId;
                        var mat = brushId >= 0 && brushId < materials.Length ? materials[brushId].Copy() : new BlitzMaterial();
                        surf = CreateSurfaceCore(rec, mat);
                        surf.EditVertices().AddRange(verts);
                        foreach (var tri in group.Triangles)
                        {
                            surf.EditIndices().Add(tri.A);
                            surf.EditIndices().Add(tri.B);
                            surf.EditIndices().Add(tri.C);
                        }
                    }
                    else
                    {
                        if (surfaceCursor >= rec.Surfaces.Count) break;
                        surf = rec.Surfaces[surfaceCursor];
                        if (surf.Vertices.Count == count)
                        {
                            verts.AsSpan().CopyTo(CollectionsMarshal.AsSpan(surf.EditVertices()));
                        }
                        else
                        {
                            surf.EditVertices().Clear();
                            surf.EditVertices().AddRange(verts);
                        }
                    }
                    surfaceCursor++;
                    surf.Dirty = true;
                }
            }
            MarkMeshGeometryDirty(rec, collisionDirty: createSurfaces);
        }

        internal void Refresh(int entity, bool force = false)
        {
            if (!force && Playback.SequenceIndex == lastSeq && MathF.Abs(Playback.SequenceTime - lastTime) < 1e-4f)
                return;
            if (!Meshes.TryGetValue(entity, out var rec)) return;
            Game.ProfSkinRefreshes++;
            // CPU skinning touches only BlitzCS records, so it runs on the BASIC thread while
            // Godot renders; the next RenderWorld uploads the dirty mesh once.
            PopulateSurfaces(rec, createSurfaces: false);
        }
    }

    public static void UpdateWorld(float elapsed = 1)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (id, player) in Players)
        {
            if (!player.Playback.IsAnimating) continue;
            player.Playback.Update(elapsed);
            player.Refresh(id);
        }
        UpdateMd2(elapsed);
        SyncDirtyCollisions();
        LegacyScene.UpdateWorld(elapsed);
        if (Spatial.Active) Run(UpdateSpatialMain);
        Game.ProfUpdateWorldMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    public static void Animate(int entity, int mode = 1, float speed = 1, int sequence = 0, float transition = 0)
    {
        if (!Players.TryGetValue(entity, out var player)) return;
        player.Playback.Animate((B3dAnimationMode)mode, speed, sequence);
    }

    public static void SetAnimTime(int entity, float time, int sequence = 0)
    {
        if (!Players.TryGetValue(entity, out var player)) return;
        player.Playback.SetAnimTime(time, sequence);
        player.Refresh(entity);
    }

    public static int ExtractAnimSeq(int entity, int firstFrame, int lastFrame, int sequence = 0)
    {
        var playback = Players[entity].Playback;
        var offset = playback.GetSequenceRange(sequence).FirstFrame;
        return playback.AddSequenceRange(checked(offset + firstFrame), checked(offset + lastFrame));
    }

    public static int AnimSeq(int entity) => Players.GetValueOrDefault(entity)?.Playback.SequenceIndex ?? -1;
    public static float AnimTime(int entity) => Players.GetValueOrDefault(entity)?.Playback.SequenceTime ?? -1;
    public static int AnimLength(int entity) => Players.GetValueOrDefault(entity)?.Playback.SequenceLength ?? -1;
    public static int Animating(int entity) => Players.GetValueOrDefault(entity)?.Playback.IsAnimating == true ? 1 : 0;
}
