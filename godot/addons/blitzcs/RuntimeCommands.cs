using Blitz3DCS.Runtime;
using Blitz3DCS.Audio;
namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private static readonly HashSet<int> Files = [];
    private static readonly HashSet<int> TcpServers = [];
    private static readonly HashSet<int> UdpStreams = [];
    private static readonly HashSet<int> TcpStreams = [];
    private static readonly HashSet<int> Directories = [];
    private static readonly HashSet<int> Timers = [];
    private static readonly HashSet<int> UnzipArchives = [];
    private static readonly HashSet<int> ZipWriters = [];

    private static int Track(int handle, HashSet<int> set)
    {
        if (handle != 0) set.Add(handle);
        return handle;
    }

    public static void ChangeDir(string directory)
    {
        var path = PathFor(directory);
        if (Directory.Exists(path)) Game.WorkingDirectory = Path.GetFullPath(path);
    }

    public static int ReadFile(string path) => Track(LegacyStreams.ReadFile(PathFor(path)), Files);
    public static int OpenFile(string path) => Track(LegacyStreams.OpenFile(PathFor(path)), Files);
    public static int WriteFile(string path) => Track(LegacyStreams.WriteFile(PathFor(path)), Files);
    public static void CloseFile(int file)
    {
        LegacyStreams.CloseFile(file);
        Files.Remove(file);
    }

    public static int CreateUDPStream(int port = 0) => Track(LegacyStreams.CreateUDPStream(port), UdpStreams);
    public static void CloseUDPStream(int stream)
    {
        LegacyStreams.CloseUDPStream(stream);
        UdpStreams.Remove(stream);
    }

    // An accepted socket is owned by its server, which closes it on session reset.
    public static int CreateTCPServer(int port) => Track(LegacyStreams.CreateTCPServer(port), TcpServers);
    public static void CloseTCPServer(int server)
    {
        LegacyStreams.CloseTCPServer(server);
        TcpServers.Remove(server);
    }

    public static int OpenTCPStream(string host, int port, int localPort = 0) =>
        Track(LegacyStreams.OpenTCPStream(host, port, localPort), TcpStreams);
    public static void CloseTCPStream(int stream)
    {
        LegacyStreams.CloseTCPStream(stream);
        TcpStreams.Remove(stream);
    }

    public static int ReadDir(string path) => Track(LegacyStreams.ReadDir(PathFor(path)), Directories);
    public static void CloseDir(int directory)
    {
        LegacyStreams.CloseDir(directory);
        Directories.Remove(directory);
    }

    public static void CreateDir(string path) => LegacyStreams.CreateDir(PathFor(path));
    public static void DeleteDir(string path) => LegacyStreams.DeleteDir(PathFor(path));
    public static void DeleteFile(string path) => LegacyStreams.DeleteFile(PathFor(path));
    public static void CopyFile(string file, string to) => LegacyFiles.CopyFile(PathFor(file), PathFor(to));

    public static int ZlibWapi_UnzOpen(string filePath) => Track(LegacyZip.ZlibWapi_UnzOpen(PathFor(filePath)), UnzipArchives);
    public static int ZlibWapi_UnzClose(int zipHandle)
    {
        UnzipArchives.Remove(zipHandle);
        return LegacyZip.ZlibWapi_UnzClose(zipHandle);
    }
    public static int ZlibWapi_ZipOpen(string fileName, int appendMode) =>
        Track(LegacyZip.ZlibWapi_ZipOpen(PathFor(fileName), appendMode), ZipWriters);
    public static int ZlibWapi_ZipClose(int zipHandle, string globalComment)
    {
        ZipWriters.Remove(zipHandle);
        return LegacyZip.ZlibWapi_ZipClose(zipHandle, globalComment);
    }

    public static int CreateTimer(int hertz) => Track(LegacyTimers.CreateTimer(hertz), Timers);
    public static int WaitTimer(int timer) => LegacyTimers.WaitTimer(timer);
    public static void FreeTimer(int timer)
    {
        LegacyTimers.FreeTimer(timer);
        Timers.Remove(timer);
    }

    // Explicit FSOUND programs use the existing legacy mixer. Standard PlaySound
    // and PlayMusic commands stay on Godot's AudioServer.
    private static bool mixerOpened;
    public static int FSOUND_Init(int rate, int channels, int flags)
    {
        var result = FSOUND.Init(rate, channels, flags);
        mixerOpened |= result != 0;
        return result;
    }
    public static int FSOUND_Close()
    {
        mixerOpened = false;
        return FSOUND.Close();
    }
    public static int FSOUND_Stream_Open(string path, int mode, int offset = 0, int length = 0) =>
        FSOUND.StreamOpen(PathFor(path), mode, offset, length);
    public static int FSOUND_Sample_Load(string path, int mode = 0) => FSOUND.SampleLoad(PathFor(path), mode);
    public static int FSOUND_SampleLoad(string path, int mode = 0) => FSOUND.SampleLoad(PathFor(path), mode);

    private static void ResetRuntime()
    {
        if (mixerOpened) FSOUND_Close();
        foreach (var handle in Files) LegacyStreams.CloseFile(handle);
        foreach (var handle in TcpStreams) LegacyStreams.CloseTCPStream(handle);
        foreach (var handle in Directories) LegacyStreams.CloseDir(handle);
        foreach (var handle in Timers) LegacyTimers.FreeTimer(handle);
        foreach (var handle in UnzipArchives) LegacyZip.ZlibWapi_UnzClose(handle);
        foreach (var handle in ZipWriters) LegacyZip.ZlibWapi_ZipClose(handle, "");
        Files.Clear();
        foreach (var handle in TcpServers) LegacyStreams.CloseTCPServer(handle);
        foreach (var handle in UdpStreams) LegacyStreams.CloseUDPStream(handle);
        LegacyStreams.TCPTimeouts(10000, 0);
        LegacyStreams.UDPTimeouts(0);
        TcpServers.Clear();
        UdpStreams.Clear();
        TcpStreams.Clear();
        Directories.Clear();
        Timers.Clear();
        UnzipArchives.Clear();
        ZipWriters.Clear();
    }
}
