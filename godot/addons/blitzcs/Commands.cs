#nullable enable

using System.Diagnostics;
using System.Globalization;
using Blitz3DCS.Runtime;
using Godot;
namespace BlitzCS.GodotHost;

public static partial class Commands
{
    internal static GameSession? Active;
    private static GameSession Game => Active ?? throw new InvalidOperationException("No active BlitzGame.");
    private static BlitzGame Host => Game.Host;
    private static void Run(Action action) => Game.Invoke(action);
    private static T Call<T>(Func<T> callback)
    {
        T value = default!;
        if (Game.Host.ProfileFrames) Game.ProfCallName = callback.Method.Name;
        Run(() => value = callback());
        return value;
    }
    private static string PathFor(string path) =>
        LegacyFiles.AssetPath(Path.Combine(Game.WorkingDirectory, path.Replace('\\', Path.DirectorySeparatorChar)));
    private static void YieldFrame() => Game.Invoke(static () => { }, true);

    // Flip's sync argument maps to the window's vsync mode. Switching recreates the
    // swapchain, so wait until a game has asked for the other mode for several flips in
    // a row; loading screens that mix Flip and Flip 0 then do not toggle it every frame.
    // Remember the requested mode: a driver without an immediate present mode falls back
    // to vsync, and asking again would only recreate the swapchain.
    private const int VsyncSwitchFlips = 8;
    private static int _vsyncMismatchFlips;
    private static bool? _vsyncRequested;
    private static DisplayServer.VSyncMode? _vsyncOriginal;
    private static DisplayServer.VSyncMode _vsyncOffMode = DisplayServer.VSyncMode.Disabled;

    private static void ApplyFlipSyncMain(int sync)
    {
        bool want = sync != 0;
        _vsyncRequested ??= DisplayServer.WindowGetVsyncMode() != DisplayServer.VSyncMode.Disabled;
        if (want == _vsyncRequested)
        {
            _vsyncMismatchFlips = 0;
            // Without an immediate present mode the driver falls back to vsync. Mailbox
            // still lets the game run past the refresh rate, without tearing.
            if (!want && _vsyncOffMode == DisplayServer.VSyncMode.Disabled
                && DisplayServer.WindowGetVsyncMode() == DisplayServer.VSyncMode.Enabled)
            {
                _vsyncOffMode = DisplayServer.VSyncMode.Mailbox;
                DisplayServer.WindowSetVsyncMode(_vsyncOffMode);
            }
            return;
        }
        if (++_vsyncMismatchFlips < VsyncSwitchFlips) return;
        _vsyncMismatchFlips = 0;
        _vsyncRequested = want;
        _vsyncOriginal ??= DisplayServer.WindowGetVsyncMode();
        DisplayServer.WindowSetVsyncMode(want ? DisplayServer.VSyncMode.Enabled : _vsyncOffMode);
    }

    public static void Flip(int sync = 1) => Game.Invoke(() =>
    {
        ApplyFlipSyncMain(sync);
        long t0 = Stopwatch.GetTimestamp();
        PresentDraw();
        double presMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _rendered3DThisFrame = false;
        _lastRendered3DCameraId = 0;
        Game.Flips++;
        if (Host.ProfileFrames)
            ProfileRecordFlipMain(presMs);
        if (Host.MemDiag && Game.Flips % 200 == 0)
            LogMemoryDiagnosticMain($"flip{Game.Flips}", runGc: true);
    }, true);

