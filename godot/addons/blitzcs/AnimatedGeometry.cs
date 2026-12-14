using System.Runtime.InteropServices;
using Godot;
using Vec = System.Numerics.Vector3;

namespace BlitzCS.GodotHost;

// B3D triangle groups can each reference a small subset of the same vertex
// array. Keep BASIC indices intact and compact only the GPU representation.
internal sealed class AnimatedGeometry
{
    private sealed class Stream(int[] indices, (BlitzSurface Surface, int Index)[] vertices)
    {
        public readonly int[] Indices = indices;
        public readonly (BlitzSurface Surface, int Index)[] Vertices = vertices;
        public readonly byte[] Bytes = new byte[checked(vertices.Length * 20)];
        public readonly Vector3[] Normals = new Vector3[vertices.Length];
        public Vector3[]? Smooth;
    }

    private readonly List<Stream> streams = [];

    public void Compact(List<BlitzSurface> group, int[] indices, ref Vector3[] points,
        ref Vector3[] normals, ref Vector2[] uv0, ref Vector2[] uv1, ref Color[] colors)
    {
        var remap = new int[points.Length];
        foreach (int index in indices) remap[index] = 1;
        var vertices = new (BlitzSurface, int)[remap.Sum()];
        int source = 0, destination = 0;
        foreach (var surface in group)
        {
            for (int i = 0; i < surface.Vertices.Count; i++, source++)
            {
                if (remap[source] == 0) continue;
                remap[source] = destination;
                vertices[destination] = (surface, i);
                points[destination] = points[source];
                normals[destination] = normals[source];
                uv0[destination] = uv0[source];
                uv1[destination] = uv1[source];
                colors[destination++] = colors[source];
            }
        }
        for (int i = 0; i < indices.Length; i++) indices[i] = remap[indices[i]];
        Array.Resize(ref points, destination);
        Array.Resize(ref normals, destination);
        Array.Resize(ref uv0, destination);
        Array.Resize(ref uv1, destination);
        Array.Resize(ref colors, destination);
        streams.Add(new Stream(indices, vertices));
    }

    public static bool Supports(ArrayMesh mesh, int index, int count)
    {
        var format = (RenderingServer.ArrayFormat)mesh.SurfaceGetFormat(index);
        return RenderingServer.MeshSurfaceGetFormatVertexStride(format, count) == 12 &&
            RenderingServer.MeshSurfaceGetFormatNormalTangentStride(format, count) == 8 &&
            RenderingServer.MeshSurfaceGetFormatOffset(format, count, (int)Mesh.ArrayType.Normal) == count * 12 &&
            RenderingServer.MeshSurfaceGetFormatOffset(format, count, (int)Mesh.ArrayType.Tangent) == count * 12 + 4;
    }

    public static void SmoothMissing(ReadOnlySpan<Vector3> points, Span<Vector3> normals, int[] indices, Vector3[] sums)
    {
        Array.Clear(sums);
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var n = (points[c] - points[a]).Cross(points[b] - points[a]);
            sums[a] += n; sums[b] += n; sums[c] += n;
        }
        for (int i = 0; i < normals.Length; i++)
            if (normals[i].IsZeroApprox()) normals[i] = sums[i].IsZeroApprox() ? Vector3.Up : sums[i].Normalized();
    }

    public bool Update(ArrayMesh mesh)
    {
        Vec min = new(float.PositiveInfinity), max = -min;
        foreach (var stream in streams)
        {
            int count = stream.Vertices.Length;
            var positions = MemoryMarshal.Cast<byte, Vector3>(stream.Bytes.AsSpan(0, count * 12));
            var packed = MemoryMarshal.Cast<byte, ushort>(stream.Bytes.AsSpan(count * 12));
            bool smooth = false;
            for (int i = 0; i < count; i++)
            {
                var (surface, index) = stream.Vertices[i];
                if (index >= surface.Vertices.Count) return false;
                ref readonly var v = ref CollectionsMarshal.AsSpan(surface.Vertices)[index];
                min = Vec.Min(min, v.Pos);
                max = Vec.Max(max, v.Pos);
                positions[i] = new Vector3(v.Pos.X, v.Pos.Y, -v.Pos.Z);
                var n = new Vector3(v.Normal.X, v.Normal.Y, -v.Normal.Z);
                smooth |= n.IsZeroApprox();
                stream.Normals[i] = n;
                surface.Dirty = false;
            }
            if (smooth) SmoothMissing(positions, stream.Normals, stream.Indices, stream.Smooth ??= new Vector3[count]);
            // Godot's uncompressed 3D layout uses octahedral UNORM16 pairs
            // for normals and the generated tangent with positive handedness.
            for (int i = 0; i < count; i++)
            {
                var n = stream.Normals[i];
                var encoded = n.OctahedronEncode();
                var tangent = new Vector3(n.Z, -n.X, n.Y).Cross(n);
                var t = tangent == Vector3.Zero ? new Vector2(0.5f, 0.5f) : tangent.OctahedronEncode();
                int offset = i * 4;
                packed[offset] = Pack(encoded.X);
                packed[offset + 1] = Pack(encoded.Y);
                packed[offset + 2] = Pack(t.X);
                packed[offset + 3] = Pack(MathF.Max(t.Y, 1f / 32767) * 0.5f + 0.5f);
                if (packed[offset + 2] == 0 && packed[offset + 3] == ushort.MaxValue)
                    packed[offset + 2] = ushort.MaxValue;
            }
        }
        for (int i = 0; i < streams.Count; i++)
            mesh.SurfaceUpdateVertexRegion(i, 0, streams[i].Bytes);
        // Surface updates leave the original culling box unchanged.
        mesh.CustomAabb = new Aabb(new(min.X, min.Y, -max.Z), new(max.X - min.X, max.Y - min.Y, max.Z - min.Z)).Grow(0.001f);
        return true;
    }

    private static ushort Pack(float value) => (ushort)Math.Clamp(value * 65535f, 0f, 65535f);
}
