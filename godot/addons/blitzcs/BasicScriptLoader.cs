#nullable enable

using Godot;

namespace BlitzCS.GodotHost;

/// <summary>Loads <c>.bb</c> files as <see cref="BasicScript"/> resources.</summary>
/// <remarks>As a global class, Godot registers this loader at startup in the editor and in a
/// running game, before the main scene resolves its resources. It is a tool class because the
/// editor also registers it again after updating global classes, such as when the addon's first
/// build creates them; without it that instance would be a placeholder that loads nothing.</remarks>
[GlobalClass, Tool]
public partial class BasicScriptLoader : ResourceFormatLoader
{
    public override string[] _GetRecognizedExtensions() => ["bb"];
    public override bool _HandlesType(StringName type) => type == "Script" || type == "Resource";
    public override string _GetResourceType(string path) =>
        path.GetExtension().Equals("bb", StringComparison.OrdinalIgnoreCase) ? "Script" : "";

    public override Variant _Load(string path, string originalPath, bool useSubThreads, int cacheMode)
    {
        byte[] bytes = Godot.FileAccess.GetFileAsBytes(path);
        if (bytes.Length == 0 && Godot.FileAccess.GetOpenError() is var error and not Error.Ok) return (int)error;
        var script = new BasicScript();
        script.Decode(bytes);
        return script;
    }
}
