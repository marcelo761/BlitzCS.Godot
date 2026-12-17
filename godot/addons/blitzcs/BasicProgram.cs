#nullable enable

using System.Reflection;
using System.Runtime.Loader;
using Blitz3DCS.Engine;
using Blitz3DCS.Audio;
using Blitz3DCS.Runtime;
using BlitzCS.Compiler;
using BlitzCS.LegacyRuntime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace BlitzCS.GodotHost;

internal static class BasicProgram
{
    private static readonly Type[] ProgramProviders = [typeof(LegacyScene), typeof(LegacyMath), typeof(LegacyStrings),
        typeof(LegacyBanks), typeof(LegacyDiagnostics), typeof(LegacyCompression), typeof(LegacyZip),
        typeof(LegacyErrors), typeof(FSOUND), typeof(LegacyStreams), typeof(LegacySystem), typeof(ConsoleCommands), typeof(Commands)];

    // Behaviours run inside the Godot scene on the main thread. They get pure helpers and
    // commands that address real Godot nodes, never the legacy window, scene graph or audio.
    private static readonly Type[] BehaviourProviders = [typeof(LegacyMath), typeof(LegacyStrings), typeof(BehaviourCommands)];

    private static ExternalFunctionRegistry Registry(AssemblyLoadContext metadata, string directory) =>
        Registry(metadata, directory, ProgramProviders);

