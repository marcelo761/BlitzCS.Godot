#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Blitz3DCS.Engine;
using Godot;
using NumMat = System.Numerics.Matrix4x4;
using NumVec3 = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

internal sealed class BlitzCameraState
{
    public int ProjMode = 1; // 0=off, 1=perspective, 2=ortho
    public float Zoom = 1f;
    public float Near = 1f;
    public float Far = 1000f;
    public bool ClearColor = true;
    public bool ClearDepth = true;
    public Godot.Color BgColor = Colors.Black;
    public (int X, int Y, int W, int H)? Viewport;
    public int FogMode;
    public Godot.Color FogColor = Colors.Black;
    public float FogNear = 1f;
    public float FogFar = 1000f;
    public bool EverOrthoOverlay;

    public BlitzCameraState Copy() => new()
    {
        ProjMode = ProjMode, Zoom = Zoom, Near = Near, Far = Far,
        ClearColor = ClearColor, ClearDepth = ClearDepth, BgColor = BgColor,
        Viewport = Viewport, FogMode = FogMode, FogColor = FogColor,
        FogNear = FogNear, FogFar = FogFar, EverOrthoOverlay = EverOrthoOverlay
    };
}

public static partial class Commands
{
    // Godot updates sibling order when a child leaves the tree. Bound that
    // work in large worlds while keeping the usual paths for small scenes.
    // BASIC parenting and world transforms are still owned by SceneGraph.
    private const int EntitiesPerGroup = 256;
    private sealed class EntityGroup
    {
        public readonly Node3D Root = new();
        public int Live;
    }
    private static readonly List<EntityGroup> EntityGroups = [];

    private sealed class NodeSyncState(Node3D node, EntityGroup? group)
    {
        public readonly Node3D Node = node;
        public readonly EntityGroup? Group = group;
        public readonly bool IsPivot = node.GetType() == typeof(Node3D);
        public bool Initialized;
        public bool Removed;
        public long LastDraw;
        public Transform3D LastTransform;
        public bool Overlay;
        public BlitzMeshRecord? MeshRec;
    }

    private static readonly Dictionary<int, Node3D> Nodes = [];
    private static readonly Dictionary<int, NodeSyncState> NodeSync = [];
    private static readonly List<int> VisibleIds = [];
    private static readonly List<SceneTransform> VisibleWorlds = [];
    private static List<NodeSyncState> lastDrawn = [], drawing = [];
    private static long drawGeneration;
    private static readonly Dictionary<int, BlitzCameraState> Cameras = [];
    private static int width, height;
    private static Godot.Environment? world;
    private static int triangles;
    private static NumVec3 _projectedPoint;
    private static bool _rendered3DThisFrame;
    private static int _lastRendered3DCameraId;
    private static Viewport.DebugDrawEnum _viewportDebugDraw = Viewport.DebugDrawEnum.Disabled;
    private static Viewport.Msaa _viewportMsaa = Viewport.Msaa.Disabled;
    private static SceneGraph Scene => LegacyScene.Current;

