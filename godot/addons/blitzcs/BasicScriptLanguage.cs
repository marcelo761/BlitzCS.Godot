#if TOOLS
#nullable enable

using System.Text.RegularExpressions;
using BlitzCS.Compiler;
using Godot;
using Godot.Collections;

namespace BlitzCS.GodotHost;

/// <summary>Registers BlitzBasic with Godot's script editor: highlighting, member list,
/// BlitzCS diagnostics, templates and saving <c>.bb</c> files.</summary>
/// <remarks>Godot exposes script instance creation only to GDExtension, so this language edits and
/// validates source. <see cref="BlitzBehaviour"/> runs it in the scene.</remarks>
public partial class BasicScriptLanguage : ScriptLanguageExtension
{
    internal const string LanguageName = "BlitzBasic";
    private static readonly Regex FunctionLine = new(@"^[ \t]*Function[ \t]+([A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly string[] ControlFlow =
        ["If", "Then", "Else", "ElseIf", "EndIf", "Select", "Case", "Default", "For", "To", "Step", "Each", "Next",
         "While", "Wend", "Repeat", "Until", "Forever", "Exit", "Return", "Goto", "Gosub", "End"];

    private static readonly string[] Keywords =
        ["Function", "Include", "Type", "Field", "Local", "Global", "Const", "Dim", "New", "Delete", "First", "Last",
         "Before", "After", "Insert", "Null", "True", "False", "Pi", "And", "Or", "Xor", "Not", "Mod", "Shl", "Shr", "Sar",
         "Int", "Float", "Str", "Handle", "Object", "Data", "Read", "Restore", "Print"];

    /// <summary>Counts editor validation requests. Tests use it to prove the native editor called BlitzCS.</summary>
    internal static int ValidationCount;

    public override string _GetName() => LanguageName;
    public override string _GetType() => nameof(BasicScript);
    public override string _GetExtension() => "bb";
#if !GODOT4_8_OR_GREATER
    public override string[] _GetRecognizedExtensions() => ["bb"];
#endif
    public override void _Init() { }
    public override void _Finish() { }

    public override string[] _GetReservedWords() =>
        [.. ControlFlow, .. Keywords, .. ControlFlow.Select(w => w.ToLowerInvariant()), .. Keywords.Select(w => w.ToLowerInvariant())];
    public override bool _IsControlFlowKeyword(string keyword) =>
        ControlFlow.Contains(keyword, StringComparer.OrdinalIgnoreCase);
    public override string[] _GetCommentDelimiters() => [";"];
    public override string[] _GetDocCommentDelimiters() => [];
    public override string[] _GetStringDelimiters() => ["\" \""];

    public override bool _IsUsingTemplates() => true;
    public override Array<Dictionary> _GetBuiltInTemplates(StringName obj) =>
    [
        new Dictionary
        {
            ["inherit"] = "Node",
            ["name"] = "Blitz behaviour",
            ["description"] = "Functions called by a BlitzBehaviour node.",
            ["content"] = BehaviourTemplate,
            ["id"] = 0,
            ["origin"] = 0,
        },
    ];

    internal const string BehaviourTemplate =
        "; Add a BlitzBehaviour node as a child of a Node3D and set its Source to this file.\n" +
        "; Self() is the parent node. Blitz3D entity commands move and rotate it.\n\n" +
        "Function OnReady()\nEnd Function\n\n" +
        "Function OnProcess(delta#)\n\tTurnEntity Self(), 0, 90 * delta, 0\nEnd Function\n";

    public override Script _MakeTemplate(string template, string className, string baseClassName)
    {
        var script = new BasicScript();
        script._SetSourceCode(template.Length > 0 ? template : BehaviourTemplate);
        return script;
    }

    public override Dictionary _Validate(string script, string path, bool validateFunctions, bool validateErrors,
        bool validateWarnings, bool validateSafeLines)
    {
        Interlocked.Increment(ref ValidationCount);
        var errors = new Array<Dictionary>();
        string file = Path.GetFullPath(ProjectSettings.GlobalizePath(path.Length > 0 ? path : "res://untitled.bb"));
        if (validateErrors)
        {
            try
            {
                switch (CheckFor(script, file, out var main))
                {
                    case Check.Program: BasicProgram.CheckProgram(script, file, BlitzGame.BuildDirectory); break;
                    case Check.Include: CheckInclude(script, file, main!); break;
                    case Check.Syntax: BasicCompiler.ValidateSyntax(script, file); break;
                    default: BasicProgram.CheckBehaviour(script, file, BlitzGame.BuildDirectory); break;
                }
            }
            catch (BasicDiagnosticException error)
            {
                bool here = SamePath(Path.GetFullPath(error.SourcePath), file);
                errors.Add(new Dictionary
                {
                    ["path"] = path,
                    ["line"] = here ? error.Line : 1,
                    ["column"] = here ? error.Column : 1,
                    ["message"] = here ? Message(error) : $"{error.SourcePath}({error.Line},{error.Column}): {Message(error)}",
                });
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                errors.Add(new Dictionary { ["path"] = path, ["line"] = 1, ["column"] = 1, ["message"] = error.Message });
            }
        }
        var functions = validateFunctions
            ? FunctionLine.Matches(script).Select(m => $"{m.Groups[1].Value}:{Line(script, m.Index)}").ToArray()
            : [];
        return new Dictionary
        {
            ["valid"] = errors.Count == 0,
            ["errors"] = errors,
            ["functions"] = functions,
            ["warnings"] = new Array<Dictionary>(),
            ["safe_lines"] = new Array<int>(),
        };
    }

    internal enum Check { Behaviour, Program, Include, Syntax }

    private static readonly Regex BehaviourEntry = new(@"^[ \t]*Function[ \t]+On(?:Ready|Process)\b",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex IncludeLine = new(@"^[ \t]*Include[ \t]+""([^""]+)""",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>Chooses what a .bb file is checked as. The imported project's main file is a whole
    /// Blitz3D program with the full legacy command set, and so is a file the main file includes,
    /// checked in place inside it. Other files in the main file's folder are separate tools, so only
    /// their syntax is checked. Anything else, and any file with OnReady or OnProcess, is a scene behaviour.</summary>
    internal static Check CheckFor(string script, string file, out string? main)
    {
        main = null;
        string selected = BlitzGame.Selected();
        if (selected.Length == 0) return Check.Behaviour;
        main = BlitzGame.Resolve(selected);
        if (SamePath(file, main)) return Check.Program;
        if (BehaviourEntry.IsMatch(script)) return Check.Behaviour;
        if (File.Exists(main) && FindInclude(File.ReadAllText(main), main, file) != null) return Check.Include;
        string folder = Path.GetDirectoryName(main) + Path.DirectorySeparatorChar;
        return file.StartsWith(folder, PathComparison) ? Check.Syntax : Check.Behaviour;
    }

    private static Match? FindInclude(string mainText, string main, string file)
    {
        string folder = Path.GetDirectoryName(main)!;
        return IncludeLine.Matches(mainText).FirstOrDefault(m =>
            SamePath(Path.GetFullPath(Path.Combine(folder, m.Groups[1].Value)), file));
    }

    /// <summary>Checks an Include file inside its program: the main file from disk, with the editor's
    /// text in place of the Include line. Diagnostics are mapped back to the file they belong to.</summary>
    private static void CheckInclude(string script, string file, string main)
    {
        string mainText = File.ReadAllText(main);
        var include = FindInclude(mainText, main, file)!;
        int start = include.Index;
        int end = mainText.IndexOf('\n', start);
        end = end < 0 ? mainText.Length : end + 1;
        string body = script.EndsWith('\n') ? script : script + "\n";
        int includeLine = Line(mainText, start), bodyLines = body.Count(c => c == '\n');
        try
        {
            BasicProgram.CheckProgram(mainText[..start] + body + mainText[end..], main, BlitzGame.BuildDirectory);
        }
        catch (BasicDiagnosticException error) when (SamePath(Path.GetFullPath(error.SourcePath), main))
        {
            string message = Message(error);
            if (error.Line < includeLine) throw;
            if (error.Line < includeLine + bodyLines)
                throw new BasicDiagnosticException(file, error.Line - includeLine + 1, error.Column, message);
            throw new BasicDiagnosticException(main, error.Line - bodyLines + 1, error.Column, message);
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool SamePath(string a, string b) => string.Equals(a, b, PathComparison);

    private static string Message(BasicDiagnosticException error)
    {
        // The exception text starts with "path(line,column): ".
        string prefix = $"{error.SourcePath}({error.Line},{error.Column}): ";
        return error.Message.StartsWith(prefix, StringComparison.Ordinal) ? error.Message[prefix.Length..] : error.Message;
    }

    private static int Line(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    public override int _FindFunction(string function, string code)
    {
        foreach (Match match in FunctionLine.Matches(code))
            if (match.Groups[1].Value.Equals(function, StringComparison.OrdinalIgnoreCase))
                return Line(code, match.Index);
        return -1;
    }

    public override string _MakeFunction(string className, string functionName, string[] functionArgs) =>
        $"Function {functionName}({string.Join(", ", functionArgs.Select(a => a.Split(':')[0]))})\nEnd Function\n";

    public override string _ValidatePath(string path) => "";
    public override bool _SupportsBuiltinMode() => false;
    public override bool _SupportsDocumentation() => false;
    public override bool _CanInheritFromFile() => false;
    public override bool _CanMakeFunction() => false;
    public override Error _OpenInExternalEditor(Script script, int line, int column) => Error.Unavailable;
    public override bool _OverridesExternalEditor() => false;
    public override ScriptNameCasing _PreferredFileNameCasing() => ScriptNameCasing.PascalCase;
    public override Dictionary _CompleteCode(string code, string path, GodotObject owner) => new()
    {
        ["result"] = (int)Error.Unavailable, ["force"] = false, ["call_hint"] = "", ["options"] = new Array<Dictionary>(),
    };
    public override Dictionary _LookupCode(string code, string symbol, string path, GodotObject owner) =>
        new() { ["result"] = (int)Error.Unavailable };
    public override string _AutoIndentCode(string code, int fromLine, int toLine) => code;
    public override void _AddGlobalConstant(StringName name, Variant value) { }
    public override void _AddNamedGlobalConstant(StringName name, Variant value) { }
    public override void _RemoveNamedGlobalConstant(StringName name) { }
    public override void _ThreadEnter() { }
    public override void _ThreadExit() { }
    public override string _DebugGetError() => "";
    public override int _DebugGetStackLevelCount() => 0;
    public override int _DebugGetStackLevelLine(int level) => 0;
    public override string _DebugGetStackLevelFunction(int level) => "";
    public override string _DebugGetStackLevelSource(int level) => "";
    public override Dictionary _DebugGetStackLevelLocals(int level, int maxSubitems, int maxDepth) => [];
    public override Dictionary _DebugGetStackLevelMembers(int level, int maxSubitems, int maxDepth) => [];
    public override Dictionary _DebugGetGlobals(int maxSubitems, int maxDepth) => [];
    public override string _DebugParseStackLevelExpression(int level, string expression, int maxSubitems, int maxDepth) => "";
    public override Array<Dictionary> _DebugGetCurrentStackInfo() => [];
    public override void _ReloadAllScripts() { }
    public override void _ReloadScripts(Godot.Collections.Array scripts, bool softReload) { }
    public override void _ReloadToolScript(Script script, bool softReload) { }
    public override Array<Dictionary> _GetPublicFunctions() => [];
    public override Dictionary _GetPublicConstants() => [];
    public override Array<Dictionary> _GetPublicAnnotations() => [];
    public override void _ProfilingStart() { }
    public override void _ProfilingStop() { }
    public override void _ProfilingSetSaveNativeCalls(bool enable) { }
    public override void _Frame() { }
    public override bool _HandlesGlobalClassType(string type) => false;
    public override Dictionary _GetGlobalClassName(string path) => [];
}
#endif