    private static ExternalFunctionRegistry Registry(AssemblyLoadContext metadata, string directory, Type[] providers)
    {
        var functions = new Dictionary<string, ExternalFunction>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            // Godot loads the project from bytes to support script reload. Resolve a
            // file-backed copy only for compiler metadata, never for execution.
            var owner = provider;
            if (string.IsNullOrEmpty(provider.Assembly.Location))
            {
                var path = Path.Combine(directory, provider.Assembly.GetName().Name + ".dll");
                var assembly = metadata.LoadFromAssemblyPath(path);
                if (assembly.ManifestModule.ModuleVersionId != provider.Module.ModuleVersionId)
                    throw new InvalidOperationException("Rebuild and reload the Godot project before importing.");
                owner = assembly.GetType(provider.FullName!, true)!;
            }
            foreach (var method in owner.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.IsSpecialName || method.IsGenericMethod) continue;
                if (provider == typeof(LegacyStreams) && (method.Name is "OpenTCPStream" or "CloseTCPStream" or
                    "CreateTCPServer" or "CloseTCPServer" or "CreateUDPStream" or "CloseUDPStream" ||
                    method.GetParameters().Any(p => p.Name == "path"))) continue;
                if (provider == typeof(LegacyZip) && method.Name is ("ZlibWapi_UnzOpen" or "ZlibWapi_UnzClose" or "ZlibWapi_ZipOpen" or "ZlibWapi_ZipClose")) continue;
                if (provider == typeof(LegacyErrors) && method.Name != nameof(LegacyErrors.ErrorLog)) continue;
                if (provider == typeof(LegacySystem) && method.Name is not ("MilliSecs" or "GetEnv" or "SetEnv" or "CommandLine")) continue;
                var name = method.Name;
                if (provider == typeof(FSOUND))
                {
                    if (method.GetParameters().Any(p => p.ParameterType != typeof(int) && p.ParameterType != typeof(float))) continue;
                    name = method.Name switch
                    {
                        "SampleFree" => "FSOUND_Sample_Free",
                        _ => "FSOUND_" + (method.Name.StartsWith("Stream", StringComparison.Ordinal) ? method.Name.Insert(6, "_") : method.Name)
                    };
                    if (method.Name == "SetVolume")
                        functions["FSOUND_SetVolumeAbsolute"] = new ExternalFunction("FSOUND_SetVolumeAbsolute", method);
                }
                functions[name] = new ExternalFunction(name, method);
            }
        }
        return new ExternalFunctionRegistry(functions.Values);
    }

    // Export exactly the callable registry, including optional arguments from CLR metadata.
    internal static void WriteCatalog(string file, string directory)
    {
        var metadata = new AssemblyLoadContext("BlitzCS catalog", isCollectible: true);
        var host = AssemblyLoadContext.GetLoadContext(typeof(Commands).Assembly)!;
        metadata.Resolving += (_, name) => host.LoadFromAssemblyName(name);
        try
        {
            var functions = Registry(metadata, directory).Functions.OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => new
                {
                    name = f.Name,
                    parameters = f.Signature.ParameterTypes.Select(t => t.ToString()),
                    returnType = f.Signature.ReturnType.ToString(),
                    defaults = f.Method.GetParameters().Where(p => p.IsOptional).Select(p => p.DefaultValue ?? ""),
                    provider = f.Method.DeclaringType!.FullName
                });
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
            System.Text.Json.JsonSerializer.Serialize(output, new { functions },
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }
        finally { metadata.Unload(); }
    }

    // Compile only. The editor never invokes the user's code.
    internal static byte[] Compile(string path, string directory, out int sources, out int commands)
    {
        if (!path.EndsWith(".bb", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a BlitzBasic .bb entry point.");
        var metadata = new AssemblyLoadContext("BlitzCS metadata", isCollectible: true);
        var host = AssemblyLoadContext.GetLoadContext(typeof(Commands).Assembly)!;
        metadata.Resolving += (_, name) => host.LoadFromAssemblyName(name);
        try { return Emit(File.ReadAllText(path), path, Registry(metadata, directory), out sources, out commands); }
        finally { metadata.Unload(); }
    }

    /// <summary>Compiles a behaviour's text. <paramref name="path"/> names the file for diagnostics and Include.</summary>
    internal static byte[] CompileBehaviour(string source, string path, string directory)
    {
        var metadata = new AssemblyLoadContext("BlitzCS behaviour metadata", isCollectible: true);
        var host = AssemblyLoadContext.GetLoadContext(typeof(Commands).Assembly)!;
        metadata.Resolving += (_, name) => host.LoadFromAssemblyName(name);
        try { return Emit(source, path, Registry(metadata, directory, BehaviourProviders), out _, out _, lineInfo: true); }
        catch (BasicDiagnosticException error) when (ProgramOnlyCommand(error, metadata, directory) is { } name)
        {
            throw new BasicDiagnosticException(error.SourcePath, error.Line, error.Column,
                $"'{name}' runs only in a whole Blitz3D program, not in a scene behaviour. To run a program, "
                + "right-click its main .bb file in the FileSystem dock and choose Create BlitzCS Scene.");
        }
        finally { metadata.Unload(); }
    }

    // The compiler reports a command it does not know without naming the provider. Name the case
    // where the behaviour calls a legacy command that whole programs have, such as FileSize.
    private static string? ProgramOnlyCommand(BasicDiagnosticException error, AssemblyLoadContext metadata, string directory)
    {
        var match = System.Text.RegularExpressions.Regex.Match(error.Message, @"Unknown BASIC function or external symbol '([^']+)'\.$");
        if (!match.Success) return null;
        string name = match.Groups[1].Value;
        return Registry(metadata, directory).Functions.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
            ? name : null;
    }

    /// <summary>Checks a whole legacy program exactly as Import and Run compile it, without building an assembly.</summary>
    internal static void CheckProgram(string source, string path, string directory)
    {
        var metadata = new AssemblyLoadContext("BlitzCS program check", isCollectible: true);
        var host = AssemblyLoadContext.GetLoadContext(typeof(Commands).Assembly)!;
        metadata.Resolving += (_, name) => host.LoadFromAssemblyName(name);
        try { _ = BasicCompiler.CompileHosted(source, path, Registry(metadata, directory), out _); }
        finally { metadata.Unload(); }
    }

    /// <summary>Parses and type-checks a behaviour without emitting or running it.</summary>
    internal static void CheckBehaviour(string source, string path, string directory)
    {
        var metadata = new AssemblyLoadContext("BlitzCS behaviour check", isCollectible: true);
        var host = AssemblyLoadContext.GetLoadContext(typeof(Commands).Assembly)!;
        metadata.Resolving += (_, name) => host.LoadFromAssemblyName(name);
        try
        {
            var unbound = BasicCompiler.CheckSemantics(source, path, Registry(metadata, directory, BehaviourProviders));
            if (unbound.FirstOrDefault() is { } call)
                throw new BasicDiagnosticException(call.SourcePath, call.Line, call.Column,
                    $"'{call.Name}' is not available in a scene behaviour.");
        }
        finally { metadata.Unload(); }
    }

    private static byte[] Emit(string source, string path, ExternalFunctionRegistry registry, out int sources, out int commands,
        bool lineInfo = false)
    {
        var generated = BasicCompiler.CompileHosted(source, path, registry, out var files);
        sources = files.Count;
        commands = registry.Functions.Count;
        var platform = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("The .NET host did not supply platform assemblies.");
        var references = platform.Split(Path.PathSeparator).Concat(registry.ReferencePaths)
            .Distinct().Select(p => MetadataReference.CreateFromFile(p));
        var tree = CSharpSyntaxTree.ParseText(generated, new CSharpParseOptions(LanguageVersion.CSharp14));
        var program = CSharpCompilation.Create("BlitzGame_" + Guid.NewGuid().ToString("N"), [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        using var output = new MemoryStream();
        // An embedded PDB keeps the #line mapping, so exceptions name BASIC files and lines.
        var result = lineInfo
            ? program.Emit(output, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.Embedded))
            : program.Emit(output);
        if (!result.Success)
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error).Take(20)));
        return output.ToArray();
    }

    // Resolve before .NET probes its default context. In desktop exports the
    // default context can load a second copy of the game host with empty statics.
    private sealed class ProgramContext() : AssemblyLoadContext("BlitzCS game", isCollectible: true)
    {
        protected override Assembly Load(AssemblyName name)
        {
            var assembly = typeof(Commands).Assembly;
            if (AssemblyName.ReferenceMatchesDefinition(name, assembly.GetName())) return assembly;
            return GetLoadContext(assembly)!.LoadFromAssemblyName(name);
        }
    }

    /// <summary>Loads a compiled behaviour into its own collectible context, so each node keeps separate Globals.</summary>
    internal static (AssemblyLoadContext Context, Assembly Program) LoadBehaviour(byte[] bytes)
    {
        var context = new ProgramContext();
        try
        {
            using var input = new MemoryStream(bytes);
            return (context, context.LoadFromStream(input));
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    internal static void Execute(byte[] bytes, CancellationToken token)
    {
        var context = new ProgramContext();
        try
        {
            using var input = new MemoryStream(bytes);
            var entry = context.LoadFromStream(input).GetType("BlitzProgram", true)!.GetMethod("Run")!;
            entry.CreateDelegate<Action<CancellationToken>>()(token);
        }
        finally { context.Unload(); }
    }
}
