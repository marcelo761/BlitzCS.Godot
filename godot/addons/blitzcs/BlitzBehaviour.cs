#nullable enable

using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Godot;

namespace BlitzCS.GodotHost;

/// <summary>Runs BlitzBasic functions as the behaviour of a scene node.</summary>
/// <remarks>Add this node as a child of the node to drive and set <see cref="Source"/> to a
/// <c>.bb</c> file. Top-level statements run once, then <c>OnReady()</c>. <c>OnProcess(delta#)</c>
/// and <c>OnPhysicsProcess(delta#)</c> run every frame when defined. <c>Self()</c> returns the
/// target node. Each node gets its own copy of the program's Globals. BASIC runs on the main
/// thread and cannot call legacy window, rendering or audio commands.</remarks>
[GlobalClass]
public partial class BlitzBehaviour : Node
{
    private static readonly System.Collections.Generic.Dictionary<(string Path, string Text), byte[]> Compiled = [];
    private static readonly long Budget = Stopwatch.Frequency * 5;
    private static System.Threading.Timer? watchdog;
    private static BlitzBehaviour? running;
    private static long runningSince;

    private AssemblyLoadContext? context;
    private CancellationTokenSource? stop;
    private Action? onReady;
    private Action<float>? onProcess;
    private Action<float>? onPhysicsProcess;
    private Node? target;
    private string file = "";

    /// <summary>The BlitzBasic file to run.</summary>
    [Export] public Script? Source { get; set; }

    /// <summary>The node that <c>Self()</c> returns. Defaults to the parent.</summary>
    [Export] public NodePath TargetPath { get; set; } = "..";

    /// <summary>Emitted when BASIC fails to compile or stops with an error.</summary>
    [Signal] public delegate void FailedEventHandler(string message);

    public override void _Ready()
    {
        SetProcess(false);
        SetPhysicsProcess(false);
        if (Engine.IsEditorHint()) return;
        if (Source is not BasicScript script)
        {
            Fail(Source == null ? "Set Source to a BlitzBasic .bb file." : $"{Source.ResourcePath} is not a BlitzBasic file.");
            return;
        }
        target = GetNodeOrNull(TargetPath);
        if (target == null)
        {
            Fail($"Target {TargetPath} was not found.");
            return;
        }
        file = Path.GetFullPath(ProjectSettings.GlobalizePath(script.ResourcePath.Length > 0 ? script.ResourcePath : "res://behaviour.bb"));
        try
        {
            if (!Load(script.Source)) return;
        }
        catch (Exception error)
        {
            Fail(error.Message);
            return;
        }
        if (!Invoke(onReady == null ? null : () => onReady())) return;
        SetProcess(onProcess != null);
        SetPhysicsProcess(onPhysicsProcess != null);
    }

    public override void _Process(double delta) => Invoke(() => onProcess!((float)delta));
    public override void _PhysicsProcess(double delta) => Invoke(() => onPhysicsProcess!((float)delta));

    public override void _ExitTree()
    {
        stop?.Cancel();
        if (target != null) BehaviourCommands.Forget(target);
        onReady = null;
        onProcess = onPhysicsProcess = null;
        context?.Unload();
        context = null;
        stop?.Dispose();
        stop = null;
    }

    private bool Load(string text)
    {
        RedirectConsole();
        if (!Compiled.TryGetValue((file, text), out var bytes))
        {
            bytes = BasicProgram.CompileBehaviour(text, file, BlitzGame.BuildDirectory);
            Compiled[(file, text)] = bytes;
        }
        (context, var program) = BasicProgram.LoadBehaviour(bytes);
        stop = new CancellationTokenSource();
        var run = program.GetType("BlitzProgram", true)!.GetMethod("Run")!.CreateDelegate<Action<CancellationToken>>();
        var functions = program.GetType("BB");
        onReady = Find(functions, "OnReady", false) is { } ready
            ? (Action)Bind(nameof(Ignore), ready) : null;
        onProcess = Find(functions, "OnProcess", true) is { } process
            ? (Action<float>)Bind(nameof(IgnoreDelta), process) : null;
        onPhysicsProcess = Find(functions, "OnPhysicsProcess", true) is { } physics
            ? (Action<float>)Bind(nameof(IgnoreDelta), physics) : null;
        var token = stop.Token;
        return Invoke(() => run(token));
    }

