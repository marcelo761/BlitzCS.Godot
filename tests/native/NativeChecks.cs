using Blitz3DCS.Engine;
using BlitzCS.GodotHost;
using Godot;

namespace NativeTests;

/// <summary>Checks BlitzBehaviour in a running game, then reports and quits.</summary>
public partial class NativeChecks : Node3D
{
    private readonly List<string> failures = [];
    private readonly Dictionary<string, string> failed = [];
    private int frames;

    public override void _EnterTree()
    {
        // Behaviours start in their own _Ready, before this parent's _Ready.
        foreach (var name in new[] { "Cube/Spin", "Bad", "Loop", "Program" })
            GetNode<BlitzBehaviour>(name).Failed += message => failed[name] = message;
    }

    public override void _Process(double delta)
    {
        if (++frames != 30) return;
        Expect(failed.Count == 3 && !failed.ContainsKey("Cube/Spin"), $"exactly Bad, Loop and Program fail, got {string.Join("; ", failed)}");

        var cube = GetNode<MeshInstance3D>("Cube");
        Expect(cube.Position.IsEqualApprox(new Vector3(1, 2, -3)), $"PositionEntity 1,2,3 maps to (1,2,-3), got {cube.Position}");
        var forward = cube.Basis * Vector3.Forward;
        Expect(forward.IsEqualApprox(Vector3.Left), $"ten 9-degree yaw turns face left, got forward {forward}");
        Expect(!cube.Visible, "SetNodeProperty visible");
        Expect(GetNode<Node3D>("Marker").Position.IsEqualApprox(new Vector3(4, 5, 6)), "SetNodeProperty position");
        Expect(failed.GetValueOrDefault("Bad", "").Contains("bad_runtime.bb(3)"), $"runtime error names the BASIC line, got {failed.GetValueOrDefault("Bad")}");
        Expect(failed.GetValueOrDefault("Loop", "").Contains("5 seconds"), $"watchdog stops a runaway loop, got {failed.GetValueOrDefault("Loop")}");
        Expect(failed.GetValueOrDefault("Program", "").Contains("Create BlitzCS Scene"),
            $"a whole-program command points to Create BlitzCS Scene, got {failed.GetValueOrDefault("Program")}");
        CompareWithBlitz3D();

        var result = failures.Count == 0 ? "Native behaviour checks passed" : "Native behaviour checks FAILED\n" + string.Join("\n", failures);
        using (var file = Godot.FileAccess.Open("user://native_result.txt", Godot.FileAccess.ModeFlags.Write))
            file.StoreString(result);
        GD.Print(result);
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }

    // Applies the same commands to Godot nodes and to the BlitzCS scene graph.
    private void CompareWithBlitz3D()
    {
        var graph = new SceneGraph();
        var parentNode = new Node3D { Name = "ParityParent" };
        var childNode = new Node3D { Name = "ParityChild" };
        AddChild(parentNode);
        parentNode.AddChild(childNode);
        int parent = BehaviourCommands.HandleOf(parentNode), child = BehaviourCommands.HandleOf(childNode);
        int blitzParent = graph.CreatePivot(), blitzChild = graph.CreatePivot(blitzParent);

        void Both(Action<int, int> godot, Action<int, int> blitz)
        {
            godot(parent, child);
            blitz(blitzParent, blitzChild);
        }

        Both((p, _) => BehaviourCommands.RotateEntity(p, 20, 35, -10), (p, _) => graph.RotateEntity(p, 20, 35, -10));
        Both((p, _) => BehaviourCommands.PositionEntity(p, 3, -1, 2), (p, _) => graph.PositionEntity(p, 3, -1, 2));
        Both((_, c) => BehaviourCommands.PositionEntity(c, 1, 2, 3), (_, c) => graph.PositionEntity(c, 1, 2, 3));
        Both((_, c) => BehaviourCommands.TurnEntity(c, 15, -40, 25), (_, c) => graph.TurnEntity(c, 15, -40, 25));
        Both((_, c) => BehaviourCommands.MoveEntity(c, 0.5f, 0, 2), (_, c) => graph.MoveEntity(c, 0.5f, 0, 2));
        Both((_, c) => BehaviourCommands.TranslateEntity(c, -1, 0.25f, 1), (_, c) => graph.TranslateEntity(c, -1, 0.25f, 1));
        Both((_, c) => BehaviourCommands.TranslateEntity(c, 2, 0, -1, 1), (_, c) => graph.TranslateEntity(c, 2, 0, -1, true));
        Both((_, c) => BehaviourCommands.TurnEntity(c, 0, 30, 0, 1), (_, c) => graph.TurnEntity(c, 0, 30, 0, true));
        Both((_, c) => BehaviourCommands.PositionEntity(c, 4, 0, -2, 1), (_, c) => graph.PositionEntity(c, 4, 0, -2, true));
        Compare("after mixed commands");
        Both((_, c) => BehaviourCommands.RotateEntity(c, -25, 110, 5, 1), (_, c) => graph.RotateEntity(c, -25, 110, 5, true));
        Compare("after global RotateEntity");

        void Compare(string step)
        {
            var world = graph.GetWorldTransform(blitzChild);
            static Vector3 Mirror(SceneVector3 v) => new(v.X, v.Y, -v.Z);
            var expected = new Transform3D(Mirror(world.BasisX), Mirror(world.BasisY), -Mirror(world.BasisZ), Mirror(world.Position));
            var actual = childNode.GlobalTransform;
            Expect(Close(actual, expected), $"{step}: Godot {actual} matches Blitz3D {expected}");
            foreach (int global in new[] { 0, 1 })
            {
                bool g = global != 0;
                Expect(Near(BehaviourCommands.EntityX(child, global), graph.EntityX(blitzChild, g)) &&
                       Near(BehaviourCommands.EntityY(child, global), graph.EntityY(blitzChild, g)) &&
                       Near(BehaviourCommands.EntityZ(child, global), graph.EntityZ(blitzChild, g)),
                    $"{step}: EntityX/Y/Z global={global}");
                Expect(Angle(BehaviourCommands.EntityPitch(child, global), graph.EntityPitch(blitzChild, g)) &&
                       Angle(BehaviourCommands.EntityYaw(child, global), graph.EntityYaw(blitzChild, g)) &&
                       Angle(BehaviourCommands.EntityRoll(child, global), graph.EntityRoll(blitzChild, g)),
                    $"{step}: EntityPitch/Yaw/Roll global={global}: Godot " +
                    $"{BehaviourCommands.EntityPitch(child, global)},{BehaviourCommands.EntityYaw(child, global)},{BehaviourCommands.EntityRoll(child, global)} " +
                    $"Blitz3D {graph.EntityPitch(blitzChild, g)},{graph.EntityYaw(blitzChild, g)},{graph.EntityRoll(blitzChild, g)}");
            }
        }
    }

    private static bool Near(float a, float b) => Math.Abs(a - b) < 1e-3f;
    private static bool Angle(float a, float b) => Math.Abs(Mathf.Wrap(a - b, -180f, 180f)) < 1e-2f;

    private static bool Close(Transform3D a, Transform3D b) =>
        (a.Origin - b.Origin).Length() < 1e-3f && (a.Basis.X - b.Basis.X).Length() < 1e-4f &&
        (a.Basis.Y - b.Basis.Y).Length() < 1e-4f && (a.Basis.Z - b.Basis.Z).Length() < 1e-4f;

    private void Expect(bool condition, string message)
    {
        if (!condition) failures.Add(message);
    }
}
