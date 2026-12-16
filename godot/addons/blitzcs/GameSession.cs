#nullable enable

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Blitz3DCS.Engine;
using BlitzCS.LegacyRuntime;
using Godot;

namespace BlitzCS.GodotHost;

// One producer, one consumer. A command runs synchronously on the main thread.
// Flip intentionally withholds its reply until the next _Process callback.
internal sealed class GameSession(BlitzGame host, string source, string directory, bool precompiled) : IDisposable
{
    internal readonly BlitzGame Host = host;
    internal readonly string Source = source;
    internal readonly string Root = Path.GetDirectoryName(source)!;
    internal string WorkingDirectory = Path.GetDirectoryName(source)!;
    private readonly CancellationTokenSource stop = new();
    private readonly AutoResetEvent reply = new(false);
    private const int Pending = 0, Parked = 1, Completed = 2;
    private int replyState;
    private readonly AutoResetEvent requestReady = new(false);
    private int pumpWaiting;
    private Thread? worker;
    private Action? request;
    private bool nextFrame;
    private bool resume;
    private ExceptionDispatchInfo? failure;
    internal int LevelCleanupTicks;
    internal int Flips, Sources, Bindings;
    internal int ProfInvokes, ProfTicks, ProfYieldBudget, ProfYieldIdle;
    internal int ProfAnimationUploads, ProfDirtyMeshes, ProfSkinRefreshes, ProfCopyRectCount;
    internal double ProfRenderWorldMs, ProfSyncMeshMs, ProfNodeSyncMs, ProfOrthoMs;
    internal double ProfCopyRectMs, ProfForceDrawMs, ProfReadbackMs, ProfPresentMs, ProfUpdateWorldMs;
    internal double ProfPumpMainMs, ProfWorkerWaitMs;
    internal string? ProfCallName;
    internal long ProfLastFlipTs;
    internal double ProfFlipSumMs;
    internal int ProfFlipWindowCount;
    private long profStallLastTs;
    private int profStallLastFlips;
    private readonly Dictionary<string, (int Count, double Ms)> profStallMethods = [];
    internal readonly Dictionary<string, (int Count, double Ms)> ProfActions = [];
    internal Exception? Error;
    internal volatile bool Done;
    internal CancellationToken Token => stop.Token;

    internal void Start()
    {
        worker = new Thread(Execute) { IsBackground = true, Name = "BlitzCS BASIC" };
        worker.Start();
    }

    private void Execute()
    {
        try
        {
            var bytes = precompiled ? File.ReadAllBytes(Source)
                : BasicProgram.Compile(Source, directory, out Sources, out Bindings);
            stop.Token.ThrowIfCancellationRequested();
            BasicProgram.Execute(bytes, stop.Token);
            if (deferredUpdates.Count > 0) Invoke(FlushDeferredUpdates);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Error = error; }
        finally { Done = true; }
    }

    private const int MaxDeferredUpdates = 256;
    private static readonly Action FlushDeferredUpdates = static () => { };
    private readonly List<Commands.MeshUpdate> deferredUpdates = new(MaxDeferredUpdates);

    // These setters only change mesh state. Apply them in order before a
    // synchronous command can observe that state or submit it to Godot.
    internal void DeferMeshUpdate(Commands.MeshUpdate update)
    {
        stop.Token.ThrowIfCancellationRequested();
        deferredUpdates.Add(update);
        if (deferredUpdates.Count == MaxDeferredUpdates)
            Invoke(FlushDeferredUpdates);
    }

    internal void Invoke(Action action, bool yield = false)
    {
        if (Thread.CurrentThread != worker)
            throw new InvalidOperationException("BASIC commands must run on the game thread.");
        stop.Token.ThrowIfCancellationRequested();
        ProfInvokes++;
        nextFrame = yield;
        failure = null;
        long waitTs = Stopwatch.GetTimestamp();
        bool spin = OperatingSystem.IsWindows() && !yield;
        replyState = spin ? Pending : Parked;
        Volatile.Write(ref request, action);
        if (Volatile.Read(ref pumpWaiting) != 0)
            requestReady.Set();
        if (!spin || ParkForReply()) reply.WaitOne();
        ProfWorkerWaitMs += Stopwatch.GetElapsedTime(waitTs).TotalMilliseconds;
        stop.Token.ThrowIfCancellationRequested();
        failure?.Throw();
    }

    // Only one request can be outstanding. Most setters finish before a
    // Windows kernel wait can wake the worker. Spin only until the first
    // yield, then atomically ask the consumer to signal the event. If it
    // finished first, its release publishes both the result and any error.
    private bool ParkForReply()
    {
        SpinWait spinner = default;
        while (!spinner.NextSpinWillYield)
        {
            if (Volatile.Read(ref replyState) == Completed) return false;
            spinner.SpinOnce();
        }
        return Interlocked.CompareExchange(ref replyState, Parked, Pending) == Pending;
    }

