#if TOOLS
#nullable enable
using Godot;

namespace BlitzCS.GodotHost;

[Tool]
public partial class BasicSceneMenu : EditorContextMenuPlugin
{
#if GODOT4_8_OR_GREATER
    public override void _GetMenuOptions(Godot.Collections.Dictionary<StringName, Variant> data)
    {
        if (data.TryGetValue("selected_files", out var files)
            && files.AsStringArray() is [var path] && path.EndsWith(".bb", StringComparison.OrdinalIgnoreCase))
            AddContextMenuItem("Create BlitzCS Scene",
                Callable.From<Godot.Collections.Dictionary>(_ => CreateScene(path)));
    }
#else
    public override void _PopupMenu(string[] paths)
    {
        if (paths is [var path] && path.EndsWith(".bb", StringComparison.OrdinalIgnoreCase))
            AddContextMenuItem("Create BlitzCS Scene", Callable.From<Godot.Collections.Array>(_ => CreateScene(path)));
    }

#endif

    private static void CreateScene(string source)
    {
        // Keep .bb as an editable script. The wrapper can be edited and instanced like any other scene.
        string stem = source[..^3];
        string destination = stem + ".blitz.tscn";
        for (int suffix = 2; Godot.FileAccess.FileExists(destination) || ResourceLoader.Exists(destination); suffix++)
            destination = $"{stem}.blitz-{suffix}.tscn";

        using var scene = new PackedScene();
        var root = new BlitzGame { Name = "BlitzGame", Source = source };
        Error error;
        try
        {
            error = scene.Pack(root);
            if (error == Error.Ok) error = ResourceSaver.Save(scene, destination);
        }
        finally { root.Free(); }

        if (error != Error.Ok)
        {
            GD.PushError($"BlitzCS could not create {destination}: {error}");
            return;
        }
        EditorInterface.Singleton.GetResourceFilesystem().UpdateFile(destination);
        EditorInterface.Singleton.OpenSceneFromPath(destination);
    }
}
#endif
