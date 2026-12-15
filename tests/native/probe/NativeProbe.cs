#if TOOLS
using BlitzCS.GodotHost;
using Godot;

namespace NativeTests;

/// <summary>Exercises BlitzBasic through Godot's own editor surfaces, then plays the scene.</summary>
[Tool]
public partial class NativeProbe : EditorPlugin
{
    private readonly List<string> failures = [];

    public override void _Ready() => _ = Run();

    private async Task Run()
    {
        try { await Checks(); }
        catch (Exception error) { failures.Add(error.ToString()); }
        GD.Print(failures.Count == 0 ? "Native editor checks passed" : "Native editor checks FAILED\n" + string.Join("\n", failures));
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }

    private SignalAwaiter Frame() => ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private async Task Seconds(double seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    private async Task Checks()
    {
        await Frame();
        var language = BasicScript.Language as BasicScriptLanguage;
        Expect(language != null && language._GetName() == "BlitzBasic", "BlitzBasic is a registered script language");

        var classes = ProjectSettings.GetGlobalClassList().Select(c => (c["class"].AsString(), c["base"].AsString())).ToHashSet();
        Expect(classes.Contains(("BlitzBehaviour", "Node")), "BlitzBehaviour is listed in the Create Node dialog's global classes");

        var spin = ResourceLoader.Load("res://spin.bb");
        Expect(spin is BasicScript, $"res://spin.bb loads as a BasicScript, got {spin?.GetType().Name}");
        // Wait for the editor's own first scan, as the FileSystem dock does.
        var efs = EditorInterface.Singleton.GetResourceFilesystem();
        for (int i = 0; i < 120 && (efs.IsScanning() || efs.GetFilesystemPath("res://").GetFileCount() == 0); i++) await Seconds(0.25);
        string fileType = EditorInterface.Singleton.GetResourceFilesystem().GetFileType("res://spin.bb");
        Expect(fileType == "Script", $"the FileSystem dock types .bb files as Script, got '{fileType}'");

        var broken = ResourceLoader.Load<Script>("res://broken.bb");
        int before = BasicScriptLanguage.ValidationCount;
        EditorInterface.Singleton.EditScript((Script)spin!, 8, 0);
        EditorInterface.Singleton.EditScript(broken, 3, 0);
        var open = EditorInterface.Singleton.GetScriptEditor().GetOpenScripts().Select(s => s.ResourcePath).ToArray();
        Expect(open.Contains("res://spin.bb") && open.Contains("res://broken.bb"), $"the Script workspace opens .bb files, got {string.Join(",", open)}");
        await Seconds(2.5);
        Expect(BasicScriptLanguage.ValidationCount > before, "the Script workspace asked BlitzCS to validate the open file");

        var diagnostics = language!._Validate(broken.SourceCode, "res://broken.bb", true, true, false, false);
        var errors = diagnostics["errors"].AsGodotArray<Godot.Collections.Dictionary>();
        Expect(!diagnostics["valid"].AsBool() && errors.Count == 1 && errors[0]["line"].AsInt32() == 3,
            $"broken.bb reports one error on line 3, got {diagnostics}");
        var good = language._Validate(((BasicScript)spin!)._GetSourceCode(), "res://spin.bb", true, true, false, false);
        Expect(good["valid"].AsBool(), $"spin.bb validates, got {good}");
        Expect(good["functions"].AsStringArray().SequenceEqual(["OnReady:7", "OnProcess:14"]),
            $"the member list shows BASIC functions with lines, got {good["functions"]}");

        var template = language._MakeTemplate("", "New", "Node3D");
        Expect(language._Validate(template.SourceCode, "res://new.bb", false, true, false, false)["valid"].AsBool(),
            "the Blitz behaviour template compiles");

        // Latin-1 and CRLF must survive an editor save unchanged.
        var legacy = ResourceLoader.Load<BasicScript>("res://legacy.bb");
        Expect(ResourceSaver.Save(legacy, "res://legacy_saved.bb") == Error.Ok, "ResourceSaver saves .bb");
        Expect(Godot.FileAccess.GetFileAsBytes("res://legacy.bb").SequenceEqual(Godot.FileAccess.GetFileAsBytes("res://legacy_saved.bb")),
            "an unchanged Latin-1 CRLF file saves byte for byte");

        // The standard play path: what F5 or the Run Current Scene button does.
        DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath("user://native_result.txt"));
        EditorInterface.Singleton.PlayCustomScene("res://Behaviour.tscn");
        for (int i = 0; i < 20 && !EditorInterface.Singleton.IsPlayingScene(); i++) await Seconds(0.25);
        Expect(EditorInterface.Singleton.IsPlayingScene(), "the editor started the scene");
        for (int i = 0; i < 480 && EditorInterface.Singleton.IsPlayingScene(); i++) await Seconds(0.25);
        string result = Godot.FileAccess.FileExists("user://native_result.txt") ? Godot.FileAccess.GetFileAsString("user://native_result.txt") : "no result";
        Expect(result == "Native behaviour checks passed", $"the scene played from the editor passed its checks, got: {result}");
    }

    private void Expect(bool condition, string message)
    {
        if (!condition) failures.Add(message);
    }
}
#endif
