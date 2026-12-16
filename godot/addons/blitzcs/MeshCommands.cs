#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Blitz3DCS.Engine;
using Godot;
using NumMat = System.Numerics.Matrix4x4;
using NumVec3 = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

internal struct BlitzVertex
{
    public NumVec3 Pos;
    public NumVec3 Normal;
    public Godot.Color Color;
    public Vector2 Uv0;
    public Vector2 Uv1;

    public BlitzVertex(NumVec3 pos, NumVec3 normal, Godot.Color color, Vector2 uv0, Vector2 uv1)
    {
        Pos = pos; Normal = normal; Color = color; Uv0 = uv0; Uv1 = uv1;
    }
}

// All material groups of a model node use the same vertex numbering.
// The player owns this list until a copied entity takes a snapshot.
internal sealed class ModelVertices
{
    internal readonly List<BlitzVertex> Values;
    internal bool HasSnapshot;

    internal ModelVertices(int count)
    {
        Values = new List<BlitzVertex>(count);
        CollectionsMarshal.SetCount(Values, count);
    }
}

internal sealed class BlitzSurface
{
    public int Handle { get; }
    public int EntityId { get; }
    private List<BlitzVertex> vertices = [];
    private List<int> indices = [];
    private bool sharedVertices, sharedIndices;
    private ModelVertices? modelVertices;

    public IReadOnlyList<BlitzVertex> Vertices => vertices;
    public IReadOnlyList<int> Indices => indices;
    public ReadOnlySpan<BlitzVertex> VertexSpan => CollectionsMarshal.AsSpan(vertices);

    internal void UseModelVertices(ModelVertices pose)
    {
        modelVertices = pose;
        vertices = pose.Values;
        // BASIC edits always detach, even for a node with just one group.
        sharedVertices = true;
    }

    public void ShareGeometryFrom(BlitzSurface source)
    {
        if (source.modelVertices is { } pose) pose.HasSnapshot = true;
        modelVertices = null;
        vertices = source.vertices;
        indices = source.indices;
        sharedVertices = source.sharedVertices = true;
        sharedIndices = source.sharedIndices = true;
    }

    public List<BlitzVertex> EditVertices()
    {
        if (sharedVertices)
        {
            modelVertices = null;
            vertices = new List<BlitzVertex>(vertices);
            sharedVertices = false;
        }
        return vertices;
    }

    public List<int> EditIndices()
    {
        if (sharedIndices)
        {
            indices = new List<int>(indices);
            sharedIndices = false;
        }
        return indices;
    }
    public BlitzMaterial Material { get; set; } = new();
    public bool Dirty { get; set; } = true;

    public BlitzSurface(int handle, int entityId, BlitzMaterial? material = null)
    {
        Handle = handle;
        EntityId = entityId;
        if (material != null) Material = material;
    }
}

internal sealed class BlitzSpriteState
{
    public float XScale = 1f;
    public float YScale = 1f;
    public float Rotation;
    public float XHandle;
    public float YHandle;
    public int ViewMode = 1;

    public BlitzSpriteState Copy() => new()
    {
        XScale = XScale, YScale = YScale, Rotation = Rotation,
        XHandle = XHandle, YHandle = YHandle, ViewMode = ViewMode
    };
}

internal sealed class BlitzMeshRecord
{
    public int EntityId { get; }
    public List<BlitzSurface> Surfaces { get; } = [];
    public BlitzMaterial EntityMaterial { get; set; } = new();
    public bool HasEntityColor;
    public bool HasEntityAlpha;
    public bool HasEntityFX;
    public bool HasEntityBlend;
    public bool HasEntityTexture;
    public int Order;
    public float FadeNear;
    public float FadeFar;
    public (NumVec3 Min, NumVec3 Max)? CullBox;
    public (NumVec3 Min, NumVec3 Max, bool HasBounds)? GeometryBounds;
    public BlitzSpriteState? Sprite;
    public int PlaneSegments;
    public AnimatedGeometry? AnimationStream;
    public bool GeometryDirty;
    public bool MaterialDirty;
    public bool ColorAlphaOnlyDirty;
    public bool CollisionDirty;
    public bool HasCollisionGeometry;
    // False once CopyEntity shares this ArrayMesh with another entity: never mutate it in place.
    public bool OwnsUniqueMesh = true;
    // True only when CachedMaterials were built for this record alone and may be edited in place.
    public bool MaterialsExclusive;
    public bool UsesSurfaceOverrides;
    public int CachedTriCount;
    public List<Material>? CachedMaterials;

    public BlitzMeshRecord(int entityId) => EntityId = entityId;
}

public static partial class Commands
{
    private static readonly Dictionary<int, BlitzMeshRecord> Meshes = [];
    private static readonly object _dirtyLock = new();
    private static readonly HashSet<BlitzMeshRecord> DirtyMeshes = [];
    private static readonly HashSet<BlitzMeshRecord> DirtyCollisions = [];
    private static int _lastSyncBatch;
    private static readonly Dictionary<int, BlitzSurface> DynamicSurfaces = [];
    private static int nextSurface;

    private static void MarkMeshGeometryDirty(BlitzMeshRecord rec, bool collisionDirty = true)
    {
        rec.GeometryBounds = null;
        if (collisionDirty) rec.AnimationStream = null;
        if (!rec.GeometryDirty)
        {
            rec.GeometryDirty = true;
            rec.ColorAlphaOnlyDirty = false;
            lock (_dirtyLock) DirtyMeshes.Add(rec);
        }
        if (collisionDirty && !rec.CollisionDirty)
        {
            rec.CollisionDirty = true;
            lock (_dirtyLock) DirtyCollisions.Add(rec);
        }
    }

    private static void MarkMeshMaterialDirty(BlitzMeshRecord rec, bool colorAlphaOnly = false)
    {
        bool wasDirty = rec.MaterialDirty;
        if (!wasDirty)
            rec.ColorAlphaOnlyDirty = colorAlphaOnly;
        else if (!colorAlphaOnly)
            rec.ColorAlphaOnlyDirty = false;
        rec.MaterialDirty = true;
        if (!wasDirty)
            lock (_dirtyLock) DirtyMeshes.Add(rec);
    }

    internal static void MarkMeshesUsingBufferDirtyMain(BlitzPixelBuffer buf)
    {
        foreach (var rec in Meshes.Values)
        {
            bool uses = false;
            if (rec.HasEntityTexture)
                for (int i = 0; i < 8; i++)
                    if (rec.EntityMaterial.Layers[i].Texture is { } t && t.Frames.Contains(buf)) { uses = true; break; }
            if (!uses)
            {
                foreach (var s in rec.Surfaces)
                {
                    for (int i = 0; i < 8; i++)
                        if (s.Material.Layers[i].Texture is { } t && t.Frames.Contains(buf)) { uses = true; break; }
                    if (uses) break;
                }
            }
            if (uses) MarkMeshMaterialDirty(rec, colorAlphaOnly: false);
        }
    }

    private static BlitzMeshRecord CreateMeshRecordMain(int parent)
    {
        var node = new MeshInstance3D { Mesh = new ArrayMesh(), Visible = false };
        int id = Attach(node, Scene.CreatePivot(parent));
        var rec = new BlitzMeshRecord(id);
        Meshes[id] = rec;
        return rec;
    }

