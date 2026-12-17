#nullable enable

using Godot;

namespace BlitzCS.GodotHost;

/// <summary>Saves <see cref="BasicScript"/> resources back to <c>.bb</c> text.</summary>
[GlobalClass, Tool]
public partial class BasicScriptSaver : ResourceFormatSaver
{
    public override string[] _GetRecognizedExtensions(Resource resource) => resource is BasicScript ? ["bb"] : [];
    public override bool _Recognize(Resource resource) => resource is BasicScript;

    public override Error _Save(Resource resource, string path, uint flags)
    {
        if (resource is not BasicScript script) return Error.InvalidParameter;
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Write);
        if (file == null) return Godot.FileAccess.GetOpenError();
        file.StoreBuffer(script.Encode());
        return file.GetError();
    }
}
