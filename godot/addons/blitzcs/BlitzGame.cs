#nullable enable

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Blitz3DCS.Engine;
using Godot;

namespace BlitzCS.GodotHost;

/// <summary>Hosts one legacy scene. Godot owns input, frame pacing and presentation.</summary>
public partial class BlitzGame : Node3D
{
    [Export(PropertyHint.File, "*.bb")] public string Source { get; set; } = "";
    [Export] public bool QuitOnEnd { get; set; } = true;
    [Signal] public delegate void FinishedEventHandler(int exitCode);
    private const int MaxBufferedDumps = 160;

    private readonly record struct FrameTelemetryRow(
        int Tick, int Flip, double TimeMs, bool Has3D, int CamId, int Ops, int MulOps, int AddOps,
        int ForceDraws, string Phase, ulong Hash64, float MeanLuma, float CenterLuma, float EdgeLuma,
        float HudLuma, float DarkPct, float BrightPct, float MidGrayPct);

    private GameSession? session;
    private int frameLimit;
    private string? screenshot;
    private bool reported;
    private bool diagnosticsFlushed;
    private bool postDrawConnected;
    internal bool TraceFrames;
    internal bool ProfileFrames;
    internal bool MemDiag;
    private string? dumpPrefix;
    private int dumpStartTick;
    private int dumpEndTick;
    private string? dumpTriggerPath;
    private string? telemetryPath;
    private string currentPhase = "run";
    private string? activeBurstPrefix;
    private int activeBurstRemaining;
    private int presentTick;
    private long startTimestamp;
    private readonly List<FrameTelemetryRow> telemetryRows = [];
    private readonly List<(string Path, Godot.Image Image)> bufferedDumps = [];
    private readonly List<Task> flushTasks = [];

