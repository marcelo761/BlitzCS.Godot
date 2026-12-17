#if TOOLS
#nullable enable
using Godot;

namespace BlitzCS.GodotHost;

[Tool]
public partial class BlitzPlugin : EditorPlugin
{
    private const string Menu = "Import Blitz3D Project…";
    private const string RunMenu = "Run Blitz3D Project";
    private const string BakeMenu = "Bake Blitz3D Project for Export…";
    private const string Scene = "res://addons/blitzcs/BlitzGame.tscn";
    private FileDialog output = null!;
    private FileDialog dialog = null!;
    private AcceptDialog message = null!;
    private BasicScriptLanguage? language;
    private BasicSceneMenu? sceneMenu;
    private B3dSceneImporter? modelImporter;

    public override void _EnterTree()
    {
        // The loader and saver are global classes that Godot registers itself. The language
        // makes .bb files first-class in the Script workspace.
        if (BasicScript.Language == null)
        {
            language = new BasicScriptLanguage();
            var registered = Engine.RegisterScriptLanguage(language);
            if (registered == Error.Ok) BasicScript.Language = language;
            else GD.PushError($"BlitzCS could not register the {BasicScriptLanguage.LanguageName} script language: {registered}");
        }
        dialog = new FileDialog
        {
            Title = "Choose the main .bb file of a trusted project",
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Filters = ["*.bb,*.BB ; BlitzBasic source"]
        };
        output = new FileDialog
        {
            Title = "Choose the export's BlitzData directory",
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenDir
        };
        AddChild(output);
        output.DirSelected += BakeSelected;
        message = new AcceptDialog { Title = "BlitzCS" };
        AddChild(dialog);
        AddChild(message);
        dialog.FileSelected += SelectSource;
        AddToolMenuItem(Menu, Callable.From(() => dialog.PopupCenteredRatio(0.7f)));
        AddToolMenuItem(RunMenu, Callable.From(() => EditorInterface.Singleton.PlayCustomScene(Scene)));
        AddToolMenuItem(BakeMenu, Callable.From(ChooseExportFolder));
        sceneMenu = new BasicSceneMenu();
        AddContextMenuPlugin(EditorContextMenuPlugin.ContextMenuSlot.Filesystem, sceneMenu);
        modelImporter = new B3dSceneImporter();
        AddImportPlugin(modelImporter);
        GD.Print("BlitzCS editor plugin ready");
    }

    private void SelectSource(string path)
    {
        try
        {
            BlitzGame.Import(path);
            message.DialogText = $"Imported {path}\nRun it using Project → Tools → {RunMenu}. Only run trusted projects, which may contain embedded C#.";
        }
        catch (Exception error) { message.DialogText = error.Message; GD.PushError(error.Message); }
        message.PopupCentered();
    }

    private void ChooseExportFolder()
    {
        if (BlitzGame.Selected().Length > 0)
        {
            output.PopupCenteredRatio(0.7f);
            return;
        }
        message.DialogText = "Import a Blitz3D project before baking.";
        message.PopupCentered();
    }

    private void BakeSelected(string directory)
    {
        try
        {
            BlitzGame.Bake(BlitzGame.Resolve(BlitzGame.Selected()), BlitzGame.Resolve(directory));
            message.DialogText = $"Created game.blitz in {directory}. Put this directory beside the exported executable as BlitzData.";
        }
        catch (Exception error) { message.DialogText = error.Message; GD.PushError(error.Message); }
        message.PopupCentered();
    }

    public override void _ExitTree()
    {
        if (sceneMenu is { } menu)
        {
            RemoveContextMenuPlugin(menu);
            menu.Dispose();
            sceneMenu = null;
        }
        if (modelImporter is { } importer)
        {
            RemoveImportPlugin(importer);
            importer.Dispose();
            modelImporter = null;
        }
        RemoveToolMenuItem(Menu);
        RemoveToolMenuItem(RunMenu);
        RemoveToolMenuItem(BakeMenu);
        output.DirSelected -= BakeSelected;
        output.QueueFree();
        dialog.FileSelected -= SelectSource;
        dialog.QueueFree();
        message.QueueFree();
        if (language != null)
        {
            Engine.UnregisterScriptLanguage(language);
            BasicScript.Language = null;
            language.Free();
            language = null;
        }
    }
}
#endif
