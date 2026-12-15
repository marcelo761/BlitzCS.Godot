#nullable enable

using System.Globalization;
using Godot;

namespace BlitzCS.GodotHost;

/// <summary>BASIC commands that address real Godot scene nodes through Blitz3D entity handles.</summary>
/// <remarks>Blitz3D is left-handed with +Z forward. Godot is right-handed with -Z forward. Positions
/// map to (x, y, -z), as in the legacy renderer. Rotations conjugate by that mirror, so Blitz
/// pitch, yaw and roll become Godot YXZ Euler angles (-pitch, yaw, roll).</remarks>
public static class BehaviourCommands
{
    private static readonly Dictionary<int, ulong> Nodes = [];
    private static readonly Dictionary<ulong, int> Handles = [];
    private static int nextHandle;

    [ThreadStatic] private static Node? self;

    internal static void Enter(Node? target) => self = target;
    internal static void Leave() => self = null;

    internal static int HandleOf(Node node)
    {
        ulong id = node.GetInstanceId();
        if (Handles.TryGetValue(id, out int handle)) return handle;
        handle = ++nextHandle;
        Nodes[handle] = id;
        Handles[id] = handle;
        return handle;
    }

    internal static void Forget(Node node)
    {
        if (Handles.Remove(node.GetInstanceId(), out int handle)) Nodes.Remove(handle);
    }

    private static Node NodeOf(int entity)
    {
        if (Nodes.TryGetValue(entity, out ulong id) && GodotObject.InstanceFromId(id) is Node node && GodotObject.IsInstanceValid(node))
            return node;
        throw new InvalidOperationException($"Entity handle {entity} does not refer to a live Godot node.");
    }

    private static Node3D SpatialOf(int entity) => NodeOf(entity) as Node3D
        ?? throw new InvalidOperationException($"Entity {entity} ({NodeOf(entity).Name}) is not a Node3D.");

    private static Vector3 Mirror(float x, float y, float z) => new(x, y, -z);

    private static Quaternion Rotation(float pitch, float yaw, float roll) =>
        Basis.FromEuler(new Vector3(Mathf.DegToRad(-pitch), Mathf.DegToRad(yaw), Mathf.DegToRad(roll)), EulerOrder.Yxz)
            .GetRotationQuaternion();

    private static Quaternion ParentRotation(Node3D node) =>
        node.GetParentNode3D() is { } parent ? parent.GlobalBasis.GetRotationQuaternion() : Quaternion.Identity;

    private static Vector3 Angles(Node3D node, int global) =>
        (global != 0 ? node.GlobalBasis.GetRotationQuaternion() : node.Quaternion).GetEuler(EulerOrder.Yxz);

    /// <summary>Returns the node this behaviour drives.</summary>
    public static int Self() => HandleOf(self ?? throw new InvalidOperationException("Self() is only valid inside a behaviour."));

    /// <summary>Finds a node by Godot path, relative to Self(). Returns 0 when it does not exist.</summary>
    public static int FindNode(string path)
    {
        var from = self ?? throw new InvalidOperationException("FindNode() is only valid inside a behaviour.");
        return from.GetNodeOrNull(path) is { } node ? HandleOf(node) : 0;
    }

    public static string EntityName(int entity) => NodeOf(entity).Name;

    public static void PositionEntity(int entity, float x, float y, float z, int global = 0)
    {
        var node = SpatialOf(entity);
        if (global != 0) node.GlobalPosition = Mirror(x, y, z);
        else node.Position = Mirror(x, y, z);
    }

    public static void TranslateEntity(int entity, float x, float y, float z, int global = 0)
    {
        var node = SpatialOf(entity);
        if (global != 0) node.GlobalPosition += Mirror(x, y, z);
        else node.Position += Mirror(x, y, z);
    }

    public static void MoveEntity(int entity, float x, float y, float z)
    {
        var node = SpatialOf(entity);
        node.Position += node.Quaternion * Mirror(x, y, z);
    }

    public static void RotateEntity(int entity, float pitch, float yaw, float roll, int global = 0)
    {
        var node = SpatialOf(entity);
        var rotation = Rotation(pitch, yaw, roll);
        node.Quaternion = global != 0 ? (ParentRotation(node).Inverse() * rotation).Normalized() : rotation;
    }

    public static void TurnEntity(int entity, float pitch, float yaw, float roll, int global = 0)
    {
        var node = SpatialOf(entity);
        var turn = Rotation(pitch, yaw, roll);
        if (global == 0)
        {
            node.Quaternion = (node.Quaternion * turn).Normalized();
            return;
        }
        var parent = ParentRotation(node);
        node.Quaternion = (parent.Inverse() * turn * parent * node.Quaternion).Normalized();
    }

    public static void ScaleEntity(int entity, float x, float y, float z) => SpatialOf(entity).Scale = new Vector3(x, y, z);

    public static float EntityX(int entity, int global = 0) => (global != 0 ? SpatialOf(entity).GlobalPosition : SpatialOf(entity).Position).X;
    public static float EntityY(int entity, int global = 0) => (global != 0 ? SpatialOf(entity).GlobalPosition : SpatialOf(entity).Position).Y;
    public static float EntityZ(int entity, int global = 0) => -(global != 0 ? SpatialOf(entity).GlobalPosition : SpatialOf(entity).Position).Z;
    public static float EntityPitch(int entity, int global = 0) => -Mathf.RadToDeg(Angles(SpatialOf(entity), global).X);
    public static float EntityYaw(int entity, int global = 0) => Mathf.RadToDeg(Angles(SpatialOf(entity), global).Y);
    public static float EntityRoll(int entity, int global = 0) => Mathf.RadToDeg(Angles(SpatialOf(entity), global).Z);

    /// <summary>Reads any Godot property as text, for example "visible" or "mesh:size".</summary>
    public static string NodeProperty(int entity, string property)
    {
        Variant value = NodeOf(entity).GetIndexed(property);
        return value.VariantType switch
        {
            Variant.Type.Nil => "",
            Variant.Type.Float => value.AsDouble().ToString(CultureInfo.InvariantCulture),
            Variant.Type.String or Variant.Type.StringName => value.AsString(),
            _ => GD.VarToStr(value),
        };
    }

    /// <summary>Sets a Godot property from text. The text is converted to the property's current type.</summary>
    public static void SetNodeProperty(int entity, string property, string value)
    {
        var node = NodeOf(entity);
        Variant current = node.GetIndexed(property);
        Variant converted = current.VariantType switch
        {
            Variant.Type.Bool => value.Trim() is "1" || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase),
            Variant.Type.Int => long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture),
            Variant.Type.Float => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture),
            Variant.Type.String => value,
            Variant.Type.StringName => new StringName(value),
            Variant.Type.NodePath => new NodePath(value),
            _ => GD.StrToVar(value),
        };
        if (current.VariantType is not (Variant.Type.Nil or Variant.Type.Bool or Variant.Type.Int or Variant.Type.Float
                or Variant.Type.String or Variant.Type.StringName or Variant.Type.NodePath)
            && converted.VariantType != current.VariantType)
            throw new FormatException($"Cannot convert '{value}' to {current.VariantType} for property '{property}'.");
        node.SetIndexed(property, converted);
    }
}
