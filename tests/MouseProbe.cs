using BlitzCS.GodotHost;
using Godot;

public partial class MouseProbe : BlitzGame
{
    private int injected;

    public override void _Process(double delta)
    {
        if (Commands.Active is { } session && session.Flips > injected)
        {
            injected++;
            using var motion = new InputEventMouseMotion { Relative = new Vector2(0.25f, -0.25f) };
            if (injected == 2) motion.ScreenRelative = new Vector2(2, -3);
            for (int i = 0; i < (injected == 1 ? 5 : injected == 2 ? 1 : 3); i++)
                _Input(motion);
        }
        base._Process(delta);
    }
}