    private static BlitzSurface CreateSurfaceCore(BlitzMeshRecord meshRec, BlitzMaterial? material = null)
    {
        int handle = --nextSurface;
        var surf = new BlitzSurface(handle, meshRec.EntityId, material ?? new BlitzMaterial());
        meshRec.Surfaces.Add(surf);
        DynamicSurfaces[handle] = surf;
        MarkMeshGeometryDirty(meshRec);
        MarkMeshMaterialDirty(meshRec, colorAlphaOnly: false);
        return surf;
    }

    public static int CreateMesh(int parent = 0) => Call(() => CreateMeshRecordMain(parent).EntityId);

    public static int CopyMesh(int mesh, int parent = 0) => Call(() =>
    {
        if (!Meshes.TryGetValue(mesh, out var src))
            throw new ArgumentException($"Entity {mesh} is not a mesh.", nameof(mesh));
        var dst = CreateMeshRecordMain(parent);
        dst.EntityMaterial = src.EntityMaterial.Copy();
        dst.HasEntityColor = src.HasEntityColor;
        dst.HasEntityAlpha = src.HasEntityAlpha;
        dst.HasEntityFX = src.HasEntityFX;
        dst.HasEntityBlend = src.HasEntityBlend;
        dst.HasEntityTexture = src.HasEntityTexture;
        dst.Order = src.Order;
        dst.FadeNear = src.FadeNear;
        dst.FadeFar = src.FadeFar;
        dst.CullBox = src.CullBox;
        dst.Sprite = src.Sprite?.Copy();
        dst.PlaneSegments = src.PlaneSegments;
        foreach (var ss in src.Surfaces)
        {
            var ds = CreateSurfaceCore(dst, ss.Material.Copy());
            ds.EditVertices().AddRange(ss.Vertices);
            ds.EditIndices().AddRange(ss.Indices);
        }
        return dst.EntityId;
    });

    public static int CreateSurface(int mesh, int brush = 0) => Call(() =>
    {
        if (!Meshes.TryGetValue(mesh, out var rec))
            throw new ArgumentException($"Entity {mesh} is not a mesh.", nameof(mesh));
        var mat = brush != 0 && Brushes.TryGetValue(brush, out var b) ? b.Copy() : new BlitzMaterial();
        return CreateSurfaceCore(rec, mat).Handle;
    });

    public static int FindSurface(int mesh, int brush) => Call(() =>
    {
        if (!Meshes.TryGetValue(mesh, out var rec) || !Brushes.TryGetValue(brush, out var b)) return 0;
        foreach (var s in rec.Surfaces)
            if (s.Material.Matches(b)) return s.Handle;
        return 0;
    });

    public static void ClearSurface(int surface, int clearVertices = 1, int clearTriangles = 1) => Run(() =>
    {
        if (!DynamicSurfaces.TryGetValue(surface, out var s)) return;
        if (clearVertices != 0) s.EditVertices().Clear();
        if (clearTriangles != 0) s.EditIndices().Clear();
        MarkSurfaceDirty(s);
    });

    public static int AddVertex(int surface, float x, float y, float z, float u = 0, float v = 0, float w = 1)
    {
        var s = DynamicSurfaces[surface];
        int index = s.Vertices.Count;
        s.EditVertices().Add(new BlitzVertex(new NumVec3(x, y, z), NumVec3.Zero, Colors.White, new Vector2(u, v), new Vector2(u, v)));
        MarkSurfaceDirty(s);
        return index;
    }

    public static int AddTriangle(int surface, int v0, int v1, int v2)
    {
        var s = DynamicSurfaces[surface];
        int triIndex = s.Indices.Count / 3;
        s.EditIndices().Add(v0);
        s.EditIndices().Add(v1);
        s.EditIndices().Add(v2);
        MarkSurfaceDirty(s);
        return triIndex;
    }

    public static void VertexCoords(int surface, int index, float x, float y, float z)
    {
        var s = DynamicSurfaces[surface];
        var v = s.Vertices[index];
        v.Pos = new NumVec3(x, y, z);
        s.EditVertices()[index] = v;
        MarkSurfaceDirty(s);
    }

    public static void VertexNormal(int surface, int index, float nx, float ny, float nz)
    {
        var s = DynamicSurfaces[surface];
        var v = s.Vertices[index];
        v.Normal = new NumVec3(nx, ny, nz);
        s.EditVertices()[index] = v;
        MarkSurfaceDirty(s);
    }

    public static void VertexColor(int surface, int index, float red, float green, float blue, float alpha = 1)
    {
        var s = DynamicSurfaces[surface];
        var v = s.Vertices[index];
        v.Color = new Godot.Color(Math.Clamp(red / 255f, 0f, 1f), Math.Clamp(green / 255f, 0f, 1f),
            Math.Clamp(blue / 255f, 0f, 1f), Math.Clamp(alpha, 0f, 1f));
        s.EditVertices()[index] = v;
        MarkSurfaceDirty(s);
    }

    public static void VertexTexCoords(int surface, int index, float u, float vCoord, float w = 1, int coordSet = 0)
    {
        var s = DynamicSurfaces[surface];
        var v = s.Vertices[index];
        if (coordSet == 0) v.Uv0 = new Vector2(u, vCoord);
        else v.Uv1 = new Vector2(u, vCoord);
        s.EditVertices()[index] = v;
        MarkSurfaceDirty(s);
    }

