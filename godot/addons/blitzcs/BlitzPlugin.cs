#if TOOLS
using Godot;

namespace BlitzCS.GodotHost;

[Tool]
public partial class BlitzPlugin : EditorPlugin
{
    private const string Menu = "Import Blitz3D Project…";
    private FileDialog dialog = null!;
    private AcceptDialog message = null!;

    public override void _EnterTree()
    {
        dialog = new FileDialog
        {
            Title = "Choose the main .bb file of a trusted project",
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Filters = ["*.bb,*.BB ; BlitzBasic source"]
        };
        message = new AcceptDialog { Title = "BlitzCS" };
        AddChild(dialog);
        AddChild(message);
        dialog.FileSelected += SelectSource;
        AddToolMenuItem(Menu, Callable.From(() => dialog.PopupCenteredRatio(0.7f)));
        GD.Print("BlitzCS editor plugin ready");
    }

    private void SelectSource(string path)
    {
        try
        {
            BlitzGame.Import(path);
            message.DialogText = $"Ready to run {path}\nPress F5. Only run trusted projects, which may contain embedded C#.";
        }
        catch (Exception error) { message.DialogText = error.Message; GD.PushError(error.Message); }
        message.PopupCentered();
    }

    public override void _ExitTree()
    {
        RemoveToolMenuItem(Menu);
        dialog.FileSelected -= SelectSource;
        dialog.QueueFree();
        message.QueueFree();
    }
}
#endif