    private static MethodInfo? Find(Type? functions, string name, bool delta)
    {
        // BlitzCS lowercases identifiers, and BASIC names are case-insensitive.
        var method = functions?.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.IgnoreCase);
        if (method == null) return null;
        Type[] expected = delta ? [typeof(float)] : [];
        if (!method.GetParameters().Select(p => p.ParameterType).SequenceEqual(expected))
            throw new InvalidOperationException($"{name} must take {(delta ? "one Float parameter (delta#)" : "no parameters")}.");
        return method;
    }

    // A BASIC Function always returns Int, Float or String. Behaviours ignore the result.
    private static Delegate Bind(string adapter, MethodInfo method) =>
        (Delegate)typeof(BlitzBehaviour).GetMethod(adapter, BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.ReturnType).Invoke(null, [method])!;

    private static Action Ignore<TResult>(MethodInfo method)
    {
        var call = method.CreateDelegate<Func<TResult>>();
        return () => call();
    }

    private static Action<float> IgnoreDelta<TResult>(MethodInfo method)
    {
        var call = method.CreateDelegate<Func<float, TResult>>();
        return delta => call(delta);
    }

    private bool Invoke(Action? call)
    {
        if (call == null) return true;
        BehaviourCommands.Enter(target);
        running = this;
        runningSince = Stopwatch.GetTimestamp();
        watchdog ??= new System.Threading.Timer(_ => Watch(), null, 250, 250);
        try
        {
            call();
            return true;
        }
        catch (Exception error) when (error.GetType().Name == "Finished")
        {
            Stop();
            return false;
        }
        catch (OperationCanceledException) when (stop?.IsCancellationRequested == true)
        {
            Fail("A BASIC loop ran for more than 5 seconds without returning. Behaviour functions must return each frame.");
            return false;
        }
        catch (Exception error)
        {
            var inner = error is TargetInvocationException { InnerException: { } cause } ? cause : error;
            Fail(Describe(inner));
            return false;
        }
        finally
        {
            running = null;
            BehaviourCommands.Leave();
        }
    }

    private static void Watch()
    {
        var current = running;
        if (current != null && Stopwatch.GetTimestamp() - runningSince > Budget) current.stop?.Cancel();
    }

    // #line directives map generated frames to BASIC lines.
    private string Describe(Exception error)
    {
        var frame = new StackTrace(error, true).GetFrames()
            .FirstOrDefault(f => f.GetFileName() is { } name && name.EndsWith(".bb", StringComparison.OrdinalIgnoreCase));
        return frame == null ? error.Message : $"{frame.GetFileName()}({frame.GetFileLineNumber()}): {error.Message}";
    }

    private void Stop()
    {
        SetProcess(false);
        SetPhysicsProcess(false);
    }

    private void Fail(string message)
    {
        Stop();
        GD.PushError($"BlitzBehaviour {GetPath()}: {message}");
        EmitSignal(SignalName.Failed, message);
    }

    // BASIC Print writes to Console. Forward it to Godot's Output panel and debugger.
    private static bool redirected;

    private static void RedirectConsole()
    {
        if (redirected) return;
        redirected = true;
        Console.SetOut(new GodotWriter());
    }

    private sealed class GodotWriter : TextWriter
    {
        private readonly StringBuilder line = new();
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (line)
            {
                if (value == '\n') Flush(line);
                else if (value != '\r') line.Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (value == null) return;
            foreach (char c in value) Write(c);
        }

        private static void Flush(StringBuilder text)
        {
            GD.Print(text.ToString());
            text.Clear();
        }
    }
}