    internal static string? Argument(string prefix) =>
        OS.GetCmdlineUserArgs().FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];

    internal static string Resolve(string source) =>
        Path.GetFullPath(ProjectSettings.GlobalizePath(source));

    internal static string BuildDirectory => Path.GetDirectoryName(typeof(BlitzGame).Assembly.Location)
        is { Length: > 0 } directory ? directory : ProjectSettings.GlobalizePath("res://.godot/mono/temp/bin/Debug");
    internal const string Config = "res://blitzcs.cfg";

    internal static string DefaultSource() => Selected() is { Length: > 0 } source ? source : "res://demo/main.bb";

    internal static string Selected()
    {
        var config = new ConfigFile();
        return config.Load(Config) == Error.Ok ? config.GetValue("game", "source", "").AsString() : "";
    }

    internal static void Import(string source)
    {
        string path = Resolve(source);
        BasicProgram.Compile(path, BuildDirectory, out int files, out int bindings);
        var config = new ConfigFile();
        config.SetValue("game", "source", ProjectSettings.LocalizePath(path));
        var result = config.Save(Config);
        if (result != Error.Ok) throw new IOException($"Cannot save {Config} ({result})");
        GD.Print($"BlitzCS imported {path} ({files} source files, {bindings} commands). Use Run Blitz3D Project in the editor.");
    }

    internal static void Bake(string path, string output)
    {
        var bytes = BasicProgram.Compile(path, BuildDirectory, out _, out _);
        Directory.CreateDirectory(output);
        var file = Path.Combine(output, "game.blitz");
        using var stream = new FileStream(file, FileMode.CreateNew, System.IO.FileAccess.Write);
        stream.Write(bytes);
        GD.Print("BlitzCS compiled ", file);
    }

    public override void _Ready()
    {
        try
        {
            if (OS.HasFeature("editor") && Argument("--blitz-catalog=") is { } catalog)
            {
                BasicProgram.WriteCatalog(Resolve(catalog), BuildDirectory);
                GD.Print("BlitzCS command catalog written.");
                Finish(0);
                return;
            }
            if (Argument("--blitz-import=") is { } import)
            {
                Import(import);
                Finish(0);
                return;
            }
            // Exported builds load only the explicitly staged program beside the executable.
            var compiled = OS.HasFeature("editor") ? Argument("--blitz-program=")
                : Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "BlitzData", "game.blitz");
            var source = Argument("--blitz-main=") ?? (Source.Length > 0 ? Source : DefaultSource());
            var path = Resolve(compiled ?? source);
            if (Argument("--blitz-bake=") is { } bake && OS.HasFeature("editor"))
            {
                Bake(path, Resolve(bake));
                Finish(0);
                return;
            }
            if (Argument("--blitz-limit=") is { } limit && (!int.TryParse(limit, out frameLimit) || frameLimit < 1))
                throw new ArgumentException("--blitz-limit requires a positive number of flips.");
            screenshot = Argument("--blitz-capture=");
            TraceFrames = OS.GetCmdlineUserArgs().Any(x => x == "--blitz-trace");
            ProfileFrames = OS.GetCmdlineUserArgs().Any(x => x == "--blitz-profile");
            MemDiag = OS.GetCmdlineUserArgs().Any(x => x == "--blitz-memdiag");
            telemetryPath = Argument("--blitz-telemetry=");
            dumpTriggerPath = Argument("--blitz-dump-trigger=");
            if (Argument("--blitz-dump-frames=") is { } dumpSpec)
            {
                // Split the numeric suffix so an absolute Windows path can contain a drive letter.
                int end = dumpSpec.LastIndexOf(':');
                int start = end > 0 ? dumpSpec.LastIndexOf(':', end - 1) : -1;
                if (start > 0 && int.TryParse(dumpSpec.AsSpan(start + 1, end - start - 1), out int firstTick)
                    && int.TryParse(dumpSpec.AsSpan(end + 1), out int lastTick)
                    && firstTick > 0 && lastTick >= firstTick)
                {
                    dumpPrefix = dumpSpec[..start];
                    dumpStartTick = firstTick;
                    dumpEndTick = (int)Math.Min(lastTick, (long)firstTick + MaxBufferedDumps - 1);
                }
            }
            if (Commands.Active != null) throw new InvalidOperationException("Only one BlitzGame can run at a time.");
            var game = new GameSession(this, path, BuildDirectory, compiled != null);
            session = game;
            Commands.Active = game;
            Commands.ConnectPads();
            LegacyScene.Current = new SceneGraph();
            startTimestamp = Stopwatch.GetTimestamp();
            if (dumpPrefix != null || dumpTriggerPath != null || telemetryPath != null)
            {
                RenderingServer.FramePostDraw += OnFramePostDraw;
                postDrawConnected = true;
            }
            game.Start();
        }
        catch (Exception error) { GD.PrintErr(error.Message); Finish(1); }
    }

    public override void _Input(InputEvent e)
    {
        if (session != null && !reported) Commands.HandleInput(e);
    }

    public override void _Process(double delta)
    {
        if (session is not { } game || reported) return;
        PollDumpTrigger();
        if (frameLimit > 0 && game.Flips >= frameLimit)
        {
            game.Stop();
            Finish(0);
            return;
        }
        game.Pump();
        if (game.Done)
        {
            if (game.Error is { } error)
                GD.PrintErr(error is BlitzCS.Compiler.BasicDiagnosticException ? error.Message : error.ToString());
            Finish(game.Error == null ? 0 : 1);
        }
    }

    private void PollDumpTrigger()
    {
        if (dumpTriggerPath == null || !File.Exists(dumpTriggerPath)) return;
        try
        {
            string spec = File.ReadAllText(dumpTriggerPath).Trim();
            File.Delete(dumpTriggerPath);
            if (string.IsNullOrEmpty(spec)) return;
            if (spec == "QUIT")
            {
                session?.Stop();
                Finish(0);
                return;
            }
            if (spec.StartsWith("MEMDIAG:", StringComparison.Ordinal))
            {
                Commands.LogMemoryDiagnosticMain(spec["MEMDIAG:".Length..], runGc: MemDiag);
                return;
            }
            // Format: "phaseName" (updates phase only) OR "phaseName:/path/prefix:count"
            int firstColon = spec.IndexOf(':');
            int lastColon = spec.LastIndexOf(':');
            currentPhase = firstColon < 0 ? spec : spec[..firstColon];
            if (firstColon >= 0 && lastColon > firstColon + 1
                && int.TryParse(spec.AsSpan(lastColon + 1), out int count) && count > 0)
            {
                activeBurstPrefix = spec[(firstColon + 1)..lastColon];
                activeBurstRemaining = Math.Min(count, 60);
                if (TraceFrames)
                    GD.Print($"[BLITZ_PHASE] phase={currentPhase} burst={activeBurstPrefix} count={activeBurstRemaining}");
            }
            else if (TraceFrames)
            {
                GD.Print($"[BLITZ_PHASE] phase={currentPhase}");
            }
        }
        catch { }
    }

    private void OnFramePostDraw()
    {
        if (reported || session is not { } game) return;
        if (Commands.InInternalForceDraw) return;
        if (game.Flips <= 0) return;

        presentTick++;
        int flip = game.Flips;
        int forceDraws = Commands.ForceDrawCountSincePresent;
        Commands.ForceDrawCountSincePresent = 0;
        double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;

        bool wantDumpRange = dumpPrefix != null && presentTick >= dumpStartTick && presentTick <= dumpEndTick && bufferedDumps.Count < MaxBufferedDumps;
        bool wantBurst = activeBurstRemaining > 0 && activeBurstPrefix != null && bufferedDumps.Count < MaxBufferedDumps;
        bool wantImage = wantDumpRange || wantBurst || telemetryPath != null;

        ulong hash = 0;
        float meanLuma = 0, centerLuma = 0, edgeLuma = 0, hudLuma = 0, darkPct = 0, brightPct = 0, midGrayPct = 0;

        if (wantImage && DisplayServer.GetName() != "headless")
        {
            var img = GetViewport().GetTexture().GetImage();
            if (img != null && !img.IsEmpty())
            {
                AnalyzeFrameImage(img, out hash, out meanLuma, out centerLuma, out edgeLuma, out hudLuma, out darkPct, out brightPct, out midGrayPct);
                if (wantBurst)
                {
                    string file = $"{activeBurstPrefix}_t{presentTick:D5}_f{flip:D5}.png";
                    bufferedDumps.Add((file, img));
                    activeBurstRemaining--;
                    if (activeBurstRemaining == 0)
                        FlushBufferedDumpsAsync();
                }
                else if (wantDumpRange)
                {
                    string file = $"{dumpPrefix}_t{presentTick:D5}_f{flip:D5}.png";
                    bufferedDumps.Add((file, img));
                    if (presentTick == dumpEndTick)
                        FlushBufferedDumpsAsync();
                }
                else
                {
                    img.Dispose();
                }
            }
            else
            {
                img?.Dispose();
            }
        }

        if (telemetryPath != null)
        {
            telemetryRows.Add(new FrameTelemetryRow(
                presentTick, flip, elapsedMs, Commands.LastPresentedHas3D, Commands.LastPresentedCamId,
                Commands.LastPresentedOpCount, Commands.LastPresentedMulCount, Commands.LastPresentedAddCount,
                forceDraws, currentPhase, hash, meanLuma, centerLuma, edgeLuma, hudLuma, darkPct, brightPct, midGrayPct));
        }

        if (TraceFrames)
        {
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"[BLITZ_POSTDRAW] tick={presentTick} flip={flip} ms={elapsedMs:F1} phase={currentPhase} has3D={Commands.LastPresentedHas3D} cam={Commands.LastPresentedCamId} ops={Commands.LastPresentedOpCount} fdraws={forceDraws} luma={meanLuma:F1} center={centerLuma:F1} edge={edgeLuma:F1} hud={hudLuma:F1} dark={darkPct:F1}% bright={brightPct:F1}% hash={hash:X16}"));
        }
    }

    private static void AnalyzeFrameImage(
        Godot.Image img,
        out ulong hash,
        out float meanLuma,
        out float centerLuma,
        out float edgeLuma,
        out float hudLuma,
        out float darkPct,
        out float brightPct,
        out float midGrayPct)
    {
        int w = img.GetWidth();
        int h = img.GetHeight();
        if (w <= 0 || h <= 0)
        {
            hash = 0; meanLuma = centerLuma = edgeLuma = hudLuma = darkPct = brightPct = midGrayPct = 0;
            return;
        }
        if (img.GetFormat() != Godot.Image.Format.Rgba8) img.Convert(Godot.Image.Format.Rgba8);
        byte[] data = img.GetData();
        int strideX = Math.Max(1, w / 160);
        int strideY = Math.Max(1, h / 90);

        ulong hVal = 14695981039346656037UL;
        double sumLuma = 0, sumCenter = 0, sumEdge = 0, sumHud = 0;
        int total = 0, centerCnt = 0, edgeCnt = 0, hudCnt = 0, darkCnt = 0, brightCnt = 0, midGrayCnt = 0;

        int cx0 = w / 4, cx1 = (w * 3) / 4, cy0 = h / 4, cy1 = (h * 3) / 4;
        int ex0 = w / 7, ex1 = w - ex0, ey0 = h / 7, ey1 = h - ey0;
        int hudMaxX = (w * 3) / 10, hudMinY = (h * 82) / 100;

        for (int y = 0; y < h; y += strideY)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x += strideX)
            {
                int idx = row + x * 4;
                if (idx + 2 >= data.Length) break;
                byte r = data[idx], g = data[idx + 1], b = data[idx + 2];
                hVal = (hVal ^ r) * 1099511628211UL;
                hVal = (hVal ^ g) * 1099511628211UL;
                hVal = (hVal ^ b) * 1099511628211UL;

                float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                sumLuma += luma;
                total++;
                if (luma < 12f) darkCnt++;
                if (luma > 235f) brightCnt++;
                if (Math.Abs(r - 77) <= 4 && Math.Abs(g - 77) <= 4 && Math.Abs(b - 77) <= 4) midGrayCnt++;

                if (x >= cx0 && x < cx1 && y >= cy0 && y < cy1) { sumCenter += luma; centerCnt++; }
                if (x < ex0 || x >= ex1 || y < ey0 || y >= ey1) { sumEdge += luma; edgeCnt++; }
                if (x < hudMaxX && y >= hudMinY) { sumHud += luma; hudCnt++; }
            }
        }

        hash = hVal;
        meanLuma = total > 0 ? (float)(sumLuma / total) : 0f;
        centerLuma = centerCnt > 0 ? (float)(sumCenter / centerCnt) : 0f;
        edgeLuma = edgeCnt > 0 ? (float)(sumEdge / edgeCnt) : 0f;
        hudLuma = hudCnt > 0 ? (float)(sumHud / hudCnt) : 0f;
        darkPct = total > 0 ? (100f * darkCnt / total) : 0f;
        brightPct = total > 0 ? (100f * brightCnt / total) : 0f;
        midGrayPct = total > 0 ? (100f * midGrayCnt / total) : 0f;
    }

    private void FlushBufferedDumpsAsync()
    {
        if (bufferedDumps.Count == 0) return;
        var batch = new List<(string Path, Godot.Image Image)>(bufferedDumps);
        bufferedDumps.Clear();
        flushTasks.Add(Task.Run(() =>
        {
            foreach (var (path, img) in batch)
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    img.SavePng(path);
                }
                catch { }
                finally { img.Dispose(); }
            }
        }));
    }

    private void FlushDiagnosticsSync()
    {
        if (diagnosticsFlushed) return;
        diagnosticsFlushed = true;
        if (postDrawConnected)
        {
            RenderingServer.FramePostDraw -= OnFramePostDraw;
            postDrawConnected = false;
        }
        FlushBufferedDumpsAsync();
        if (flushTasks.Count > 0)
        {
            try { Task.WaitAll(flushTasks.ToArray(), TimeSpan.FromSeconds(15)); }
            catch { }
            flushTasks.Clear();
        }
        if (telemetryPath != null && telemetryRows.Count > 0)
        {
            try
            {
                var dir = Path.GetDirectoryName(telemetryPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder(telemetryRows.Count * 120);
                sb.AppendLine("tick,flip,time_ms,has3d,cam_id,ops,mul_ops,add_ops,force_draws,phase,hash64,mean_luma,center_luma,edge_luma,hud_luma,dark_pct,bright_pct,midgray_pct");
                foreach (var r in telemetryRows)
                {
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                        $"{r.Tick},{r.Flip},{r.TimeMs:F2},{(r.Has3D ? 1 : 0)},{r.CamId},{r.Ops},{r.MulOps},{r.AddOps},{r.ForceDraws},{r.Phase},{r.Hash64:X16},{r.MeanLuma:F2},{r.CenterLuma:F2},{r.EdgeLuma:F2},{r.HudLuma:F2},{r.DarkPct:F2},{r.BrightPct:F2},{r.MidGrayPct:F2}"));
                }
                File.WriteAllText(telemetryPath, sb.ToString());
                GD.Print($"[BLITZ_TELEMETRY] wrote {telemetryRows.Count} frames to {telemetryPath}");
            }
            catch (Exception ex) { GD.PrintErr($"Failed to write telemetry: {ex.Message}"); }
        }
    }

    private void Finish(int status)
    {
        reported = true;
        FlushDiagnosticsSync();
        if (session is { } game)
        {
            GD.Print(game.Sources == 0 ? $"BlitzCS finished ({game.Flips} flips)"
                : $"BlitzCS finished ({game.Flips} flips, {game.Sources} sources, {game.Bindings} commands)");
            if (status == 0 && screenshot != null)
            {
                if (DisplayServer.GetName() != "headless")
                {
                    Commands.InInternalForceDraw = true;
                    try { RenderingServer.ForceDraw(false); }
                    finally { Commands.InInternalForceDraw = false; }
                }
                using var image = GetViewport().GetTexture().GetImage();
                if (image == null || image.SavePng(screenshot) != Error.Ok)
                {
                    GD.PrintErr("Could not capture Godot viewport.");
                    status = 1;
                }
            }
        }
        // A stopped stream remains referenced until the audio mixer has run.
        // Keep the tree ticking while Godot drains its asynchronous playback queue.
        var tree = GetTree();
        bool drain = session != null && Commands.PrepareAudioShutdown();
        EmitSignal(SignalName.Finished, status);
        if (!QuitOnEnd) return;
        if (drain) tree.CreateTimer(0.15, ignoreTimeScale: true).Timeout += () => tree.Quit(status);
        else tree.Quit(status);
    }

    public override void _ExitTree()
    {
        FlushDiagnosticsSync();
        if (session is not { } game) return;
        Commands.DisconnectPads();
        game.Stop();
        game.Dispose();
        session = null;
    }
}
