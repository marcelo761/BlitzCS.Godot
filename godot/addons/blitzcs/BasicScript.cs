#nullable enable

using System.Text;
using Godot;
using Godot.Collections;

namespace BlitzCS.GodotHost;

/// <summary>A BlitzBasic source file as a Godot <see cref="Script"/> resource.</summary>
/// <remarks>The editor opens it in the Script workspace through <c>BasicScriptLanguage</c>. Godot can
/// only create script instances through GDExtension, so a node runs this source through
/// <see cref="BlitzBehaviour"/> instead of its own Script slot.</remarks>
public partial class BasicScript : ScriptExtension
{
    private const string LanguageMeta = "_blitzcs_basic_language";
    private static ScriptLanguage? language;
    private string source = "";
    private Encoding encoding = new UTF8Encoding(false);
    private bool byteOrderMark;
    private string newline = "\n";

    /// <summary>The editor language. Kept on the main loop so it survives a C# assembly reload.</summary>
    internal static ScriptLanguage? Language
    {
        get
        {
            if (language != null && IsInstanceValid(language)) return language;
            var loop = Engine.GetMainLoop();
            language = loop != null && loop.HasMeta(LanguageMeta) ? loop.GetMeta(LanguageMeta).As<ScriptLanguage>() : null;
            return language;
        }
        set
        {
            language = value;
            var loop = Engine.GetMainLoop();
            if (loop == null) return;
            if (value != null) loop.SetMeta(LanguageMeta, value);
            else if (loop.HasMeta(LanguageMeta)) loop.RemoveMeta(LanguageMeta);
        }
    }

    internal string Source => source;

    /// <summary>Decodes strict UTF-8, otherwise Latin-1, so legacy files survive an unchanged save byte for byte.</summary>
    internal void Decode(byte[] bytes)
    {
        ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
        byteOrderMark = bytes.AsSpan().StartsWith(bom);
        var body = byteOrderMark ? bytes[3..] : bytes;
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(body);
            encoding = new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(body);
            encoding = Encoding.Latin1;
        }
        newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        source = text.ReplaceLineEndings("\n");
    }

    internal byte[] Encode()
    {
        byte[] body = encoding.GetBytes(source.ReplaceLineEndings(newline));
        return byteOrderMark ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    public override bool _HasSourceCode() => true;
    public override string _GetSourceCode() => source;
    public override void _SetSourceCode(string code) => source = code.ReplaceLineEndings("\n");
    public override Error _Reload(bool keepState) => Error.Ok;
    public override bool _EditorCanReloadFromFile() => true;
    public override ScriptLanguage? _GetLanguage() => Language;

    // No native instance: see the class remarks.
    public override bool _CanInstantiate() => false;
    public override bool _IsTool() => false;
    public override bool _IsValid() => true;
    public override bool _IsAbstract() => false;
    public override bool _IsPlaceholderFallbackEnabled() => false;
    public override Script? _GetBaseScript() => null;
    public override StringName _GetGlobalName() => "";
    public override bool _InheritsScript(Script script) => script == this;
    public override StringName _GetInstanceBaseType() => "Node";
    public override StringName _GetDocClassName() => "";
    public override Array<Dictionary> _GetDocumentation() => [];
    public override string _GetClassIconPath() => "";
    public override bool _HasMethod(StringName method) => false;
    public override bool _HasStaticMethod(StringName method) => false;
    public override Variant _GetScriptMethodArgumentCount(StringName method) => default;
    public override Dictionary _GetMethodInfo(StringName method) => [];
    public override bool _HasScriptSignal(StringName signal) => false;
    public override Array<Dictionary> _GetScriptSignalList() => [];
    public override bool _HasPropertyDefaultValue(StringName property) => false;
    public override Variant _GetPropertyDefaultValue(StringName property) => default;
    public override void _UpdateExports() { }
    public override Array<Dictionary> _GetScriptMethodList() => [];
    public override Array<Dictionary> _GetScriptPropertyList() => [];
    public override int _GetMemberLine(StringName member) => -1;
    public override Dictionary _GetConstants() => [];
    public override Array<StringName> _GetMembers() => [];
    public override Variant _GetRpcConfig() => new Dictionary();
}