    public static void Graphics(int w, int h, int depth = 0, int mode = 0) => Graphics3D(w, h, depth, mode);
    public static void Graphics3D(int w, int h, int depth = 0, int mode = 0) => Run(() =>
    {
        if (w < 1 || h < 1) throw new ArgumentOutOfRangeException(nameof(w));
        var window = Host.GetWindow();
        window.ContentScaleSize = new Vector2I(w, h);
        window.ContentScaleMode = Window.ContentScaleModeEnum.Viewport;
        if (DisplayServer.GetName() != "headless")
        {
            window.Size = new Vector2I(w, h);
            if (mode == 1) window.Mode = Window.ModeEnum.Fullscreen;
            else if (window.Mode == Window.ModeEnum.Fullscreen) window.Mode = Window.ModeEnum.Windowed;
        }
        width = w;
        height = h;
        ConsoleCommands.Locate(0, 0);
        world ??= new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = Colors.White, AmbientLightEnergy = 1f
        };
        Draw_EnsurePresentationMain();
    });

    public static int GraphicsWidth() => width;
    public static int GraphicsHeight() => height;
    public static int GraphicsDepth() => width == 0 ? 0 : 32;

    private static readonly Vector2I[] StandardModes =
    [
        new(640, 480), new(800, 600), new(1024, 768),
        new(1280, 720), new(1280, 800), new(1280, 1024),
        new(1366, 768), new(1440, 900), new(1600, 900),
        new(1680, 1050), new(1920, 1080), new(2560, 1440), new(3840, 2160)
    ];

    private static Vector2I[] DesktopModes()
    {
        var screens = Enumerable.Range(0, DisplayServer.GetScreenCount())
            .Select(i => DisplayServer.ScreenGetSize(i))
            .Where(v => v.X > 0 && v.Y > 0)
            .Distinct()
            .ToList();
        if (screens.Count == 0)
            return [new(640, 480), new(800, 600), new(1024, 768), new(1280, 720)];

        int maxW = screens.Max(s => s.X);
        int maxH = screens.Max(s => s.Y);
        var modes = new List<Vector2I>();
        foreach (var m in StandardModes)
            if (m.X <= maxW && m.Y <= maxH) modes.Add(m);
        foreach (var s in screens)
            if (!modes.Contains(s)) modes.Add(s);
        modes.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        return modes.ToArray();
    }

    private static Vector2I Mode(int mode) => Call(() => DesktopModes()[mode - 1]);
    public static int CountGfxModes3D() => Call(() => DesktopModes().Length);
    public static int CountGfxModes() => CountGfxModes3D();
    public static int GfxModeWidth(int mode) => Mode(mode).X;
    public static int GfxModeHeight(int mode) => Mode(mode).Y;
    public static int GfxModeDepth(int mode) { _ = Mode(mode); return 32; }
    public static int GfxMode3D(int mode) { _ = Mode(mode); return 1; }
    public static int GfxDriver3D(int driver) => driver == 1 ? 1 : 0;
    public static int GfxModeExists(int w, int h, int depth) =>
        Call(() => depth is 0 or 16 or 32 && DesktopModes().Contains(new Vector2I(w, h)) ? 1 : 0);
    public static int GfxMode3DExists(int w, int h, int depth) => GfxModeExists(w, h, depth);
    public static void SetGfxDriver(int driver)
    {
        if (driver != 0) _ = GfxDriverName(driver);
    }
    public static int CountGfxDrivers() => 1;
    public static string GfxDriverName(int driver) => driver == 1 ? "Godot" : throw new ArgumentOutOfRangeException(nameof(driver));

    public static void WireFrame(int enable) => Run(() =>
    {
        _viewportDebugDraw = enable != 0 ? Viewport.DebugDrawEnum.Wireframe : Viewport.DebugDrawEnum.Disabled;
        Host.GetViewport().DebugDraw = _viewportDebugDraw;
        Draw_ApplyViewportSettingsMain();
    });

    public static void AntiAlias(int enable) => Run(() =>
    {
        _viewportMsaa = enable != 0 ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Disabled;
        Host.GetViewport().Msaa3D = _viewportMsaa;
        Draw_ApplyViewportSettingsMain();
    });

    public static void EndGraphics() => Run(ResetScene);
    public static void ClearWorld(int entities = 1, int brushes = 1, int textures = 1) => Run(() =>
    {
        // Let Godot retire queued nodes before reclaiming a large level's arrays.
        if (entities != 0 && textures != 0 && Nodes.Count >= 4096 && GC.GetTotalMemory(false) >= (512L << 20))
            Game.LevelCleanupTicks = 3;
        if (entities != 0) ClearNodes();
        if (brushes != 0) Brushes.Clear();
        if (textures != 0)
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
                Textures.Clear();
            }
        }
    });

    private static T NodeFor<T>(int id) where T : Node3D =>
        Nodes.TryGetValue(id, out var node) && node is T typed ? typed :
            throw new ArgumentException($"Entity {id} is not a live {typeof(T).Name}.");

    private static void ClearNodes()
    {
        ModelImages.Clear();
        Scene.ClearEntities();
        _collisionSelectionVersion = -1;
        foreach (var node in Nodes.Values)
        {
            node.Visible = false;
            node.GetParent()?.RemoveChild(node);
            node.QueueFree();
        }
        foreach (var group in EntityGroups) group.Root.QueueFree();
        EntityGroups.Clear();
        foreach (var pass in GpuCopyPasses)
        {
            pass.Camera.Current = false;
            pass.Overlay.SetCommands(null);
            pass.HasOverlay = false;
            pass.SubmittedFlip = -1;
            pass.Viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        }
        Nodes.Clear();
        NodeSync.Clear();
        lastDrawn.Clear();
        drawing.Clear();
        VisibleIds.Clear();
        VisibleWorlds.Clear();
        Cameras.Clear();
        Meshes.Clear();
        Terrains.Clear();
        Spatial.Clear();
        Md2Models.Clear();
        DirtyMeshes.Clear();
        DirtyCollisions.Clear();
        DynamicSurfaces.Clear();
        Players.Clear();
        triangles = 0;
        _rendered3DThisFrame = false;
        _lastRendered3DCameraId = 0;
    }

    private static void ResetScene()
    {
        ClearNodes();
        LegacyScene.Current = new SceneGraph();
        ResetTexturesAndBrushes();
        width = height = nextSurface = 0;
        world = null;
        _projectedPoint = default;
        _viewportDebugDraw = Viewport.DebugDrawEnum.Disabled;
        _viewportMsaa = Viewport.Msaa.Disabled;
    }

    private static int Attach(Node3D node, int id)
    {
        node.Name = $"Blitz_{id}";
        node.SetMeta("blitz_entity", id);
        EntityGroup? group = null;
        if (Nodes.Count >= EntitiesPerGroup || EntityGroups.Count != 0)
        {
            if (EntityGroups.Count == 0 || EntityGroups[^1].Live == EntitiesPerGroup)
            {
                group = new EntityGroup();
                group.Root.Name = $"BlitzGroup_{id}";
                Host.AddChild(group.Root);
                EntityGroups.Add(group);
            }
            else group = EntityGroups[^1];
            group.Live++;
        }
        (group?.Root ?? Host).AddChild(node);
        Nodes.Add(id, node);
        node.Visible = false;
        NodeSync[id] = new NodeSyncState(node, group);
        if (node is Camera3D) Cameras[id] = new BlitzCameraState();
        return id;
    }

    public static string EntityClass(int entity) => Call(() =>
    {
        if (entity != 0 && entity == Spatial.Listener) return "Listener";
        if (Nodes[entity] is Light3D) return "Light";
        if (Md2Models.ContainsKey(entity)) return "MD2";
        if (Terrains.ContainsKey(entity)) return "Terrain";
        if (Cameras.ContainsKey(entity)) return "Camera";
        if (!Meshes.TryGetValue(entity, out var mesh)) return "Pivot";
        return mesh.Sprite != null ? "Sprite" : mesh.PlaneSegments > 0 ? "Plane" : "Mesh";
    });

    public static int CreatePivot(int parent = 0) => Call(() => Attach(new Node3D(), Scene.CreatePivot(parent)));

    public static int CreateCamera(int parent = 0) => Call(() =>
    {
        world ??= new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = Colors.White, AmbientLightEnergy = 1f
        };
        var env = (Godot.Environment)world.Duplicate();
        return Attach(new Camera3D
        {
            Environment = env, KeepAspect = Camera3D.KeepAspectEnum.Width, Fov = 90f, Near = 1f, Far = 1000f, Current = false
        }, Scene.CreatePivot(parent));
    });

    public static int CopyEntity(int entity, int parent = 0) => Call(() =>
    {
        var source = Scene.GetSubtreeEntityIds(entity);
        var clone = Scene.CopyEntity(entity, parent);
        var copies = Scene.GetSubtreeEntityIds(clone);
        for (int i = 0; i < source.Length; i++)
        {
            int srcId = source[i], dstId = copies[i];
            Meshes.TryGetValue(srcId, out var srcMesh);
            if (srcMesh is { GeometryDirty: true } or { MaterialDirty: true })
                SyncMeshMain(srcMesh);
            var copy = (Node3D)Nodes[srcId].Duplicate();
            copy.Visible = false;
            if (copy is Camera3D camCopy) camCopy.Current = false;
            Attach(copy, dstId);
            if (Cameras.TryGetValue(srcId, out var camState))
                Cameras[dstId] = camState.Copy();
            if (srcMesh != null)
            {
                // Source and copy now share one ArrayMesh and its materials.
                srcMesh.OwnsUniqueMesh = false;
                srcMesh.MaterialsExclusive = false;
                var dstMesh = new BlitzMeshRecord(dstId)
                {
                    EntityMaterial = srcMesh.EntityMaterial.Copy(),
                    HasEntityColor = srcMesh.HasEntityColor,
                    HasEntityAlpha = srcMesh.HasEntityAlpha,
                    HasEntityFX = srcMesh.HasEntityFX,
                    HasEntityBlend = srcMesh.HasEntityBlend,
                    HasEntityTexture = srcMesh.HasEntityTexture,
                    Order = srcMesh.Order,
                    FadeNear = srcMesh.FadeNear,
                    FadeFar = srcMesh.FadeFar,
                    CullBox = srcMesh.CullBox,
                    Sprite = srcMesh.Sprite?.Copy(),
                    PlaneSegments = srcMesh.PlaneSegments,
                    OwnsUniqueMesh = false,
                    UsesSurfaceOverrides = srcMesh.UsesSurfaceOverrides,
                    CachedTriCount = srcMesh.CachedTriCount
                };
                Meshes[dstId] = dstMesh;
                if (Md2Models.TryGetValue(srcId, out var md2)) Md2Models.Add(dstId, md2.Copy());
                if (Terrains.TryGetValue(srcId, out var terrain)) Terrains.Add(dstId, terrain.Copy());
                foreach (var ss in srcMesh.Surfaces)
                {
                    var ds = CreateSurfaceCore(dstMesh, ss.Material.Copy());
                    ds.ShareGeometryFrom(ss);
                }
                // Copy already duplicated src's built MeshInstance3D + ArrayMesh + Materials;
                // do not rebuild or mutate the shared ArrayMesh unless dstMesh is later modified.
                dstMesh.GeometryDirty = false;
                dstMesh.MaterialDirty = false;
                dstMesh.ColorAlphaOnlyDirty = false;
                if (copy is MeshInstance3D dstMi && Nodes[srcId] is MeshInstance3D srcMi)
                    dstMi.Mesh = srcMi.Mesh;
                // Inherited triangles carry the source surface IDs. Rebind them if selected.
                dstMesh.HasCollisionGeometry = srcMesh.HasCollisionGeometry;
            }
            if (Players.TryGetValue(srcId, out var player)) Players.Add(dstId, player.Copy());
        }
        return clone;
    });

    public static void FreeEntity(int entity) => Run(() => FreeEntityMain(entity));

    private static void FreeEntityMain(int entity)
    {
        if (entity == 0) return;
        var ids = Scene.GetSubtreeEntityIds(entity);
        Scene.FreeEntity(entity);
        foreach (var id in ids)
        {
            if (Nodes.Remove(id, out var node)) node.QueueFree();
            if (NodeSync.Remove(id, out var removed))
            {
                removed.Removed = true;
                if (removed.Group is { } group && --group.Live == 0)
                {
                    EntityGroups.Remove(group);
                    group.Root.QueueFree();
                }
            }
            Cameras.Remove(id);
            if (Meshes.Remove(id, out var mesh))
            {
                DirtyMeshes.Remove(mesh);
                DirtyCollisions.Remove(mesh);
                foreach (var s in mesh.Surfaces) DynamicSurfaces.Remove(s.Handle);
            }
            Players.Remove(id);
            Terrains.Remove(id);
            Spatial.Forget(id);
            Md2Models.Remove(id);
        }
    }

    private static Godot.Color Rgb(float red, float green, float blue) =>
        new(Math.Clamp(red / 255f, 0, 1), Math.Clamp(green / 255f, 0, 1), Math.Clamp(blue / 255f, 0, 1));

    public static void CameraRange(int camera, float near, float far) => Run(() =>
    {
        var node = NodeFor<Camera3D>(camera);
        var st = Cameras[camera];
        st.Near = near;
        st.Far = far;
        // Original Blitz3D stores degenerate ranges (e.g., far = 0 on dark/blackout frames) without throwing.
        float safeNear = float.IsFinite(near) && near > 0f ? Math.Clamp(near, 0.001f, 10000f) : 0.01f;
        float safeFar = float.IsFinite(far) && far > safeNear ? MathF.Max(safeNear + 0.01f, far) : safeNear + 0.01f;
        node.Near = safeNear;
        node.Far = safeFar;
        ApplyCameraProjectionMain(camera, node, st);
    });

    public static void CameraClsColor(int camera, float red, float green, float blue) => Run(() =>
    {
        var col = Rgb(red, green, blue);
        Cameras[camera].BgColor = col;
        var node = NodeFor<Camera3D>(camera);
        if (node.Environment != null) node.Environment.BackgroundColor = col;
    });

    public static void CameraClsMode(int camera, int clsColor, int clsZBuffer) => Run(() =>
    {
        var st = Cameras[camera];
        st.ClearColor = clsColor != 0;
        st.ClearDepth = clsZBuffer != 0;
        if (st.ProjMode == 2 && !st.ClearColor) st.EverOrthoOverlay = true;
    });

    public static void CameraViewport(int camera, int x, int y, int vpWidth, int vpHeight) => Run(() =>
    {
        Cameras[camera].Viewport = (x, y, Math.Max(1, vpWidth), Math.Max(1, vpHeight));
    });

    public static void CameraFogMode(int camera, int mode) => Run(() =>
    {
        var st = Cameras[camera];
        st.FogMode = mode;
        ApplyCameraFogMain(NodeFor<Camera3D>(camera), st);
    });

    public static void CameraFogColor(int camera, float red, float green, float blue) => Run(() =>
    {
        var st = Cameras[camera];
        st.FogColor = Rgb(red, green, blue);
        ApplyCameraFogMain(NodeFor<Camera3D>(camera), st);
    });

    public static void CameraFogRange(int camera, float near, float far) => Run(() =>
    {
        var st = Cameras[camera];
        st.FogNear = near;
        st.FogFar = far;
        ApplyCameraFogMain(NodeFor<Camera3D>(camera), st);
    });

    private static void ApplyCameraFogMain(Camera3D node, BlitzCameraState st)
    {
        if (node.Environment == null) return;
        node.Environment.FogEnabled = st.FogMode != 0;
        node.Environment.FogMode = Godot.Environment.FogModeEnum.Depth;
        node.Environment.FogLightColor = st.FogColor;
        node.Environment.FogLightEnergy = 1f;
        node.Environment.FogDepthBegin = MathF.Max(0f, st.FogNear);
        node.Environment.FogDepthEnd = MathF.Max(st.FogNear + 0.01f, st.FogFar);
        node.Environment.FogDepthCurve = 1f;
    }

    public static void CameraProjMode(int camera, int mode) => Run(() =>
    {
        var node = NodeFor<Camera3D>(camera);
        var st = Cameras[camera];
        st.ProjMode = mode;
        if (mode == 2 && !st.ClearColor) st.EverOrthoOverlay = true;
        if (mode == 0) return;
        if (mode is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(mode));
        ApplyCameraProjectionMain(camera, node, st);
    });

    public static void CameraZoom(int camera, float zoom) => Run(() =>
    {
        var st = Cameras[camera];
        st.Zoom = float.IsFinite(zoom) && zoom > 0f ? zoom : 1f;
        ApplyCameraProjectionMain(camera, NodeFor<Camera3D>(camera), st);
    });

    private static void ApplyCameraProjectionMain(int camera, Camera3D node, BlitzCameraState st)
    {
        float safeZoom = float.IsFinite(st.Zoom) && st.Zoom > 0f ? st.Zoom : 1f;
        float safeNear = float.IsFinite(st.Near) && st.Near > 0f ? st.Near : 0.01f;
        node.Projection = st.ProjMode == 2 ? Camera3D.ProjectionType.Orthogonal : Camera3D.ProjectionType.Perspective;
        node.Fov = Math.Clamp(Mathf.RadToDeg(2f * Mathf.Atan(1f / safeZoom)), 1f, 179f);
        node.Size = MathF.Max(0.001f, 2f * safeNear / safeZoom);
    }

    public static void CameraProject(int camera, float x, float y, float z) => Run(() =>
    {
        var st = Cameras[camera];
        var vp = st.Viewport ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        var worldMat = ToNumMatrix(Scene.GetWorldTransform(camera));
        if (!NumMat.Invert(worldMat, out var view)) { _projectedPoint = default; return; }
        var pt = NumVec3.Transform(new NumVec3(x, y, z), view);
        _projectedPoint = default;
        if (st.ProjMode != 2 && !(pt.Z > 0 && pt.Z <= st.Far)) return;
        float w = st.Near * 2f / st.Zoom;
        float h = w * vp.H / vp.W;
        float scale = st.ProjMode == 2 ? 1f : st.Near / pt.Z;
        _projectedPoint = new NumVec3((pt.X * scale / w + 0.5f) * vp.W, (0.5f - pt.Y * scale / h) * vp.H, st.Near);
    });

    public static float ProjectedX() => _projectedPoint.X;
    public static float ProjectedY() => _projectedPoint.Y;
    public static float ProjectedZ() => _projectedPoint.Z;

    // This query uses only the managed camera, scene and vertex records.
    // Pending sprite and material setters cannot change its clip volume.
    public static int EntityInView(int entity, int camera)
    {
        Game.Token.ThrowIfCancellationRequested();
        if (!Cameras.TryGetValue(camera, out var st)) return 0;
        var vp = st.Viewport ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        var camWorld = ToNumMatrix(Scene.GetWorldTransform(camera));
        if (!NumMat.Invert(camWorld, out var view)) return 0;
        float aspect = (float)vp.W / Math.Max(1, vp.H);
        float depthScale = st.Far / (st.Far - st.Near);
        var proj = new NumMat(
            st.Zoom, 0, 0, 0,
            0, st.Zoom * aspect, 0, 0,
            0, 0, depthScale, 1,
            0, 0, -st.Near * depthScale, 0);
        var m = ToNumMatrix(Scene.GetWorldTransform(entity)) * view * proj;
        if (Meshes.TryGetValue(entity, out var mesh) && mesh.PlaneSegments == 0 && mesh.Sprite == null)
        {
            var (min, max, ok) = ComputeMeshBounds(mesh);
            if (!ok) return 0;
            return BoxIntersectsClipVolume(min, max, m) ? 1 : 0;
        }
        return BoxIntersectsClipVolume(NumVec3.Zero, NumVec3.Zero, m) ? 1 : 0;
    }

    private static bool BoxIntersectsClipVolume(NumVec3 min, NumVec3 max, NumMat m)
    {
        Span<NumVec3> corners =
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z),
            new(min.X, max.Y, min.Z), new(max.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z),
            new(min.X, max.Y, max.Z), new(max.X, max.Y, max.Z)
        ];
        int allOut = 0b111111;
        foreach (var c in corners)
        {
            float cx = c.X * m.M11 + c.Y * m.M21 + c.Z * m.M31 + m.M41;
            float cy = c.X * m.M12 + c.Y * m.M22 + c.Z * m.M32 + m.M42;
            float cz = c.X * m.M13 + c.Y * m.M23 + c.Z * m.M33 + m.M43;
            float cw = c.X * m.M14 + c.Y * m.M24 + c.Z * m.M34 + m.M44;
            int outCode = 0;
            if (cx < -cw) outCode |= 1;
            if (cx > cw) outCode |= 2;
            if (cy < -cw) outCode |= 4;
            if (cy > cw) outCode |= 8;
            if (cz < 0) outCode |= 16;
            if (cz > cw) outCode |= 32;
            allOut &= outCode;
            if (allOut == 0) return true;
        }
        return false;
    }

    public static int LinePick(float x, float y, float z, float dx, float dy, float dz, float radius = 0)
    {
        SyncDirtyCollisions();
        return Scene.LinePick(x, y, z, dx, dy, dz, radius);
    }

    public static int EntityPick(int entity, float range)
    {
        SyncDirtyCollisions();
        return Scene.EntityPick(entity, range);
    }

    public static int EntityVisible(int source, int destination)
    {
        SyncDirtyCollisions();
        return Scene.EntityVisible(source, destination) ? 1 : 0;
    }

    public static int CameraPick(int camera, float x, float y)
    {
        var st = Call(() => Cameras[camera].Copy());
        var vp = st.Viewport ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        float w = st.Near * 2f / st.Zoom;
        float h = w * vp.H / vp.W;
        float nx = (x / vp.W - 0.5f) * w;
        float ny = (0.5f - y / vp.H) * h;
        var camWorld = ToNumMatrix(Scene.GetWorldTransform(camera));
        var origin = st.ProjMode == 2 ? new NumVec3(nx, ny, 0) : NumVec3.Zero;
        var dir = st.ProjMode == 2 ? new NumVec3(0, 0, st.Far) : new NumVec3(nx * st.Far / st.Near, ny * st.Far / st.Near, st.Far);
        origin = NumVec3.Transform(origin, camWorld);
        dir = NumVec3.TransformNormal(dir, camWorld);
        return LinePick(origin.X, origin.Y, origin.Z, dir.X, dir.Y, dir.Z);
    }

    public static int CreateLight(int type = 1, int parent = 0) => Call(() =>
    {
        Light3D light = type switch
        {
            1 => new DirectionalLight3D { Visible = false },
            2 => new OmniLight3D { Visible = false },
            3 => new SpotLight3D { Visible = false },
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        return Attach(light, Scene.CreatePivot(parent));
    });

    public static void LightColor(int light, float red, float green, float blue) =>
        Run(() => NodeFor<Light3D>(light).LightColor = Rgb(red, green, blue));

    public static void LightRange(int light, float range) => Run(() =>
    {
        switch (NodeFor<Light3D>(light))
        {
            case OmniLight3D omni: omni.OmniRange = MathF.Max(0.01f, range); break;
            case SpotLight3D spot: spot.SpotRange = MathF.Max(0.01f, range); break;
        }
    });

    public static void LightConeAngles(int light, float innerAngle, float outerAngle) => Run(() =>
    {
        if (NodeFor<Light3D>(light) is SpotLight3D spot)
            spot.SpotAngle = Math.Clamp(outerAngle * 0.5f, 1f, 89f);
    });

    public static void AmbientLight(float red, float green, float blue) => Run(() =>
    {
        var col = Rgb(red, green, blue);
        if (world != null) world.AmbientLightColor = col;
        foreach (var camId in Cameras.Keys)
            if (Nodes.TryGetValue(camId, out var n) && n is Camera3D c && c.Environment != null)
                c.Environment.AmbientLightColor = col;
    });

    private static Vector3 ToGodot(SceneVector3 v) => new(v.X, v.Y, -v.Z);

    private static NumMat ToNumMatrix(SceneTransform t) => new(
        t.BasisX.X, t.BasisX.Y, t.BasisX.Z, 0,
        t.BasisY.X, t.BasisY.Y, t.BasisY.Z, 0,
        t.BasisZ.X, t.BasisZ.Y, t.BasisZ.Z, 0,
        t.Position.X, t.Position.Y, t.Position.Z, 1);

    private static Transform3D NumMatrixToGodot(NumMat m) => new(
        new Vector3(m.M11, m.M12, -m.M13),
        new Vector3(m.M21, m.M22, -m.M23),
        new Vector3(-m.M31, -m.M32, m.M33),
        new Vector3(m.M41, m.M42, -m.M43));

    private static bool IsOrthoOverlayEntity(int id)
    {
        int cur = Scene.GetParent(id);
        while (cur != 0)
        {
            if (Cameras.TryGetValue(cur, out var cst) && (cst.EverOrthoOverlay || (cst.ProjMode == 2 && !cst.ClearColor)))
                return true;
            cur = Scene.GetParent(cur);
        }
        return false;
    }

    private static readonly List<(int Id, Camera3D Node, BlitzCameraState State)> ActivePerspective = [];
    private static readonly List<(int Id, BlitzCameraState State)> ActiveOrthoOverlay = [];

    public static void RenderWorld(float tween = 1) => Run(() =>
    {
        long tStart = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncAllDirtyMeshesMain();
        long tAfterMesh = System.Diagnostics.Stopwatch.GetTimestamp();
        Game.ProfSyncMeshMs += System.Diagnostics.Stopwatch.GetElapsedTime(tStart, tAfterMesh).TotalMilliseconds;

        var activePerspective = ActivePerspective;
        var activeOrthoOverlay = ActiveOrthoOverlay;
        activePerspective.Clear();
        activeOrthoOverlay.Clear();

        foreach (var (id, st) in Cameras)
        {
            if (st.ProjMode == 0 || !Scene.IsVisibleInHierarchy(id)) continue;
            if (st.ProjMode == 2 && !st.ClearColor)
                activeOrthoOverlay.Add((id, st));
            else if (Nodes.TryGetValue(id, out var n) && n is Camera3D cam)
                activePerspective.Add((id, cam, st));
        }

        // 1. Main 3D camera pass (Godot native Camera3D + Node3D scene).
        if (activePerspective.Count > 0)
        {
            var mainCam = activePerspective[0];
            var mainCamWorld = ToNumMatrix(Scene.GetWorldTransform(mainCam.Id));

            if (mainCam.State.ClearColor)
            {
                var vp = mainCam.State.Viewport;
                if (vp == null || (vp.Value.X <= 0 && vp.Value.Y <= 0 && vp.Value.W >= width && vp.Value.H >= height))
                    ClearPendingOverlayFor3D();
            }

            triangles = 0;
            // Traverse enabled subtrees once. Parent-before-child order also
            // propagates overlay membership after reparenting or camera changes.
            Scene.CopyVisibleEntityWorlds(VisibleIds, VisibleWorlds);
            drawGeneration++;
            for (int i = 0; i < VisibleIds.Count; i++)
            {
                int id = VisibleIds[i];
                if (!NodeSync.TryGetValue(id, out var sync)) continue;
                int parent = Scene.GetParent(id);
                sync.Overlay = (parent != 0 && NodeSync.TryGetValue(parent, out var ancestor) && ancestor.Overlay)
                    || (Cameras.TryGetValue(id, out var camera) && camera.EverOrthoOverlay);
                if (sync.IsPivot || (sync.Overlay && sync.Node is MeshInstance3D)) continue;
                var node = sync.Node;
                if (sync.MeshRec == null && node is MeshInstance3D) sync.MeshRec = Meshes.GetValueOrDefault(id);
                if (sync.LastDraw == 0) node.Visible = true;
                sync.LastDraw = drawGeneration;
                drawing.Add(sync);
                var t = VisibleWorlds[i];
                Transform3D nextTransform;
                if (sync.MeshRec is { } meshRec)
                {
                    // A hidden mesh keeps its CPU data dirty until first shown.
                    if (meshRec.GeometryDirty || meshRec.MaterialDirty)
                    {
                        Game.ProfDirtyMeshes++;
                        SyncMeshMain(meshRec);
                    }
                    if (meshRec.Sprite != null)
                    {
                        var spriteMat = BuildSpriteWorldMatrix(meshRec.Sprite, ToNumMatrix(t), mainCamWorld);
                        nextTransform = NumMatrixToGodot(spriteMat);
                    }
                    else
                    {
                        nextTransform = new Transform3D(ToGodot(t.BasisX), ToGodot(t.BasisY), -ToGodot(t.BasisZ), ToGodot(t.Position));
                    }
                    triangles += meshRec.CachedTriCount;
                }
                else
                {
                    nextTransform = new Transform3D(ToGodot(t.BasisX), ToGodot(t.BasisY), -ToGodot(t.BasisZ), ToGodot(t.Position));
                }

                if (!sync.Initialized || !nextTransform.IsEqualApprox(sync.LastTransform))
                {
                    node.Transform = nextTransform;
                    sync.LastTransform = nextTransform;
                }
                sync.Initialized = true;
            }

            foreach (var sync in lastDrawn)
            {
                if (sync.Removed || sync.LastDraw == drawGeneration) continue;
                sync.Node.Visible = false;
                sync.LastDraw = 0;
            }
            lastDrawn.Clear();
            (lastDrawn, drawing) = (drawing, lastDrawn);

            // Scene-tree Camera3Ds stay non-current; offscreen SubViewport cameras mirror _lastRendered3DCameraId.
            foreach (var (id, _) in Cameras)
                if (Nodes.TryGetValue(id, out var n) && n is Camera3D c && c.Current)
                    c.ClearCurrent(false);

            _lastRendered3DCameraId = mainCam.Id;
            _rendered3DThisFrame = true;
            Game.ProfNodeSyncMs += System.Diagnostics.Stopwatch.GetElapsedTime(tAfterMesh).TotalMilliseconds;
        }

        // 2. Orthographic overlay camera passes (e.g., AATextCam, fresize_cam, ark_blur_cam).
        long tOrtho = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (camId, st) in activeOrthoOverlay)
            RenderOrthoOverlayPassMain(camId, st);
        Game.ProfOrthoMs += System.Diagnostics.Stopwatch.GetElapsedTime(tOrtho).TotalMilliseconds;
        double rwTotal = System.Diagnostics.Stopwatch.GetElapsedTime(tStart).TotalMilliseconds;
        Game.ProfRenderWorldMs += rwTotal;
        if (Host.ProfileFrames && rwTotal > 250)
            GD.Print($"[BLITZ_SLOWRW] flip={Game.Flips} totalMs={rwTotal:F0} meshMs={System.Diagnostics.Stopwatch.GetElapsedTime(tStart, tAfterMesh).TotalMilliseconds:F0} lastBatch={_lastSyncBatch} orthoMs={System.Diagnostics.Stopwatch.GetElapsedTime(tOrtho).TotalMilliseconds:F0} nodes={Nodes.Count} meshes={Meshes.Count} ortho={activeOrthoOverlay.Count} persp={activePerspective.Count}");
        activePerspective.Clear();
        activeOrthoOverlay.Clear();
    });

    private static void RenderOrthoOverlayPassMain(int camId, BlitzCameraState st)
    {
        var vp = st.Viewport ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        if (vp.W <= 0 || vp.H <= 0) return;
        if (!float.IsFinite(st.Near) || !float.IsFinite(st.Far) || st.Near <= 0f || st.Far <= st.Near) return;

        var camWorld = ToNumMatrix(Scene.GetWorldTransform(camId));
        if (!NumMat.Invert(camWorld, out var view)) return;

        float aspect = (float)vp.W / vp.H;
        float xScale = st.Zoom / st.Near;
        float yScale = st.Zoom * aspect / st.Near;

        // Collect visible meshes within [Near, Far] of this ortho camera, sorted by EntityOrder descending.
        // Isolated overlay cameras positioned far from world origin (e.g., ark_blur_cam at z=10000, AATextCam at z=-20000)
        // only render their own subtree, avoiding a full scan of thousands of static world meshes every frame.
        var candidates = new List<(BlitzMeshRecord Mesh, NumMat World)>();
        bool isolatedFarOrtho = MathF.Abs(camWorld.M41) > 1000f || MathF.Abs(camWorld.M42) > 1000f || MathF.Abs(camWorld.M43) > 1000f;
        if (isolatedFarOrtho)
        {
            var subtree = Scene.GetSubtreeEntityIds(camId);
            for (int i = 0; i < subtree.Length; i++)
            {
                int id = subtree[i];
                if (id == camId || !Meshes.TryGetValue(id, out var rec) || !Scene.IsVisibleInHierarchy(id)) continue;
                var worldMat = ToNumMatrix(Scene.GetWorldTransform(id));
                if (rec.Sprite != null) worldMat = BuildSpriteWorldMatrix(rec.Sprite, worldMat, camWorld);
                var originCam = NumVec3.Transform(NumVec3.Zero, worldMat * view);
                if (originCam.Z < st.Near - 0.5f || originCam.Z > st.Far + 0.5f) continue;
                candidates.Add((rec, worldMat));
            }
        }
        else
        {
            foreach (var (id, rec) in Meshes)
            {
                if (!Scene.IsVisibleInHierarchy(id)) continue;
                var worldMat = ToNumMatrix(Scene.GetWorldTransform(id));
                if (rec.Sprite != null) worldMat = BuildSpriteWorldMatrix(rec.Sprite, worldMat, camWorld);
                var originCam = NumVec3.Transform(NumVec3.Zero, worldMat * view);
                if (originCam.Z < st.Near - 0.5f || originCam.Z > st.Far + 0.5f) continue;
                candidates.Add((rec, worldMat));
            }
        }

        candidates.Sort((a, b) => b.Mesh.Order.CompareTo(a.Mesh.Order));

        float clipMinX = vp.X, clipMinY = vp.Y, clipMaxX = vp.X + vp.W, clipMaxY = vp.Y + vp.H;

        // A triangle clipped to a rectangle has at most seven vertices.
        // Even arbitrary inside/outside masks emit at most 1.5x per edge
        // (3 -> 4 -> 6 -> 9 -> 13). Allocate both work areas once per pass.
        Span<OverlayVertex> poly = stackalloc OverlayVertex[16];
        Span<OverlayVertex> scratch = stackalloc OverlayVertex[16];
        foreach (var (meshRec, worldMat) in candidates)
        {
            var mv = worldMat * view;
            foreach (var surf in meshRec.Surfaces)
            {
                if (surf.Vertices.Count == 0 || surf.Indices.Count < 3) continue;

                var matColor = surf.Material.Color;
                if (meshRec.HasEntityColor)
                    matColor = new Godot.Color(meshRec.EntityMaterial.Color.R, meshRec.EntityMaterial.Color.G, meshRec.EntityMaterial.Color.B, matColor.A);
                if (meshRec.HasEntityAlpha)
                    matColor.A = meshRec.EntityMaterial.Color.A;

                int effects = surf.Material.Effects | (meshRec.HasEntityFX ? meshRec.EntityMaterial.Effects : 0);
                bool useVertColor = (effects & 2) != 0;
                if (!useVertColor && matColor.A <= 0.001f) continue;
                int blend = meshRec.HasEntityBlend ? meshRec.EntityMaterial.Blend : surf.Material.Blend;

                BlitzTextureRecord? texRec = null;
                int texFrame = 0;
                var additive = Vector3.Zero;
                for (int l = 0; l < 8; l++)
                {
                    var layer = meshRec.HasEntityTexture && meshRec.EntityMaterial.Layers[l].Texture != null
                        ? meshRec.EntityMaterial.Layers[l]
                        : surf.Material.Layers[l];
                    if (layer.Texture is not { Blend: not 0 } tex) continue;
                    if (texRec == null) { texRec = tex; texFrame = layer.Frame; }
                    // Capture solid additive layers now. BASIC may clear them again before Flip.
                    else if (tex.Blend == 3 && tex.GetFrame(layer.Frame).SolidRgb is { } rgb)
                        additive += rgb;
                }

                var pts = new List<Vector2>(surf.Indices.Count);
                var cols = new List<Godot.Color>(surf.Indices.Count);
                var uvs = new List<Vector2>(surf.Indices.Count);

                for (int i = 0; i + 2 < surf.Indices.Count; i += 3)
                {
                    int ia = surf.Indices[i], ib = surf.Indices[i + 1], ic = surf.Indices[i + 2];
                    if ((uint)ia >= (uint)surf.Vertices.Count || (uint)ib >= (uint)surf.Vertices.Count || (uint)ic >= (uint)surf.Vertices.Count)
                        continue;

                    var va = surf.Vertices[ia];
                    var vb = surf.Vertices[ib];
                    var vc = surf.Vertices[ic];

                    var pa = NumVec3.Transform(va.Pos, mv);
                    var pb = NumVec3.Transform(vb.Pos, mv);
                    var pc = NumVec3.Transform(vc.Pos, mv);

                    // Strict near/far cull: skip triangles behind or crossing near plane, or entirely beyond far plane.
                    if (pa.Z < st.Near || pb.Z < st.Near || pc.Z < st.Near ||
                        (pa.Z > st.Far && pb.Z > st.Far && pc.Z > st.Far))
                        continue;

                    Vector2 Project(NumVec3 p) => new(
                        vp.X + (p.X * xScale * 0.5f + 0.5f) * vp.W,
                        vp.Y + (0.5f - p.Y * yScale * 0.5f) * vp.H);

                    Godot.Color Col(BlitzVertex v) => useVertColor
                        ? new Godot.Color(matColor.R * v.Color.R, matColor.G * v.Color.G, matColor.B * v.Color.B, matColor.A * v.Color.A)
                        : matColor;

                    Vector2 Uv(BlitzVertex v) => texRec != null && texRec.CoordSet != 0 ? v.Uv1 : v.Uv0;

                    poly[0] = new(Project(pa), Col(va), Uv(va));
                    poly[1] = new(Project(pb), Col(vb), Uv(vb));
                    poly[2] = new(Project(pc), Col(vc), Uv(vc));
                    int count = ClipTriangle(poly, scratch, clipMinX, clipMinY, clipMaxX, clipMaxY);
                    for (int k = 1; k + 1 < count; k++)
                    {
                        pts.Add(poly[0].Pos); cols.Add(poly[0].Col); uvs.Add(poly[0].Uv);
                        pts.Add(poly[k].Pos); cols.Add(poly[k].Col); uvs.Add(poly[k].Uv);
                        pts.Add(poly[k + 1].Pos); cols.Add(poly[k + 1].Col); uvs.Add(poly[k + 1].Uv);
                    }
                }

                if (pts.Count >= 3)
                {
                    var buffer = texRec?.GetFrame(texFrame);
                    if (buffer?.ScreenCopy is { } region && region.Size == new Vector2I(width, height))
                        AlignScreenCopy(buffer, region, pts, uvs);
                    EnqueueOverlayTriangles(new BlitzOverlayTriangles
                    {
                        Points = pts.ToArray(),
                        Colors = cols.ToArray(),
                        Uvs = uvs.ToArray(),
                        Additive = additive,
                        Texture = buffer,
                        BlendMode = blend
                    });
                }
            }
        }
    }

    // D3D-era fullscreen quads sometimes add half a texel to each UV. Godot
    // already samples at pixel centers. Only undo an exact 1:1 screen mapping.
    private static void AlignScreenCopy(BlitzPixelBuffer buffer, Rect2I region, List<Vector2> points, List<Vector2> uvs)
    {
        var size = new Vector2(buffer.Width, buffer.Height);
        Vector2 origin = region.Position;
        for (int i = 0; i < points.Count; i++)
        {
            var bias = uvs[i] * size - origin - points[i];
            if ((bias - Vector2.One * 0.5f).LengthSquared() > 0.0001f) return;
        }
        for (int i = 0; i < points.Count; i++)
            uvs[i] = (points[i] + origin) / size;
    }

    private readonly record struct OverlayVertex(Vector2 Pos, Godot.Color Col, Vector2 Uv);

    private static int ClipTriangle(Span<OverlayVertex> poly, Span<OverlayVertex> scratch,
        float minX, float minY, float maxX, float maxY)
    {
        bool Inside(Vector2 p) => p.X >= minX && p.X <= maxX && p.Y >= minY && p.Y <= maxY;
        if (Inside(poly[0].Pos) && Inside(poly[1].Pos) && Inside(poly[2].Pos)) return 3;

        int n = ClipEdge(poly[..3], scratch, minX, horizontal: true, minimum: true);
        n = ClipEdge(scratch[..n], poly, maxX, horizontal: true, minimum: false);
        n = ClipEdge(poly[..n], scratch, minY, horizontal: false, minimum: true);
        return ClipEdge(scratch[..n], poly, maxY, horizontal: false, minimum: false);
    }

    private static int ClipEdge(ReadOnlySpan<OverlayVertex> input, Span<OverlayVertex> output,
        float limit, bool horizontal, bool minimum)
    {
        if (input.IsEmpty) return 0;
        var prev = input[^1];
        float a = horizontal ? prev.Pos.X : prev.Pos.Y;
        bool prevIn = minimum ? a >= limit : a <= limit;
        int count = 0;
        foreach (var cur in input)
        {
            float b = horizontal ? cur.Pos.X : cur.Pos.Y;
            bool curIn = minimum ? b >= limit : b <= limit;
            if (curIn != prevIn)
            {
                float t = Math.Clamp((limit - a) / (b - a), 0f, 1f);
                output[count++] = new(prev.Pos.Lerp(cur.Pos, t), prev.Col.Lerp(cur.Col, t), prev.Uv.Lerp(cur.Uv, t));
            }
            if (curIn) output[count++] = cur;
            prev = cur;
            a = b;
            prevIn = curIn;
        }
        return count;
    }

    public static int TrisRendered() => triangles;
}
