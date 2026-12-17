#if TOOLS
#nullable enable
using Blitz3DCS.Engine;
using Blitz3DCS.Runtime;
using Godot;
using Matrix = System.Numerics.Matrix4x4;
using Vec = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

[Tool]
public partial class B3dSceneImporter : EditorImportPlugin
{
    public override string _GetImporterName() => "blitzcs.b3d_scene";
    public override string _GetVisibleName() => "Blitz3D Scene";
    public override string[] _GetRecognizedExtensions() => ["b3d"];
    public override string _GetSaveExtension() => "scn";
    public override string _GetResourceType() => "PackedScene";
    public override int _GetPresetCount() => 0;
    public override bool _CanImportThreaded() => false;
    public override Godot.Collections.Array<Godot.Collections.Dictionary> _GetImportOptions(string path, int presetIndex) => [];

    public override Error _Import(string sourceFile, string savePath, Godot.Collections.Dictionary options,
        Godot.Collections.Array<string> platformVariants, Godot.Collections.Array<string> genFiles)
    {
        var root = new Node3D { Name = Path.GetFileNameWithoutExtension(sourceFile).ValidateNodeName() };
        try
        {
            string path = ProjectSettings.GlobalizePath(sourceFile);
            using var input = File.OpenRead(path);
            var model = B3dLoader.Load(input);
            var materials = BuildMaterials(model, path);
            var pose = new B3dPose(model);
            B3dAnimationEvaluator.EvaluateInto(model, 0, pose);
            foreach (var node in pose.Nodes)
            {
                if (node.Source.Mesh is not { } geometry) continue;
                var mesh = BuildMesh(node.Source, geometry, node.ModelMatrix, pose, materials);
                if (mesh.GetSurfaceCount() == 0) continue;
                var instance = new MeshInstance3D
                {
                    Name = node.Source.Name.ValidateNodeName() is { Length: > 0 } name ? name : "Mesh",
                    Mesh = mesh
                };
                root.AddChild(instance, forceReadableName: true);
                instance.Owner = root;
            }
            if (root.GetChildCount() == 0) throw new InvalidDataException("B3D contains no mesh surfaces.");
            using var scene = new PackedScene();
            var result = scene.Pack(root);
            return result == Error.Ok ? ResourceSaver.Save(scene, savePath + ".scn") : result;
        }
        catch (Exception error)
        {
            GD.PushError($"BlitzCS could not import {sourceFile}: {error.Message}");
            return Error.InvalidData;
        }
        finally { root.Free(); }
    }

    private static ArrayMesh BuildMesh(B3dNode node, B3dMesh source, Matrix transform, B3dPose pose,
        StandardMaterial3D[] materials)
    {
        int count = source.Vertices.Count;
        var positions = new B3dVector3[count];
        var normals = new B3dVector3[count];
        new B3dSkinningBuffer(pose, node).DeformInto(pose, positions, normals);
        var normalTransform = Matrix.Invert(transform, out var inverse) ? Matrix.Transpose(inverse) : Matrix.Identity;
        var points = new Vector3[count];
        var directions = new Vector3[count];
        var uv = new Vector2[count];
        var colors = new Color[count];
        for (int i = 0; i < count; i++)
        {
            var p = positions[i];
            var n = normals[i];
            var v = source.Vertices[i];
            var pt = Vec.Transform(new Vec(p.X, p.Y, p.Z), transform);
            var dir = Vec.TransformNormal(new Vec(n.X, n.Y, n.Z), normalTransform);
            points[i] = new Vector3(pt.X, pt.Y, -pt.Z);
            directions[i] = new Vector3(dir.X, dir.Y, -dir.Z).Normalized();
            uv[i] = v.TextureCoordinates.Count > 0 && v.TextureCoordinates[0] is [var u, var t, ..] ? new Vector2(u, t) : Vector2.Zero;
            colors[i] = v.Color is { } c ? new Color(c.R, c.G, c.B, c.A) : Colors.White;
        }

        var mesh = new ArrayMesh();
        foreach (var group in source.TriangleGroups)
        {
            if (group.Triangles.Count == 0) continue;
            var indices = new int[group.Triangles.Count * 3];
            int cursor = 0;
            foreach (var triangle in group.Triangles)
            {
                indices[cursor++] = triangle.A;
                indices[cursor++] = triangle.B;
                indices[cursor++] = triangle.C;
            }
            var surfaceNormals = directions;
            if (directions.Any(n => n.IsZeroApprox()))
            {
                surfaceNormals = (Vector3[])directions.Clone();
                AnimatedGeometry.SmoothMissing(points, surfaceNormals, indices, new Vector3[count]);
            }
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points;
            arrays[(int)Mesh.ArrayType.Normal] = surfaceNormals;
            arrays[(int)Mesh.ArrayType.TexUV] = uv;
            arrays[(int)Mesh.ArrayType.Color] = colors;
            arrays[(int)Mesh.ArrayType.Index] = indices;
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            int brush = group.BrushId >= 0 ? group.BrushId : source.BrushId;
            if ((uint)brush < (uint)materials.Length)
                mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, materials[brush]);
        }
        return mesh;
    }

    private static StandardMaterial3D[] BuildMaterials(B3dModel model, string modelPath)
    {
        var textures = new Texture2D?[model.Textures.Count];
        var directory = Path.GetDirectoryName(modelPath)!;
        for (int i = 0; i < textures.Length; i++)
        {
            string name = Path.GetFileName(model.Textures[i].Name.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(name)) continue;
            string path = LegacyFiles.AssetPath(Path.Combine(directory, name));
            if (!File.Exists(path))
            {
                GD.PushWarning($"BlitzCS could not find texture {name} next to {modelPath}.");
                continue;
            }
            using var image = Commands.Draw_TryLoadRawImageMain(path);
            if (image is { } && !image.IsEmpty())
                textures[i] = ImageTexture.CreateFromImage(image);
        }
        return model.Brushes.Select(brush =>
        {
            var c = brush.Color;
            var material = new StandardMaterial3D
            {
                ResourceName = brush.Name,
                AlbedoColor = new Color(c.R, c.G, c.B, c.A),
                VertexColorUseAsAlbedo = (brush.Effects & 2) != 0,
                CullMode = (brush.Effects & 16) != 0 ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back
            };
            if ((brush.Effects & 1) != 0) material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
            int primary = brush.TextureIds.FirstOrDefault(id => (uint)id < (uint)textures.Length && textures[id] != null, -1);
            if (primary >= 0)
            {
                material.AlbedoTexture = textures[primary];
                int flags = model.Textures[primary].Flags;
                if ((flags & 4) != 0) material.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                else if ((flags & 2) != 0) material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            }
            if (c.A < 1f) material.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            return material;
        }).ToArray();
    }
}
#endif
