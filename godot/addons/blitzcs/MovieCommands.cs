#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private sealed class BlitzMovieState : Blitz3DCS.Engine.IMovieFrames
    {
        private readonly string _path;
        private readonly double _ticksPerFrame;
        private Process? _decoder;
        private int _frame = -1;
        private bool _playing;
        public bool Playing => _playing;
        private long _startTicks;
        private long _pausedOffsetTicks;

        public int Width { get; }
        public int Height { get; }
        public int TargetImage { get; set; }
        public bool Looping { get; set; }
        public byte[] RgbaFrame { get; }

        private static Process StartTool(string tool, params string[] args)
        {
            var info = new ProcessStartInfo(tool)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            return Process.Start(info) ?? throw new IOException($"Could not start {tool}.");
        }

        public BlitzMovieState(string fullPath)
        {
            _path = fullPath;
            if (!File.Exists(fullPath)) throw new FileNotFoundException("Movie not found.", fullPath);

            using var probe = StartTool("ffprobe", "-v", "error", "-select_streams", "v:0",
                "-show_entries", "stream=width,height,avg_frame_rate", "-of", "json", fullPath);
            string jsonText = probe.StandardOutput.ReadToEnd();
            probe.WaitForExit();
            if (probe.ExitCode != 0) throw new IOException($"ffprobe failed for {fullPath}.");

            using var doc = JsonDocument.Parse(jsonText);
            var streams = doc.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() == 0) throw new IOException("No video stream found.");
            var track = streams[0];
            Width = track.GetProperty("width").GetInt32();
            Height = track.GetProperty("height").GetInt32();
            var rateParts = (track.GetProperty("avg_frame_rate").GetString() ?? "30/1").Split('/');
            double num = double.Parse(rateParts[0], CultureInfo.InvariantCulture);
            double den = rateParts.Length > 1 ? double.Parse(rateParts[1], CultureInfo.InvariantCulture) : 1.0;
            _ticksPerFrame = num > 0 && den > 0 ? 1e7 * den / num : 1e7 / 30.0;
            if (!double.IsFinite(_ticksPerFrame) || _ticksPerFrame <= 0 || Width is <= 0 or > 8192 || Height is <= 0 or > 8192)
                throw new IOException("Invalid movie dimensions or frame rate.");

            RgbaFrame = new byte[checked(Width * Height * 4)];
        }

        public void Play()
        {
            if (_playing) return;
            _startTicks = NowTicks() - _pausedOffsetTicks;
            _playing = true;
        }

        public void Stop()
        {
            if (!_playing) return;
            _pausedOffsetTicks = NowTicks() - _startTicks;
            _playing = false;
        }

        public bool Update()
        {
            long elapsed = _playing ? Math.Max(0, NowTicks() - _startTicks) : _pausedOffsetTicks;
            int target = (int)(elapsed / _ticksPerFrame);
            if (_frame >= 0 && target <= _frame) return false;
            if (DecodeTo(target)) return true;
            if (Looping && _playing)
            {
                SeekToStart();
                _startTicks = NowTicks();
                _pausedOffsetTicks = 0;
                return DecodeTo(0);
            }
            _playing = false;
            return false;
        }

        private bool DecodeTo(int target)
        {
            _decoder ??= StartTool("ffmpeg", "-nostdin", "-loglevel", "error", "-threads", "2",
                "-i", _path, "-an", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1");
            try
            {
                while (_frame < target)
                {
                    _decoder.StandardOutput.BaseStream.ReadExactly(RgbaFrame);
                    _frame++;
                }
                return true;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
        }

        private void SeekToStart()
        {
            StopDecoder();
            _frame = -1;
        }

        private void StopDecoder()
        {
            if (_decoder == null) return;
            try
            {
                if (!_decoder.HasExited) _decoder.Kill();
                _decoder.WaitForExit(500);
            }
            catch { }
            finally
            {
                _decoder.Dispose();
                _decoder = null;
            }
        }

        private static long NowTicks() => Stopwatch.GetElapsedTime(0, Stopwatch.GetTimestamp()).Ticks;

        public void Dispose() => StopDecoder();
    }

    private static BlitzMovieState? _activeMovie;

    private static readonly Blitz3DCS.Engine.MovieHandles Movies = new(
        (w, h) =>
        {
            int image = CreateImage(w, h);
            if (image != 0) HandleImage(image, 0, 0);
            return image;
        }, FreeImage,
        (image, pixels) =>
        {
            var buffer = _buffers[ImageBuffer(image, 0)];
            pixels.CopyTo(buffer.Rgba, 0);
            buffer.Dirty = true;
        }, (image, x, y) => DrawBlock(image, x, y));

    public static int OpenMovie(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return 0;
        try { return Movies.Open(new BlitzMovieState(PathFor(file))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception or JsonException)
        { return 0; }
    }

    public static int MovieWidth(int movie) => Movies.Width(movie);
    public static int MovieHeight(int movie) => Movies.Height(movie);
    public static int MoviePlaying(int movie) => Movies.Playing(movie);
    public static int DrawMovie(int movie, int x = 0, int y = 0, int width = -1, int height = -1) =>
        Movies.Draw(movie, x, y, width, height);
    public static void CloseMovie(int movie) => Movies.Close(movie);

    public static int BlitzMovie_Open(string file)
    {
        BlitzMovie_Close();
        if (string.IsNullOrWhiteSpace(file)) return 0;
        try
        {
            string fullPath = PathFor(file);
            if (!File.Exists(fullPath)) return 0;
            _activeMovie = new BlitzMovieState(fullPath);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException)
        {
            return 0;
        }
    }

    public static void BlitzMovie_Close()
    {
        _activeMovie?.Dispose();
        _activeMovie = null;
    }

    public static int BlitzMovie_GetWidth() => _activeMovie?.Width ?? 0;
    public static int BlitzMovie_GetHeight() => _activeMovie?.Height ?? 0;

    public static int BlitzMovie_OpenDecodeToImage(string file, int image, int looping = 0)
    {
        if (BlitzMovie_Open(file) == 0) return 0;
        var movie = _activeMovie!;
        if (ImageWidth(image) != movie.Width || ImageHeight(image) != movie.Height)
        {
            BlitzMovie_Close();
            return 0;
        }
        movie.TargetImage = image;
        movie.Looping = looping != 0;
        UpdateMovieTargetImage(image);
        return 1;
    }

    public static int BlitzMovie_Play()
    {
        if (_activeMovie == null) return 0;
        _activeMovie.Play();
        return 1;
    }

    public static int BlitzMovie_Stop()
    {
        if (_activeMovie == null) return 0;
        _activeMovie.Stop();
        return 1;
    }

    internal static void UpdateMovieTargetImage(int image)
    {
        var movie = _activeMovie;
        if (movie == null || movie.TargetImage != image) return;
        if (!movie.Update()) return;
        int bufHandle = ImageBuffer(image, 0);
        if (_buffers.TryGetValue(bufHandle, out var buf) && buf.Width == movie.Width && buf.Height == movie.Height)
        {
            Buffer.BlockCopy(movie.RgbaFrame, 0, buf.Rgba, 0, Math.Min(movie.RgbaFrame.Length, buf.Rgba.Length));
            buf.Dirty = true;
        }
    }

    private static void ResetMovies()
    {
        Movies.Clear();
        BlitzMovie_Close();
    }
}