    internal static void LogMemoryDiagnosticMain(string label, bool runGc)
    {
        long rssBefore = ReadProcStatusKib("VmRSS:");
        long anonBefore = ReadProcStatusKib("RssAnon:");
        long gcBefore = GC.GetTotalMemory(false) / (1024 * 1024);
        long gcAfter = gcBefore;
        long rssAfter = rssBefore;
        long anonAfter = anonBefore;
        if (runGc)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            gcAfter = GC.GetTotalMemory(true) / (1024 * 1024);
            rssAfter = ReadProcStatusKib("VmRSS:");
            anonAfter = ReadProcStatusKib("RssAnon:");
        }
        int bufCount, imgCount, pendFree, actFree, transPend, transAct;
        long bufBytes = 0, imageBytes = 0, privatePixels = 0;
        // Include material frames with no BASIC handle without triggering GPU readback.
        var materialFrames = Meshes.Values.SelectMany(m => m.Surfaces.Select(s => s.Material).Append(m.EntityMaterial))
            .Concat(Brushes.Values).SelectMany(m => m.Layers).Where(l => l.Texture != null)
            .SelectMany(l => l.Texture!.Frames).Distinct();
        lock (_drawLock)
        {
            bufCount = _buffers.Count;
            imgCount = _drawImages.Count;
            foreach (var image in _drawImages.Values)
                foreach (var frame in image.Frames) imageBytes += frame.Rgba.Length;
            pendFree = _drawPendingFree.Count;
            actFree = _drawActiveFree.Count;
            transPend = _transientPendingFree.Count;
            transAct = _transientActiveFree.Count;
            foreach (var b in _buffers.Values) bufBytes += b.ResidentBytes;
            foreach (var frame in materialFrames)
                if (!_buffers.ContainsKey(frame.Handle)) privatePixels += frame.ResidentBytes;
        }
        double gdObjs = Performance.GetMonitor(Performance.Monitor.ObjectCount);
        double gdNodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        double gdRes = Performance.GetMonitor(Performance.Monitor.ObjectResourceCount);
        double gdOrphans = Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount);
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"[BLITZ_MEMDIAG] label={label} flip={Game.Flips} has3D={LastPresentedHas3D} rssMiB={rssBefore / 1024.0:F0}->{rssAfter / 1024.0:F0} {(OperatingSystem.IsLinux() ? "anonMiB" : "privateMiB")}={anonBefore / 1024.0:F0}->{anonAfter / 1024.0:F0} gcMiB={gcBefore}->{gcAfter} nodes={Nodes.Count} meshes={Meshes.Count} surfs={DynamicSurfaces.Count} tex={Textures.Count} brushes={Brushes.Count} bufs={bufCount}({bufBytes / (1024 * 1024)}MiB) materialOnlyMiB={privatePixels / (1024 * 1024)} imgs={imgCount} imageMiB={imageBytes / (1024 * 1024)} freeQ={pendFree}/{actFree}/{transPend}/{transAct} players={Players.Count} gdObj={gdObjs:F0} gdNode={gdNodes:F0} gdRes={gdRes:F0} gdOrphan={gdOrphans:F0}"));
    }

    private static void ProfileRecordFlipMain(double presMs)
    {
        var g = Game;
        g.ProfPresentMs += presMs;
        long now = Stopwatch.GetTimestamp();
        if (g.ProfLastFlipTs != 0)
            g.ProfFlipSumMs += Stopwatch.GetElapsedTime(g.ProfLastFlipTs, now).TotalMilliseconds;
        g.ProfLastFlipTs = now;
        g.ProfFlipWindowCount++;
        if (g.ProfFlipWindowCount >= 10)
        {
            int n = g.ProfFlipWindowCount;
            double avgFlip = g.ProfFlipSumMs / n;
            double fps = avgFlip > 0.001 ? 1000.0 / avgFlip : 0.0;
            long rssKib = ReadProcStatusKib("VmRSS:");
            long anonKib = ReadProcStatusKib("RssAnon:");
            long gcMb = GC.GetTotalMemory(false) / (1024 * 1024);
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"[BLITZ_PROF] flip={g.Flips} has3D={LastPresentedHas3D} fps={fps:F1} vsync={DisplayServer.WindowGetVsyncMode()} flipMs={avgFlip:F1} ticks={g.ProfTicks / (double)n:F1} inv={g.ProfInvokes / (double)n:F0} yIdle={g.ProfYieldIdle / (double)n:F1} yBud={g.ProfYieldBudget / (double)n:F1} pumpMs={g.ProfPumpMainMs / n:F1} waitMs={g.ProfWorkerWaitMs / n:F1} rwMs={g.ProfRenderWorldMs / n:F1} (mesh={g.ProfSyncMeshMs / n:F1} sync={g.ProfNodeSyncMs / n:F1} ortho={g.ProfOrthoMs / n:F1} animUploads={g.ProfAnimationUploads / (double)n:F1} dirtyM={g.ProfDirtyMeshes / (double)n:F1}) crMs={g.ProfCopyRectMs / n:F1} (fd={g.ProfForceDrawMs / n:F1} rb={g.ProfReadbackMs / n:F1} n={g.ProfCopyRectCount / (double)n:F1}) uwMs={g.ProfUpdateWorldMs / n:F1} (skin={g.ProfSkinRefreshes / (double)n:F1}) presMs={g.ProfPresentMs / n:F1} rssMiB={rssKib / 1024.0:F0} {(OperatingSystem.IsLinux() ? "anonMiB" : "privateMiB")}={anonKib / 1024.0:F0} gcMiB={gcMb} gc012={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} top=[{string.Join(", ", g.ProfActions.OrderByDescending(k => k.Value.Ms).Take(8).Select(k => $"{k.Key.Replace(">b__", ":").TrimStart('<')}:{k.Value.Count / (double)n:F0}x/{k.Value.Ms / n:F1}"))}]"));
            g.ProfActions.Clear();
            g.ProfFlipSumMs = 0; g.ProfFlipWindowCount = 0;
            g.ProfTicks = 0; g.ProfInvokes = 0; g.ProfYieldIdle = 0; g.ProfYieldBudget = 0;
            g.ProfPumpMainMs = 0; g.ProfWorkerWaitMs = 0; g.ProfRenderWorldMs = 0; g.ProfSyncMeshMs = 0; g.ProfNodeSyncMs = 0; g.ProfOrthoMs = 0;
            g.ProfCopyRectMs = 0; g.ProfForceDrawMs = 0; g.ProfReadbackMs = 0; g.ProfPresentMs = 0; g.ProfUpdateWorldMs = 0;
            g.ProfAnimationUploads = 0; g.ProfDirtyMeshes = 0; g.ProfSkinRefreshes = 0; g.ProfCopyRectCount = 0;
        }
    }

    private static long ReadProcStatusKib(string prefix)
    {
        if (!OperatingSystem.IsLinux())
        {
            using var process = Process.GetCurrentProcess();
            return (prefix == "VmRSS:" ? process.WorkingSet64 : process.PrivateMemorySize64) / 1024;
        }
        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var parts = line.AsSpan(prefix.Length).Trim().ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && long.TryParse(parts[0], out long val)) return val;
                }
            }
        }
        catch { }
        return 0;
    }

    public static void Delay(int milliseconds)
    {
        if (milliseconds > 0 && Game.Token.WaitHandle.WaitOne(milliseconds)) Game.Token.ThrowIfCancellationRequested();
    }

    public static int Windowed3D() => 1;

    public static void AppTitle(string title, string closePrompt = "") => Run(() => Host.GetWindow().Title = title);
    public static int FileType(string file) => LegacyFiles.FileType(PathFor(file));
    public static int FileSize(string file) => LegacyFiles.FileSize(PathFor(file));
    public static string CurrentDir() => Path.TrimEndingDirectorySeparator(Game.WorkingDirectory).Replace('/', '\\') + "\\";
    public static void RuntimeError(string message) => throw new InvalidOperationException(message);

    internal static void Reset()
    {
        // Give the window's vsync mode back to the embedding project.
        if (_vsyncOriginal is { } vsync)
            DisplayServer.WindowSetVsyncMode(vsync);
        _vsyncOriginal = null;
        _vsyncRequested = null;
        _vsyncMismatchFlips = 0;
        _vsyncOffMode = DisplayServer.VSyncMode.Disabled;
        ResetMovies();
        ResetRuntime();
        ResetInput();
        ResetDraw();
        ResetAudio();
        ResetScene();
    }
}
