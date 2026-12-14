using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Blitz3DCS.Runtime;
using BlitzCS.LegacyRuntime;
using BlitzCS.NativeInterop;
using Godot;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private const int DesktopWindowToken = -1;
    private const int FallbackAppWindowToken = 1;
    private const int GwlStyle = -16;
    private const int LegacyMemoryStatusLength = 32;

    private static readonly NativeStructLayout MemoryStatusLayout = NativeStructLayout.Sequential(
        [NativeStructField.UInt32, NativeStructField.UInt32, .. Enumerable.Repeat(NativeStructField.UIntPtrSaturating, 6)]);

    private static int _windowStyle = 0x10CF0000; // WS_VISIBLE | WS_OVERLAPPEDWINDOW

    private static int AppWindowToken() => Call(() =>
    {
        if (OperatingSystem.IsWindows() && DisplayServer.GetName() != "headless")
        {
            long native = DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.WindowHandle, Host.GetWindow().GetWindowId());
            if (native != 0) return unchecked((int)native);
        }
        return FallbackAppWindowToken;
    });

    public static string SystemProperty(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (property.Equals("appdir", StringComparison.OrdinalIgnoreCase))
            return Path.TrimEndingDirectorySeparator(Game.Root).Replace('/', '\\') + "\\";
        if (property.Equals("apphwnd", StringComparison.OrdinalIgnoreCase))
            return AppWindowToken().ToString(CultureInfo.InvariantCulture);
        return LegacySystem.SystemProperty(property);
    }

    public static int api_GetDesktopWindow() => DesktopWindowToken;

    public static int api_GetFocus()
    {
        int token = AppWindowToken();
        return Call(() => DisplayServer.GetName() == "headless" || Host.GetWindow().HasFocus() ? token : 0);
    }

    public static int api_GetClientRect(int hwnd, int rectBank)
    {
        if (LegacyBanks.BankSize(rectBank) < 16) return 0;
        Vector2I size;
        if (hwnd == DesktopWindowToken)
        {
            size = Call(() =>
            {
                if (DisplayServer.GetName() == "headless" || DisplayServer.GetScreenCount() <= 0)
                    return new Vector2I(1280, 720);
                int screen = Host.GetWindow().CurrentScreen;
                if (screen < 0 || screen >= DisplayServer.GetScreenCount()) screen = 0;
                var s = DisplayServer.ScreenGetSize(screen);
                return s.X > 0 && s.Y > 0 ? s : new Vector2I(1280, 720);
            });
        }
        else if (hwnd == AppWindowToken())
        {
            size = Call(() =>
            {
                if (width > 0 && height > 0) return new Vector2I(width, height);
                var s = Host.GetWindow().Size;
                return s.X > 0 && s.Y > 0 ? s : new Vector2I(1280, 720);
            });
        }
        else
        {
            return 0;
        }

        LegacyBanks.PokeInt(rectBank, 0, 0);
        LegacyBanks.PokeInt(rectBank, 4, 0);
        LegacyBanks.PokeInt(rectBank, 8, size.X);
        LegacyBanks.PokeInt(rectBank, 12, size.Y);
        return 1;
    }

    public static int api_SetWindowLong(int hwnd, int index, int value)
    {
        if (hwnd != AppWindowToken() || index != GwlStyle) return 0;
        int previous = _windowStyle;
        _windowStyle = value;
        Run(() =>
        {
            if (DisplayServer.GetName() == "headless") return;
            var window = Host.GetWindow();
            // WS_POPUP (0x80000000) is negative as signed Int32 and requests borderless mode.
            window.Borderless = value < 0;
        });
        return previous;
    }

    public static int api_SetWindowPos(int hwnd, int insertAfter, int x, int y, int w, int h, int flags)
    {
        if (hwnd != AppWindowToken()) return 0;
        Run(() =>
        {
            if (DisplayServer.GetName() == "headless") return;
            var window = Host.GetWindow();
            if ((flags & 1) == 0 && w > 0 && h > 0) window.Size = new Vector2I(w, h);
            if ((flags & 2) == 0) window.Position = new Vector2I(x, y);
            if ((flags & 64) != 0) window.Show();
        });
        return 1;
    }

    public static void GlobalMemoryStatus(Span<byte> buffer)
    {
        if (buffer.Length < LegacyMemoryStatusLength)
            throw new ArgumentException("GlobalMemoryStatus requires at least 32 bytes.", nameof(buffer));

        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            ulong ram = 0, free = 0, swap = 0, swapFree = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong kb))
                    continue;
                switch (parts[0])
                {
                    case "MemTotal:": ram = kb * 1024; break;
                    case "MemAvailable:": free = kb * 1024; break;
                    case "MemFree:" when free == 0: free = kb * 1024; break;
                    case "SwapTotal:": swap = kb * 1024; break;
                    case "SwapFree:": swapFree = kb * 1024; break;
                }
            }
            ulong load = ram > 0 ? 100 - Math.Min(free, ram) * 100 / ram : 0;
            ulong[] values = [LegacyMemoryStatusLength, load, ram, free, ram + swap, free + swapFree, ram + swap, free + swapFree];
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(buffer[(4 * i)..], (uint)Math.Min(values[i], uint.MaxValue));
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            MemoryStatusLayout.Invoke(buffer, NativeStructDirection.InOut, pointer =>
            {
                NativeWin32.GlobalMemoryStatus(pointer);
                return 0;
            });
            BinaryPrimitives.WriteInt32LittleEndian(buffer, LegacyMemoryStatusLength);
            return;
        }

        var gcInfo = GC.GetGCMemoryInfo();
        ulong total = (ulong)Math.Max(gcInfo.TotalAvailableMemoryBytes, 64L * 1024 * 1024);
        ulong used = (ulong)Math.Max(gcInfo.MemoryLoadBytes, 0);
        ulong avail = total > used ? total - used : 0;
        ulong pct = total > 0 ? used * 100 / total : 0;
        ulong[] fallback = [LegacyMemoryStatusLength, pct, total, avail, total, avail, total, avail];
        for (int i = 0; i < fallback.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(buffer[(4 * i)..], (uint)Math.Min(fallback[i], uint.MaxValue));
    }

    public static int ExecFile(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Length == 0) return 0;
        if (OperatingSystem.IsWindows()) return LegacySystem.ExecFile(command);
        return Call(() =>
        {
            if (DisplayServer.GetName() == "headless") return 0;
            return OS.ShellOpen(command) == Error.Ok ? 1 : 0;
        });
    }

    public static int api_GetModuleFileName(int module, int fileNameBank, int size)
    {
        if (OperatingSystem.IsWindows()) return LegacySystem.api_GetModuleFileName(module, fileNameBank, size);
        if (size <= 0) return 0;
        int bankSize = LegacyBanks.BankSize(fileNameBank);
        int capacity = Math.Min(size, bankSize);
        if (capacity <= 0) return 0;
        string path = Game.Source;
        byte[] encoded = Encoding.Latin1.GetBytes(path);
        int copied = Math.Min(encoded.Length, capacity - 1);
        for (int i = 0; i < copied; i++) LegacyBanks.PokeByte(fileNameBank, i, encoded[i]);
        LegacyBanks.PokeByte(fileNameBank, copied, 0);
        return copied;
    }

    private static class NativeWin32
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        public static extern void GlobalMemoryStatus(nint buffer);
    }
}