    internal void Pump()
    {
        // Godot releases native references after queued nodes exit the tree.
        // Allow those releases to run before compacting the large object heap.
        if (LevelCleanupTicks == 3) GC.Collect();
        if (LevelCleanupTicks > 0 && --LevelCleanupTicks == 0)
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        ProfTicks++;
        if (resume) { resume = false; reply.Set(); }
        else if (Volatile.Read(ref request) == null)
        {
            // Never start a Windows tick with a timer-quantized idle wait.
            if (Done || OperatingSystem.IsWindows()) return;
            Volatile.Write(ref pumpWaiting, 1);
            if (Volatile.Read(ref request) == null)
                requestReady.WaitOne(1);
            Volatile.Write(ref pumpWaiting, 0);
            if (Volatile.Read(ref request) == null) return;
        }
        // Bound the main thread work even for a game that never calls Flip.
        long start = Stopwatch.GetTimestamp();
        const double pumpBudgetMs = 14.0;
        do
        {
            if (Volatile.Read(ref request) == null)
            {
                if (Done) return;
                long waitStart = Stopwatch.GetTimestamp();
                while (Volatile.Read(ref request) == null)
                {
                    if (Done) return;
                    if (Stopwatch.GetElapsedTime(waitStart).TotalMicroseconds > 150) break;
                    Thread.Yield();
                }

                while (Volatile.Read(ref request) == null)
                {
                    if (Done) return;
                    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (elapsed >= pumpBudgetMs)
                    {
                        ProfYieldIdle++;
                        ProfPumpMainMs += elapsed;
                        return;
                    }
                    if (OperatingSystem.IsWindows())
                    {
                        // A millisecond timeout can last an entire scheduler tick.
                        // Yield to BASIC while it is active, then return to Godot.
                        if (Stopwatch.GetElapsedTime(waitStart).TotalMilliseconds >= 3.5)
                        {
                            ProfYieldIdle++;
                            ProfPumpMainMs += elapsed;
                            return;
                        }
                        Thread.Yield();
                        continue;
                    }
                    int waitMs = Math.Clamp((int)(pumpBudgetMs - elapsed), 1, 4);
                    Volatile.Write(ref pumpWaiting, 1);
                    if (Volatile.Read(ref request) == null)
                        requestReady.WaitOne(waitMs);
                    Volatile.Write(ref pumpWaiting, 0);
                    if (Volatile.Read(ref request) == null && Stopwatch.GetElapsedTime(start).TotalMilliseconds - elapsed >= 3.5)
                    {
                        // BASIC is likely in Delay() or long pure-CPU loop; yield cleanly so Godot stays responsive.
                        ProfYieldIdle++;
                        ProfPumpMainMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        return;
                    }
                }
            }
            var action = Interlocked.Exchange(ref request, null);
            if (action == null) { ProfPumpMainMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds; return; }
            long actTs = Host.ProfileFrames ? Stopwatch.GetTimestamp() : 0;
            try
            {
                // The worker waits for a reply while the main thread drains this list.
                if (deferredUpdates.Count > 0)
                {
                    try
                    {
                        foreach (var update in deferredUpdates) update.Apply();
                    }
                    finally { deferredUpdates.Clear(); }
                }
                action();
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            if (Host.ProfileFrames)
            {
                double actMs = Stopwatch.GetElapsedTime(actTs).TotalMilliseconds;
                string name = action.Method.Name;
                if (name.StartsWith("<Call>", StringComparison.Ordinal) && ProfCallName != null) name = "C" + ProfCallName;
                ProfActions[name] = ProfActions.TryGetValue(name, out var pa) ? (pa.Count + 1, pa.Ms + actMs) : (1, actMs);
                if (profStallMethods.TryGetValue(name, out var prev))
                    profStallMethods[name] = (prev.Count + 1, prev.Ms + actMs);
                else
                    profStallMethods[name] = (1, actMs);

                long nowTs = Stopwatch.GetTimestamp();
                if (profStallLastTs == 0) { profStallLastTs = nowTs; profStallLastFlips = Flips; }
                else if (Stopwatch.GetElapsedTime(profStallLastTs, nowTs).TotalSeconds >= 3.0)
                {
                    if (Flips == profStallLastFlips && profStallMethods.Count > 0)
                    {
                        var top = profStallMethods.OrderByDescending(kv => kv.Value.Ms).Take(5)
                            .Select(kv => $"{kv.Key}:{kv.Value.Count}x/{kv.Value.Ms:F0}ms");
                        GD.Print($"[BLITZ_STALL] flip={Flips} top=[{string.Join(", ", top)}]");
                    }
                    profStallMethods.Clear();
                    profStallLastTs = nowTs;
                    profStallLastFlips = Flips;
                }
            }
            if (nextFrame && failure == null) { resume = true; ProfPumpMainMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds; return; }
            if (Interlocked.Exchange(ref replyState, Completed) == Parked) reply.Set();
        }
        while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < pumpBudgetMs);
        ProfYieldBudget++;
        ProfPumpMainMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    internal void Stop()
    {
        stop.Cancel();
        requestReady.Set();
        reply.Set();
    }

    public void Dispose()
    {
        Stop();
        if (worker != null && !worker.Join(2000))
        {
            GD.PushError("BlitzCS worker did not stop. Restart the game before loading another program.");
            return;
        }
        Commands.Reset();
        LegacyBanks.CloseBanks();
        LegacyScene.Current = new SceneGraph();
        Commands.Active = null;
        reply.Dispose();
        requestReady.Dispose();
        stop.Dispose();
    }
}