    public static float VertexX(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Pos.X;
    public static float VertexY(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Pos.Y;
    public static float VertexZ(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Pos.Z;
    public static float VertexNX(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Normal.X;
    public static float VertexNY(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Normal.Y;
    public static float VertexNZ(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Normal.Z;
    public static float VertexRed(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Color.R * 255f;
    public static float VertexGreen(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Color.G * 255f;
    public static float VertexBlue(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Color.B * 255f;
    public static float VertexAlpha(int surface, int index) => DynamicSurfaces[surface].Vertices[index].Color.A;
    public static float VertexU(int surface, int index, int coordSet = 0) => coordSet == 0 ? DynamicSurfaces[surface].Vertices[index].Uv0.X : DynamicSurfaces[surface].Vertices[index].Uv1.X;
    public static float VertexV(int surface, int index, int coordSet = 0) => coordSet == 0 ? DynamicSurfaces[surface].Vertices[index].Uv0.Y : DynamicSurfaces[surface].Vertices[index].Uv1.Y;
    public static float VertexW(int surface, int index, int coordSet = 0) => 1f;
    public static int TriangleVertex(int surface, int triangle, int corner) => DynamicSurfaces[surface].Indices[triangle * 3 + corner];

    public static int CountSurfaces(int mesh) => Meshes.TryGetValue(mesh, out var m) ? m.Surfaces.Count : 0;
    public static int GetSurface(int mesh, int index) => Meshes[mesh].Surfaces[index - 1].Handle;
    public static int CountVertices(int surface) => DynamicSurfaces[surface].Vertices.Count;
    public static int CountTriangles(int surface) => DynamicSurfaces[surface].Indices.Count / 3;

    public static void AddMesh(int sourceMesh, int destMesh) => Run(() =>
    {
        var src = Meshes[sourceMesh];
        var dst = Meshes[destMesh];
        foreach (var ss in src.Surfaces)
        {
            BlitzSurface? target = null;
            foreach (var candidate in dst.Surfaces)
                if (candidate.Material.Matches(ss.Material)) { target = candidate; break; }
            target ??= CreateSurfaceCore(dst, ss.Material.Copy());
            int baseVertex = target.Vertices.Count;
            target.EditVertices().AddRange(ss.Vertices);
            for (int i = 0; i < ss.Indices.Count; i++)
                target.EditIndices().Add(ss.Indices[i] + baseVertex);
            MarkSurfaceDirty(target);
        }
    });

    public static void FlipMesh(int mesh) => Run(() =>
    {
        var rec = Meshes[mesh];
        foreach (var s in rec.Surfaces)
        {
            for (int i = 0; i < s.Vertices.Count; i++)
            {
                var v = s.Vertices[i];
                v.Normal = -v.Normal;
                s.EditVertices()[i] = v;
            }
            for (int i = 0; i + 2 < s.Indices.Count; i += 3)
                (s.EditIndices()[i + 1], s.EditIndices()[i + 2]) = (s.Indices[i + 2], s.Indices[i + 1]);
            MarkSurfaceDirty(s);
        }
    });

    public static void PositionMesh(int mesh, float x, float y, float z) => Run(() =>
    {
        var offset = new NumVec3(x, y, z);
        var rec = Meshes[mesh];
        foreach (var s in rec.Surfaces)
        {
            for (int i = 0; i < s.Vertices.Count; i++)
            {
                var v = s.Vertices[i];
                v.Pos += offset;
                s.EditVertices()[i] = v;
            }
            MarkSurfaceDirty(s);
        }
    });

    public static int MeshesIntersect(int first, int second)
    {
        static Blitz3DCS.Engine.MeshIntersection Build(int mesh)
        {
            var result = new Blitz3DCS.Engine.MeshIntersection(Blitz3DCS.Engine.LegacyScene.Current.GetWorldTransform(mesh));
            foreach (var surface in Meshes[mesh].Surfaces)
            {
                NumVec3 At(int i) => surface.Vertices[surface.Indices[i]].Pos;
                for (int i = 0; i + 2 < surface.Indices.Count; i += 3)
                    result.Add(At(i), At(i + 1), At(i + 2));
            }
            return result;
        }
        return Build(first).Intersects(Build(second)) ? 1 : 0;
    }

    public static void LightMesh(int mesh, float red, float green, float blue, float range = 0,
        float x = 0, float y = 0, float z = 0) => Run(() =>
    {
        var light = new MeshLight(red, green, blue, range, x, y, z);
        foreach (var surface in Meshes[mesh].Surfaces)
        {
            for (int i = 0; i < surface.Vertices.Count; i++)
            {
                var v = surface.Vertices[i];
                var c = v.Color;
                var color = light.Apply(v.Pos, v.Normal, new(c.R, c.G, c.B, c.A));
                v.Color = new Godot.Color(color.X, color.Y, color.Z, color.W);
                surface.EditVertices()[i] = v;
            }
            MarkSurfaceDirty(surface);
        }
    });

    public static void ScaleMesh(int mesh, float x, float y, float z) => Run(() =>
    {
        var rec = Meshes[mesh];
        bool flipWinding = (x * y * z) < 0f;
        foreach (var s in rec.Surfaces)
        {
            for (int i = 0; i < s.Vertices.Count; i++)
            {
                var v = s.Vertices[i];
                v.Pos = new NumVec3(v.Pos.X * x, v.Pos.Y * y, v.Pos.Z * z);
                var n = new NumVec3(v.Normal.X * y * z, v.Normal.Y * x * z, v.Normal.Z * x * y);
                v.Normal = n.LengthSquared() > 1e-12f ? NumVec3.Normalize(n) : NumVec3.Zero;
                s.EditVertices()[i] = v;
            }
            if (flipWinding)
                for (int i = 0; i + 2 < s.Indices.Count; i += 3)
                    (s.EditIndices()[i + 1], s.EditIndices()[i + 2]) = (s.Indices[i + 2], s.Indices[i + 1]);
            MarkSurfaceDirty(s);
        }
    });

    public static void RotateMesh(int mesh, float pitch, float yaw, float roll) => Run(() =>
    {
        // Blitz3D rotation order: Z (roll), X (pitch), Y (yaw) in left-handed coordinates.
        float p = pitch * MathF.PI / 180f, y = yaw * MathF.PI / 180f, r = roll * MathF.PI / 180f;
        NumVec3 Rot(NumVec3 v)
        {
            float cr = MathF.Cos(r), sr = MathF.Sin(r);
            float x1 = v.X * cr - v.Y * sr, y1 = v.X * sr + v.Y * cr, z1 = v.Z;
            float cp = MathF.Cos(p), sp = MathF.Sin(p);
            float x2 = x1, y2 = y1 * cp - z1 * sp, z2 = y1 * sp + z1 * cp;
            float cy = MathF.Cos(y), sy = MathF.Sin(y);
            return new NumVec3(x2 * cy - z2 * sy, y2, x2 * sy + z2 * cy);
        }
        var rec = Meshes[mesh];
        foreach (var s in rec.Surfaces)
        {
            for (int i = 0; i < s.Vertices.Count; i++)
            {
                var v = s.Vertices[i];
                v.Pos = Rot(v.Pos);
                v.Normal = Rot(v.Normal);
                s.EditVertices()[i] = v;
            }
            MarkSurfaceDirty(s);
        }
    });

    public static void FitMesh(int mesh, float x, float y, float z, float w, float h, float d, int uniform = 0) => Run(() =>
    {
        var (min, max, hasBounds) = ComputeMeshBounds(Meshes[mesh]);
        if (!hasBounds) return;
        var size = max - min;
        float sx = size.X > 1e-6f ? w / size.X : 1f;
        float sy = size.Y > 1e-6f ? h / size.Y : 1f;
        float sz = size.Z > 1e-6f ? d / size.Z : 1f;
        if (uniform != 0)
        {
            float s = MathF.Min(MathF.Abs(sx), MathF.Min(MathF.Abs(sy), MathF.Abs(sz)));
            sx = s * MathF.Sign(sx); sy = s * MathF.Sign(sy); sz = s * MathF.Sign(sz);
        }
        var center = (min + max) * 0.5f;
        var targetCenter = new NumVec3(x + w * 0.5f, y + h * 0.5f, z + d * 0.5f);
        var rec = Meshes[mesh];
        foreach (var surf in rec.Surfaces)
        {
            for (int i = 0; i < surf.Vertices.Count; i++)
            {
                var v = surf.Vertices[i];
                v.Pos = new NumVec3((v.Pos.X - center.X) * sx, (v.Pos.Y - center.Y) * sy, (v.Pos.Z - center.Z) * sz) + targetCenter;
                surf.EditVertices()[i] = v;
            }
            MarkSurfaceDirty(surf);
        }
    });

    public static void UpdateNormals(int mesh) => Run(() =>
    {
        var rec = Meshes[mesh];
        foreach (var s in rec.Surfaces)
        {
            var accum = new Dictionary<NumVec3, NumVec3>();
            for (int i = 0; i + 2 < s.Indices.Count; i += 3)
            {
                var a = s.Vertices[s.Indices[i]].Pos;
                var b = s.Vertices[s.Indices[i + 1]].Pos;
                var c = s.Vertices[s.Indices[i + 2]].Pos;
                var cross = NumVec3.Cross(b - a, c - a);
                if (cross.LengthSquared() <= 1e-12f) continue;
                var n = NumVec3.Normalize(cross);
                accum[a] = accum.GetValueOrDefault(a) + n;
                accum[b] = accum.GetValueOrDefault(b) + n;
                accum[c] = accum.GetValueOrDefault(c) + n;
            }
            for (int i = 0; i < s.Vertices.Count; i++)
            {
                var v = s.Vertices[i];
                var sum = accum.GetValueOrDefault(v.Pos);
                v.Normal = sum.LengthSquared() > 1e-12f ? NumVec3.Normalize(sum) : NumVec3.UnitY;
                s.EditVertices()[i] = v;
            }
            MarkSurfaceDirty(s);
        }
    });

    public static void MeshCullBox(int mesh, float x, float y, float z, float w, float h, float d) => Run(() =>
    {
        if (!Meshes.TryGetValue(mesh, out var rec)) return;
        rec.CullBox = w < 0 || h < 0 || d < 0 ? null : (new NumVec3(x, y, z), new NumVec3(x + w, y + h, z + d));
    });

    public static float MeshWidth(int mesh) => ComputeMeshBounds(Meshes[mesh]) is var (min, max, ok) && ok ? max.X - min.X : 0f;
    public static float MeshHeight(int mesh) => ComputeMeshBounds(Meshes[mesh]) is var (min, max, ok) && ok ? max.Y - min.Y : 0f;
    public static float MeshDepth(int mesh) => ComputeMeshBounds(Meshes[mesh]) is var (min, max, ok) && ok ? max.Z - min.Z : 0f;

    private static (NumVec3 Min, NumVec3 Max, bool HasBounds) ComputeMeshBounds(BlitzMeshRecord rec)
    {
        if (rec.CullBox is { } box) return (box.Min, box.Max, true);
        if (rec.GeometryBounds is { } cached) return cached;
        NumVec3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        bool any = false;
        foreach (var s in rec.Surfaces)
        {
            foreach (ref readonly var v in s.VertexSpan)
            {
                min = NumVec3.Min(min, v.Pos);
                max = NumVec3.Max(max, v.Pos);
                any = true;
            }
        }
        var result = any ? (min, max, true) : (NumVec3.Zero, NumVec3.Zero, false);
        rec.GeometryBounds = result;
        return result;
    }

    public static int CreateCube(int parent = 0) => Call(() =>
    {
        var rec = CreateMeshRecordMain(parent);
        var s = CreateSurfaceCore(rec);
        void Face(NumVec3 a, NumVec3 b, NumVec3 c, NumVec3 d, NumVec3 n)
        {
            int i0 = s.Vertices.Count;
            s.EditVertices().Add(new(a, n, Colors.White, new(0, 0), new(0, 0)));
            s.EditVertices().Add(new(b, n, Colors.White, new(1, 0), new(1, 0)));
            s.EditVertices().Add(new(c, n, Colors.White, new(1, 1), new(1, 1)));
            s.EditVertices().Add(new(d, n, Colors.White, new(0, 1), new(0, 1)));
            s.EditIndices().Add(i0); s.EditIndices().Add(i0 + 1); s.EditIndices().Add(i0 + 2);
            s.EditIndices().Add(i0); s.EditIndices().Add(i0 + 2); s.EditIndices().Add(i0 + 3);
        }
        Face(new(-1, 1, -1), new(1, 1, -1), new(1, -1, -1), new(-1, -1, -1), new(0, 0, -1));
        Face(new(1, 1, 1), new(-1, 1, 1), new(-1, -1, 1), new(1, -1, 1), new(0, 0, 1));
        Face(new(-1, 1, 1), new(-1, 1, -1), new(-1, -1, -1), new(-1, -1, 1), new(-1, 0, 0));
        Face(new(1, 1, -1), new(1, 1, 1), new(1, -1, 1), new(1, -1, -1), new(1, 0, 0));
        Face(new(-1, 1, 1), new(1, 1, 1), new(1, 1, -1), new(-1, 1, -1), new(0, 1, 0));
        Face(new(-1, -1, -1), new(1, -1, -1), new(1, -1, 1), new(-1, -1, 1), new(0, -1, 0));
        MarkSurfaceDirty(s);
        SyncMeshMain(rec);
        return rec.EntityId;
    });

    private static int CreateFromPrimitiveMeshMain(PrimitiveMesh prim, int parent)
    {
        var rec = CreateMeshRecordMain(parent);
        var s = CreateSurfaceCore(rec);
        using var arrays = prim.GetMeshArrays();
        var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var norms = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        var idxs = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        for (int i = 0; i < verts.Length; i++)
        {
            var p = verts[i];
            var n = i < norms.Length ? norms[i] : Vector3.Up;
            var uv = i < uvs.Length ? uvs[i] : Vector2.Zero;
            s.EditVertices().Add(new(new NumVec3(p.X, p.Y, -p.Z), new NumVec3(n.X, n.Y, -n.Z), Colors.White, uv, uv));
        }
        if (idxs.Length > 0) s.EditIndices().AddRange(idxs);
        else for (int i = 0; i < verts.Length; i++) s.EditIndices().Add(i);
        MarkSurfaceDirty(s);
        SyncMeshMain(rec);
        return rec.EntityId;
    }

    public static int CreateSphere(int segments = 8, int parent = 0) => Call(() =>
    {
        if (segments is < 2 or > 100) throw new ArgumentOutOfRangeException(nameof(segments));
        using var prim = new SphereMesh { Height = 2, Radius = 1, RadialSegments = segments * 2, Rings = segments - 1 };
        return CreateFromPrimitiveMeshMain(prim, parent);
    });

    public static int CreateCylinder(int segments = 8, int solid = 1, int parent = 0) => Call(() =>
    {
        if (segments is < 3 or > 100) throw new ArgumentOutOfRangeException(nameof(segments));
        using var prim = new CylinderMesh { TopRadius = 1, BottomRadius = 1, Height = 2, RadialSegments = segments, Rings = 0, CapTop = solid != 0, CapBottom = solid != 0 };
        return CreateFromPrimitiveMeshMain(prim, parent);
    });

    public static int CreateCone(int segments = 8, int solid = 1, int parent = 0) => Call(() =>
    {
        if (segments is < 3 or > 100) throw new ArgumentOutOfRangeException(nameof(segments));
        using var prim = new CylinderMesh { TopRadius = 0, BottomRadius = 1, Height = 2, RadialSegments = segments, Rings = 0, CapTop = false, CapBottom = solid != 0 };
        return CreateFromPrimitiveMeshMain(prim, parent);
    });

    public static int CreatePlane(int segments = 1, int parent = 0) => Call(() =>
    {
        if (segments is < 1 or > 20) throw new ArgumentOutOfRangeException(nameof(segments));
        var rec = CreateMeshRecordMain(parent);
        rec.PlaneSegments = segments;
        var s = CreateSurfaceCore(rec);
        const float half = 500f;
        int grid = Math.Clamp(segments * 2, 2, 16);
        float step = (half * 2f) / grid;
        for (int gz = 0; gz <= grid; gz++)
        {
            for (int gx = 0; gx <= grid; gx++)
            {
                float x = -half + gx * step;
                float z = -half + gz * step;
                s.EditVertices().Add(new(new NumVec3(x, 0f, z), NumVec3.UnitY, Colors.White, new Vector2(x, -z), new Vector2(x, -z)));
            }
        }
        int row = grid + 1;
        for (int gz = 0; gz < grid; gz++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                int i0 = gz * row + gx;
                s.EditIndices().Add(i0); s.EditIndices().Add(i0 + row); s.EditIndices().Add(i0 + 1);
                s.EditIndices().Add(i0 + 1); s.EditIndices().Add(i0 + row); s.EditIndices().Add(i0 + row + 1);
            }
        }
        Scene.SetInfinitePlane(rec.EntityId);
        MarkSurfaceDirty(s);
        return rec.EntityId;
    });

    public static int CreateSprite(int parent = 0) => Call(() =>
    {
        var rec = CreateMeshRecordMain(parent);
        rec.Sprite = new BlitzSpriteState();
        rec.EntityMaterial.Effects = 1; // fullbright
        rec.HasEntityFX = true;
        var s = CreateSurfaceCore(rec);
        s.EditVertices().Add(new(new(-1, 1, 0), new(0, 0, -1), Colors.White, new(0, 0), new(0, 0)));
        s.EditVertices().Add(new(new(1, 1, 0), new(0, 0, -1), Colors.White, new(1, 0), new(1, 0)));
        s.EditVertices().Add(new(new(1, -1, 0), new(0, 0, -1), Colors.White, new(1, 1), new(1, 1)));
        s.EditVertices().Add(new(new(-1, -1, 0), new(0, 0, -1), Colors.White, new(0, 1), new(0, 1)));
        s.EditIndices().AddRange([0, 1, 2, 0, 2, 3]);
        MarkSurfaceDirty(s);
        return rec.EntityId;
    });

    public static int LoadSprite(string file, int flags = 1, int parent = 0)
    {
        int tex = LoadTexture(file, flags);
        if (tex == 0) return 0;
        int sprite = CreateSprite(parent);
        EntityTexture(sprite, tex);
        EntityBlend(sprite, (flags & 4) != 0 ? 1 : (flags & 2) != 0 ? 1 : 3);
        FreeTexture(tex);
        return sprite;
    }

    internal enum MeshProperty { Scale, Rotation, Handle, ViewMode, Color, Alpha }

    // Preserve command order without allocating a closure for every property write.
    internal readonly record struct MeshUpdate(MeshProperty Property, int Entity, float X = 0, float Y = 0, float Z = 0, int Mode = 0)
    {
        internal void Apply()
        {
            if (!Meshes.TryGetValue(Entity, out var mesh)) return;
            switch (Property)
            {
                case MeshProperty.Scale when mesh.Sprite is { } scaled:
                    scaled.XScale = X;
                    scaled.YScale = Y;
                    break;
                case MeshProperty.Rotation when mesh.Sprite is { } rotated:
                    rotated.Rotation = X;
                    break;
                case MeshProperty.Handle when mesh.Sprite is { } moved:
                    moved.XHandle = X;
                    moved.YHandle = Y;
                    break;
                case MeshProperty.ViewMode when mesh.Sprite is { } sprite:
                    sprite.ViewMode = Mode;
                    break;
                case MeshProperty.Color:
                    SetEntityColorMain(mesh, X, Y, Z);
                    break;
                case MeshProperty.Alpha:
                    SetEntityAlphaMain(mesh, X);
                    break;
            }
        }
    }

    public static void ScaleSprite(int sprite, float xScale, float yScale) =>
        Game.DeferMeshUpdate(new(MeshProperty.Scale, sprite, xScale, yScale));
    public static void RotateSprite(int sprite, float angle) =>
        Game.DeferMeshUpdate(new(MeshProperty.Rotation, sprite, angle));
    public static void HandleSprite(int sprite, float x, float y) =>
        Game.DeferMeshUpdate(new(MeshProperty.Handle, sprite, x, y));
    public static void SpriteViewMode(int sprite, int mode) =>
        Game.DeferMeshUpdate(new(MeshProperty.ViewMode, sprite, Mode: mode));
    public static void EntityColor(int entity, float red, float green, float blue) =>
        Game.DeferMeshUpdate(new(MeshProperty.Color, entity, red, green, blue));
    public static void EntityAlpha(int entity, float alpha) =>
        Game.DeferMeshUpdate(new(MeshProperty.Alpha, entity, alpha));

    private static void SetEntityColorMain(BlitzMeshRecord m, float red, float green, float blue)
    {
        var col = new Godot.Color(Rgb(red, green, blue), m.EntityMaterial.Color.A);
        if (m.HasEntityColor && m.EntityMaterial.Color == col) return;
        m.EntityMaterial.Color = col;
        m.HasEntityColor = true;
        MarkMeshMaterialDirty(m, colorAlphaOnly: true);
    }

    private static void SetEntityAlphaMain(BlitzMeshRecord m, float alpha)
    {
        float clamped = Math.Clamp(alpha, 0f, 1f);
        if (m.HasEntityAlpha && MathF.Abs(m.EntityMaterial.Color.A - clamped) < 1e-5f) return;
        bool hadAlpha = m.HasEntityAlpha;
        bool wasTransparent = m.EntityMaterial.Color.A < 0.999f;
        bool isTransparent = clamped < 0.999f;
        m.EntityMaterial.Color = new Godot.Color(m.EntityMaterial.Color.R, m.EntityMaterial.Color.G, m.EntityMaterial.Color.B, clamped);
        m.HasEntityAlpha = true;
        MarkMeshMaterialDirty(m, colorAlphaOnly: hadAlpha && wasTransparent == isTransparent);
    }

    public static void EntityFX(int entity, int effects) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return;
        if (m.HasEntityFX && m.EntityMaterial.Effects == effects) return;
        m.EntityMaterial.Effects = effects;
        m.HasEntityFX = true;
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void EntityBlend(int entity, int blend) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return;
        if (m.HasEntityBlend && m.EntityMaterial.Blend == blend) return;
        m.EntityMaterial.Blend = blend;
        m.HasEntityBlend = true;
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void EntityShininess(int entity, float shininess) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return;
        if (MathF.Abs(m.EntityMaterial.Shininess - shininess) < 1e-5f) return;
        m.EntityMaterial.Shininess = shininess;
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void EntityTexture(int entity, int texture, int frame = 0, int index = 0) => Run(() =>
    {
        if ((uint)index >= 8 || !Meshes.TryGetValue(entity, out var m)) return;
        BlitzTextureRecord? texRec = null;
        if (texture != 0) lock (_texLock) Textures.TryGetValue(texture, out texRec);
        var next = (texRec, texture == 0 ? 0 : frame);
        if (ReferenceEquals(m.EntityMaterial.Layers[index].Texture, next.Item1) && m.EntityMaterial.Layers[index].Frame == next.Item2)
            return;
        m.EntityMaterial.Layers[index] = next;
        m.HasEntityTexture = m.EntityMaterial.Layers.Any(l => l.Texture != null);
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void EntityOrder(int entity, int order) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return;
        if (m.Order == order) return;
        m.Order = order;
        MarkMeshMaterialDirty(m, colorAlphaOnly: false);
    });

    public static void EntityAutoFade(int entity, float near, float far) => Run(() =>
    {
        if (!Meshes.TryGetValue(entity, out var m)) return;
        m.FadeNear = near;
        m.FadeFar = far;
    });

    private static void MarkSurfaceDirty(BlitzSurface surf)
    {
        surf.Dirty = true;
        if (Meshes.TryGetValue(surf.EntityId, out var rec))
            MarkMeshGeometryDirty(rec);
    }

    // Identical Blitz materials built in one sync batch share one Godot material. Many
    // CopyEntity clones (e.g. thousands of room props) then need one material, not one each.
    // Shared materials are never edited in place (MaterialsExclusive stays false).
    private readonly record struct MaterialKey(
        Godot.Color Color, int Effects, int Blend, float Shininess, int Order,
        BlitzTextureRecord? T0, int F0, BlitzTextureRecord? T1, int F1,
        BlitzTextureRecord? T2, int F2, BlitzTextureRecord? T3, int F3, bool E0, bool E1, bool E2, bool E3);

    private static Dictionary<MaterialKey, Material>? _batchMaterials;

    private static Material BuildOrShareMaterialMain(BlitzMaterial surfaceMat, BlitzMeshRecord rec, ref bool shared)
    {
        // An animated tint makes sharing short-lived and forces a material rebuild
        // on every fade step. Give that sprite its own material to update in place.
        if (_batchMaterials == null || (rec.Sprite != null && rec.ColorAlphaOnlyDirty))
            return BuildGodotMaterialMain(surfaceMat, rec);
        for (int i = 4; i < 8; i++)
            if (surfaceMat.Layers[i].Texture != null || (rec.HasEntityTexture && rec.EntityMaterial.Layers[i].Texture != null))
                return BuildGodotMaterialMain(surfaceMat, rec);
        var key = MaterialKeyFor(surfaceMat, rec);
        if (_batchMaterials.TryGetValue(key, out var cached) && GodotObject.IsInstanceValid(cached))
        {
            shared = true;
            return cached;
        }
        var built = BuildGodotMaterialMain(surfaceMat, rec);
        _batchMaterials[key] = built;
        // The first user also shares it with later users in this batch.
        shared = true;
        return built;
    }

    private static MaterialKey MaterialKeyFor(BlitzMaterial s, BlitzMeshRecord rec)
    {
        var e = rec.EntityMaterial;
        (BlitzTextureRecord? T, int F, bool Entity) Layer(int i)
        {
            bool fromEntity = rec.HasEntityTexture && e.Layers[i].Texture != null;
            var l = fromEntity ? e.Layers[i] : s.Layers[i];
            return (l.Texture, l.Frame, fromEntity);
        }
        var a = Layer(0); var b = Layer(1); var c = Layer(2); var d = Layer(3);
        return new MaterialKey(
            rec.HasEntityColor || rec.HasEntityAlpha
                ? new Godot.Color(rec.HasEntityColor ? e.Color.R : s.Color.R, rec.HasEntityColor ? e.Color.G : s.Color.G,
                    rec.HasEntityColor ? e.Color.B : s.Color.B, rec.HasEntityAlpha ? e.Color.A : s.Color.A)
                : s.Color,
            s.Effects | (rec.HasEntityFX ? e.Effects : 0),
            rec.HasEntityBlend ? e.Blend : s.Blend,
            MathF.Max(s.Shininess, e.Shininess),
            rec.Order,
            a.T, a.F, b.T, b.F, c.T, c.F, d.T, d.F,
            a.Entity, b.Entity, c.Entity, d.Entity);
    }

    internal static void SyncAllDirtyMeshesMain()
    {
        List<BlitzMeshRecord> batch;
        lock (_dirtyLock)
        {
            if (DirtyMeshes.Count == 0) return;
            batch = new List<BlitzMeshRecord>(DirtyMeshes);
            DirtyMeshes.Clear();
        }
        _lastSyncBatch = batch.Count;
        _batchMaterials = batch.Count > 1 ? [] : null;
        try
        {
            foreach (var rec in batch)
                SyncBatchedMeshMain(rec);
        }
        finally { _batchMaterials = null; }
    }

    private static void SyncBatchedMeshMain(BlitzMeshRecord rec)
    {
        if (!rec.GeometryDirty && !rec.MaterialDirty) return;
        if (!Meshes.ContainsKey(rec.EntityId)) return;
        if (!Scene.IsVisibleInHierarchy(rec.EntityId)) return;
        if (IsOrthoOverlayEntity(rec.EntityId))
        {
            // Ortho overlay entities are projected directly by RenderOrthoOverlayPassMain,
            // never drawn by Godot MeshInstance3D; skip redundant GPU mesh/material rebuilds.
            rec.GeometryDirty = false;
            rec.MaterialDirty = false;
            rec.ColorAlphaOnlyDirty = false;
            return;
        }
        Game.ProfDirtyMeshes++;
        SyncMeshMain(rec);
    }

    private static void UpdateMaterialTint(Material material, BlitzMaterial surface, BlitzMeshRecord rec)
    {
        if (!GodotObject.IsInstanceValid(material)) return;
        var color = surface.Color;
        if (rec.HasEntityColor)
            color = new Godot.Color(rec.EntityMaterial.Color.R, rec.EntityMaterial.Color.G, rec.EntityMaterial.Color.B, color.A);
        if (rec.HasEntityAlpha)
            color.A = rec.EntityMaterial.Color.A;
        if (material is StandardMaterial3D standard) standard.AlbedoColor = color;
        else if (material is ShaderMaterial shader) shader.SetShaderParameter("albedo_color", color);
    }

    private const int MaxSurfacesPerArrayMesh = 256;

    internal static void SyncMeshMain(BlitzMeshRecord rec)
    {
        if (!Nodes.TryGetValue(rec.EntityId, out var node) || node is not MeshInstance3D meshInstance)
            return;

        if (!rec.GeometryDirty && !rec.MaterialDirty)
            return;

        if (rec.GeometryDirty && !rec.MaterialDirty && rec.OwnsUniqueMesh &&
            rec.AnimationStream is { } animation && meshInstance.Mesh is ArrayMesh dynamicMesh &&
            animation.Update(dynamicMesh))
        {
            Game.ProfAnimationUploads++;
            rec.GeometryDirty = false;
            return;
        }

        if (!rec.GeometryDirty && rec.ColorAlphaOnlyDirty && rec.MaterialsExclusive && rec.Sprite != null
            && rec.Surfaces.Count == 1 && rec.CachedMaterials is { Count: 1 } spriteMaterials)
        {
            UpdateMaterialTint(spriteMaterials[0], rec.Surfaces[0].Material, rec);
            rec.MaterialDirty = false;
            rec.ColorAlphaOnlyDirty = false;
            return;
        }

        // Group non-empty surfaces by identical BlitzMaterial so models with >256 triangle groups
        // (Godot's RenderingServer::MAX_MESH_SURFACES limit) collapse cleanly and draw faster.
        var buckets = new List<(BlitzMaterial Material, List<BlitzSurface> Group)>();
        foreach (var surf in rec.Surfaces)
        {
            if (surf.Vertices.Count == 0 || surf.Indices.Count < 3) continue;
            List<BlitzSurface>? group = null;
            for (int b = 0; b < buckets.Count; b++)
            {
                if (buckets[b].Material.Matches(surf.Material))
                {
                    group = buckets[b].Group;
                    break;
                }
            }
            if (group == null)
            {
                group = [];
                buckets.Add((surf.Material, group));
            }
            group.Add(surf);
        }

        // Ultra-fast in-place path: only EntityColor/EntityAlpha changed (same transparency mode).
        if (!rec.GeometryDirty && rec.MaterialDirty && rec.ColorAlphaOnlyDirty && rec.MaterialsExclusive
            && rec.CachedMaterials is { Count: > 0 } cachedMats && cachedMats.Count == buckets.Count)
        {
            for (int b = 0; b < buckets.Count; b++)
            {
                UpdateMaterialTint(cachedMats[b], buckets[b].Material, rec);
            }
            rec.MaterialDirty = false;
            rec.ColorAlphaOnlyDirty = false;
            return;
        }

        // Fast path: only materials changed and bucket layout matches current single ArrayMesh.
        // A mesh shared through CopyEntity keeps its geometry; this instance gets its own
        // surface override materials so other copies and the source stay unchanged.
        if (!rec.GeometryDirty && rec.MaterialDirty && meshInstance.GetChildCount() == 0
            && meshInstance.Mesh is ArrayMesh existing && existing.GetSurfaceCount() == buckets.Count)
        {
            var built = new List<Material>(buckets.Count);
            bool shared = false;
            for (int b = 0; b < buckets.Count; b++)
            {
                var mat = BuildOrShareMaterialMain(buckets[b].Material, rec, ref shared);
                if (rec.OwnsUniqueMesh) existing.SurfaceSetMaterial(b, mat);
                else meshInstance.SetSurfaceOverrideMaterial(b, mat);
                built.Add(mat);
            }
            if (!rec.OwnsUniqueMesh) rec.UsesSurfaceOverrides = true;
            rec.CachedMaterials = built;
            rec.MaterialsExclusive = !shared;
            rec.MaterialDirty = false;
            rec.ColorAlphaOnlyDirty = false;
            return;
        }

        // Reuse existing ArrayMesh ONLY when this entity owns it uniquely (never mutate a Mesh shared by CopyEntity!).
        bool reuseSingleMesh = rec.OwnsUniqueMesh && buckets.Count <= MaxSurfacesPerArrayMesh && meshInstance.GetChildCount() == 0
            && meshInstance.Mesh is ArrayMesh;
        ArrayMesh primaryMesh;
        if (reuseSingleMesh)
        {
            primaryMesh = (ArrayMesh)meshInstance.Mesh;
            primaryMesh.CustomAabb = default;
            primaryMesh.ClearSurfaces();
        }
        else
        {
            // Clear any previous overflow child MeshInstance3D chunks before rebuilding.
            for (int c = meshInstance.GetChildCount() - 1; c >= 0; c--)
            {
                var child = meshInstance.GetChild(c);
                if (child.HasMeta("blitz_mesh_chunk"))
                {
                    meshInstance.RemoveChild(child);
                    child.QueueFree();
                }
            }
            primaryMesh = new ArrayMesh();
        }

        // Reusing materials never mutates them, so shared materials may be reused as well.
        bool reuseMaterials = !rec.MaterialDirty && rec.CachedMaterials != null && rec.CachedMaterials.Count == buckets.Count;
        bool materialsShared = reuseMaterials && !rec.MaterialsExclusive;
        var nextMaterials = reuseMaterials ? rec.CachedMaterials! : new List<Material>(buckets.Count);
        var stream = Players.ContainsKey(rec.EntityId) && buckets.Count is > 0 and <= MaxSurfacesPerArrayMesh
            ? new AnimatedGeometry() : null;
        ArrayMesh currentMesh = primaryMesh;
        int surfacesInCurrent = 0;
        int totalMeshTris = 0;

        for (int b = 0; b < buckets.Count; b++)
        {
            if (surfacesInCurrent >= MaxSurfacesPerArrayMesh)
            {
                var overflowMesh = new ArrayMesh();
                var chunk = new MeshInstance3D { Name = $"BlitzChunk_{b}", Mesh = overflowMesh };
                chunk.SetMeta("blitz_mesh_chunk", true);
                meshInstance.AddChild(chunk);
                currentMesh = overflowMesh;
                surfacesInCurrent = 0;
            }

            var (material, group) = buckets[b];
            int totalVerts = 0, totalIndices = 0;
            foreach (var s in group)
            {
                totalVerts += s.Vertices.Count;
                totalIndices += (s.Indices.Count / 3) * 3;
            }
            if (totalVerts == 0 || totalIndices < 3) continue;

            var pts = new Vector3[totalVerts];
            var norms = new Vector3[totalVerts];
            var uv0 = new Vector2[totalVerts];
            var uv1 = new Vector2[totalVerts];
            var cols = new Godot.Color[totalVerts];
            var idxArr = new int[totalIndices];

            int vCursor = 0, iCursor = 0;
            bool anyZeroNormal = false;
            foreach (var surf in group)
            {
                int baseV = vCursor;
                int vCount = surf.Vertices.Count;
                for (int i = 0; i < vCount; i++)
                {
                    var v = surf.Vertices[i];
                    pts[vCursor] = new Vector3(v.Pos.X, v.Pos.Y, -v.Pos.Z);
                    var n = new Vector3(v.Normal.X, v.Normal.Y, -v.Normal.Z);
                    if (n.IsZeroApprox()) anyZeroNormal = true;
                    norms[vCursor] = n.IsZeroApprox() ? Vector3.Zero : n.Normalized();
                    uv0[vCursor] = v.Uv0;
                    uv1[vCursor] = v.Uv1;
                    cols[vCursor] = v.Color;
                    vCursor++;
                }
                int validTris = (surf.Indices.Count / 3) * 3;
                for (int i = 0; i < validTris; i++)
                {
                    int localIdx = surf.Indices[i];
                    idxArr[iCursor++] = (uint)localIdx < (uint)vCount ? baseV + localIdx : baseV;
                }
                surf.Dirty = false;
            }

            if (stream != null)
            {
                stream.Compact(group, idxArr, ref pts, ref norms, ref uv0, ref uv1, ref cols);
                totalVerts = pts.Length;
            }
            if (anyZeroNormal) AnimatedGeometry.SmoothMissing(pts, norms, idxArr, new Vector3[totalVerts]);

            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = pts;
            arrays[(int)Mesh.ArrayType.Normal] = norms;
            arrays[(int)Mesh.ArrayType.TexUV] = uv0;
            arrays[(int)Mesh.ArrayType.TexUV2] = uv1;
            arrays[(int)Mesh.ArrayType.Color] = cols;
            arrays[(int)Mesh.ArrayType.Index] = idxArr;
            currentMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                flags: stream == null ? 0 : Mesh.ArrayFormat.FlagUseDynamicUpdate);
            if (stream != null && !AnimatedGeometry.Supports(currentMesh, b, totalVerts)) stream = null;
            Material surfaceMat;
            if (reuseMaterials && GodotObject.IsInstanceValid(nextMaterials[b]))
            {
                surfaceMat = nextMaterials[b];
            }
            else
            {
                surfaceMat = BuildOrShareMaterialMain(material, rec, ref materialsShared);
                if (!reuseMaterials) nextMaterials.Add(surfaceMat);
                else nextMaterials[b] = surfaceMat;
            }
            currentMesh.SurfaceSetMaterial(currentMesh.GetSurfaceCount() - 1, surfaceMat);
            surfacesInCurrent++;
            totalMeshTris += iCursor / 3;
        }

        if (!reuseSingleMesh)
        {
            meshInstance.Mesh = primaryMesh;
            rec.OwnsUniqueMesh = true;
        }
        if (rec.UsesSurfaceOverrides)
        {
            for (int i = 0; i < primaryMesh.GetSurfaceCount(); i++)
                meshInstance.SetSurfaceOverrideMaterial(i, null);
            rec.UsesSurfaceOverrides = false;
        }
        rec.MaterialsExclusive = !materialsShared;
        meshInstance.MaterialOverride = null;
        rec.CachedMaterials = nextMaterials;
        rec.AnimationStream = stream;
        rec.CachedTriCount = totalMeshTris;
        rec.GeometryDirty = false;
        rec.MaterialDirty = false;
        rec.ColorAlphaOnlyDirty = false;
    }

    private static long _collisionSelectionVersion = -1;
    private static readonly List<int> CollisionChanges = [];

    internal static void SyncDirtyCollisions()
    {
        // The BASIC worker owns the scene while synchronous main-thread commands are idle.
        var scene = Scene;
        CollisionChanges.Clear();
        scene.TakeSelectionChanges(CollisionChanges);
        if (_collisionSelectionVersion != scene.PolygonGeometrySelectionVersion)
        {
            _collisionSelectionVersion = scene.PolygonGeometrySelectionVersion;
            foreach (var rec in Meshes.Values) SyncCollisionForMesh(rec);
        }
        else
        {
            foreach (int id in CollisionChanges)
                if (Meshes.TryGetValue(id, out var rec)) SyncCollisionForMesh(rec);
            foreach (var rec in DirtyCollisions)
                if (rec.CollisionDirty) SyncCollisionForMesh(rec);
        }
        DirtyCollisions.Clear();
    }

    private static void SyncCollisionForMesh(BlitzMeshRecord rec)
    {
        bool dirty = rec.CollisionDirty;
        rec.CollisionDirty = false;
        if (rec.PlaneSegments > 0) return;
        if (!Scene.RequiresPolygonCollisionOrPicking(rec.EntityId))
        {
            if (rec.HasCollisionGeometry)
            {
                Scene.SetCollisionTriangles(rec.EntityId, []);
                rec.HasCollisionGeometry = false;
            }
            return;
        }
        if (!dirty && rec.HasCollisionGeometry) return;
        int capacity = 0;
        foreach (var surface in rec.Surfaces) capacity += surface.Indices.Count / 3;
        var tris = new List<SceneCollisionTriangle>(capacity);
        foreach (var surf in rec.Surfaces)
        {
            for (int i = 0; i + 2 < surf.Indices.Count; i += 3)
            {
                int a = surf.Indices[i], b = surf.Indices[i + 1], c = surf.Indices[i + 2];
                if ((uint)a >= (uint)surf.Vertices.Count || (uint)b >= (uint)surf.Vertices.Count || (uint)c >= (uint)surf.Vertices.Count)
                    continue;
                var pa = surf.Vertices[a].Pos;
                var pb = surf.Vertices[b].Pos;
                var pc = surf.Vertices[c].Pos;
                tris.Add(new SceneCollisionTriangle(
                    new SceneVector3(pa.X, pa.Y, pa.Z),
                    new SceneVector3(pb.X, pb.Y, pb.Z),
                    new SceneVector3(pc.X, pc.Y, pc.Z),
                    i / 3, surf.Handle));
            }
        }
        Scene.SetCollisionTriangles(rec.EntityId, tris);
        rec.HasCollisionGeometry = true;
    }

    private static NumMat BuildSpriteWorldMatrix(BlitzSpriteState sprite, NumMat entityWorld, NumMat cameraWorld)
    {
        var pos = new NumVec3(entityWorld.M41, entityWorld.M42, entityWorld.M43);
        NumMat WithoutTranslation(NumMat m) { m.M41 = m.M42 = m.M43 = 0; return m; }
        NumVec3 NormOr(NumVec3 v, NumVec3 fb) => v.LengthSquared() < 1e-12f ? fb : NumVec3.Normalize(v);
        NumMat Basis(NumVec3 i, NumVec3 j, NumVec3 k) => new(
            i.X, i.Y, i.Z, 0, j.X, j.Y, j.Z, 0, k.X, k.Y, k.Z, 0, 0, 0, 0, 1);

        NumMat orient = sprite.ViewMode switch
        {
            1 => WithoutTranslation(cameraWorld),
            3 => CreateUpright(entityWorld, cameraWorld),
            4 => CreateUpright2(entityWorld, cameraWorld),
            _ => WithoutTranslation(entityWorld)
        };

        NumMat CreateUpright(NumMat ew, NumMat cw)
        {
            var j = NormOr(new NumVec3(ew.M21, ew.M22, ew.M23), NumVec3.UnitY);
            var k = NormOr(new NumVec3(cw.M31, cw.M32, cw.M33), NumVec3.UnitZ);
            var i = NumVec3.Cross(j, k);
            if (i.LengthSquared() < 1e-12f) i = NumVec3.Cross(new NumVec3(ew.M11, ew.M12, ew.M13), k);
            i = NormOr(i, NumVec3.UnitX);
            j = NumVec3.Cross(k, i);
            return Basis(i, j, k);
        }

        NumMat CreateUpright2(NumMat ew, NumMat cw)
        {
            var fwd = NormOr(new NumVec3(cw.M31, 0, cw.M33), NumVec3.UnitZ);
            var yaw = Basis(new NumVec3(fwd.Z, 0, -fwd.X), NumVec3.UnitY, fwd);
            return WithoutTranslation(ew) * yaw;
        }

        return NumMat.CreateTranslation(-sprite.XHandle, -sprite.YHandle, 0) *
               NumMat.CreateScale(sprite.XScale, sprite.YScale, 1) *
               NumMat.CreateRotationZ(sprite.Rotation * (MathF.PI / 180f)) *
               orient * NumMat.CreateTranslation(pos);
    }
}
