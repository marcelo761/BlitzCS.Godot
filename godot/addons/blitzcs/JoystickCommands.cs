#nullable enable

using BlitzCS.LegacyRuntime;
using Godot;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private static readonly List<(int Id, JoystickState State)> Pads = [];

    internal static void ConnectPads()
    {
        Input.JoyConnectionChanged += PadConnection;
        foreach (int id in Input.GetConnectedJoypads()) PadConnection(id, true);
    }

    internal static void DisconnectPads()
    {
        Input.JoyConnectionChanged -= PadConnection;
        lock (_inLock) Pads.Clear();
    }

    private static void PadConnection(long device, bool connected)
    {
        int id = (int)device;
        lock (_inLock)
        {
            Pads.RemoveAll(pair => pair.Id == id);
            if (!connected) return;
            var pad = new JoystickState(Input.IsJoyKnown(id));
            for (int i = 0; i < (int)JoyButton.Max; i++)
                pad.Button(i, Input.IsJoyButtonPressed(id, (JoyButton)i), initial: true);
            for (int i = 0; i < (int)JoyAxis.Max; i++)
                pad.SetAxis(i, Input.GetJoyAxis(id, (JoyAxis)i));
            UpdateHat(pad);
            Pads.Add((id, pad));
        }
    }

    private static void UpdateHat(JoystickState pad) => pad.SetHat(
        pad.Down((int)JoyButton.DpadUp + 1) | pad.Down((int)JoyButton.DpadRight + 1) << 1 |
        pad.Down((int)JoyButton.DpadDown + 1) << 2 | pad.Down((int)JoyButton.DpadLeft + 1) << 3);

    private static void PadEvent(InputEvent e)
    {
        lock (_inLock)
        {
            foreach (var (id, pad) in Pads)
            {
                if (id != e.Device) continue;
                if (e is InputEventJoypadButton button)
                {
                    pad.Button((int)button.ButtonIndex, button.Pressed);
                    UpdateHat(pad);
                }
                else if (e is InputEventJoypadMotion motion) pad.SetAxis((int)motion.Axis, motion.AxisValue);
                return;
            }
        }
    }

    private static JoystickState? Pad(int port) => (uint)port < Pads.Count ? Pads[port].State : null;
    public static int WaitJoy(int port = 0)
    {
        while (JoyType(port) != 0)
        {
            int button = GetJoy(port);
            if (button != 0) return button;
            YieldFrame();
        }
        return 0;
    }

    public static void FlushJoy()
    {
        lock (_inLock) foreach (var pair in Pads) pair.State.Flush();
    }

    public static int JoyType(int port = 0) { lock (_inLock) return Pad(port)?.Type ?? 0; }
    public static int JoyDown(int button, int port = 0) { lock (_inLock) return Pad(port)?.Down(button) ?? 0; }
    public static int JoyHit(int button, int port = 0) { lock (_inLock) return Pad(port)?.Hit(button) ?? 0; }
    public static int GetJoy(int port = 0) { lock (_inLock) return Pad(port)?.Get() ?? 0; }
    public static int JoyWait(int port = 0) => WaitJoy(port);
    public static int JoyHat(int port = 0) { lock (_inLock) return Pad(port)?.Hat ?? 0; }
    private static float PadAxis(int port, int index) { lock (_inLock) return Pad(port)?.Axis(index) ?? 0; }
    public static float JoyX(int port = 0) => PadAxis(port, 0);
    public static float JoyY(int port = 0) => PadAxis(port, 1);
    public static float JoyZ(int port = 0) => PadAxis(port, 2);
    public static float JoyU(int port = 0) => PadAxis(port, 4);
    public static float JoyV(int port = 0) => PadAxis(port, 5);
    public static float JoyPitch(int port = 0) => PadAxis(port, 3) * 180;
    public static float JoyYaw(int port = 0) => PadAxis(port, 2) * 180;
    public static float JoyRoll(int port = 0) => PadAxis(port, 3) * 180;
    public static int JoyXDir(int port = 0) => JoystickState.Direction(JoyX(port));
    public static int JoyYDir(int port = 0) => JoystickState.Direction(JoyY(port));
    public static int JoyZDir(int port = 0) => JoystickState.Direction(JoyZ(port));
    public static int JoyUDir(int port = 0) => JoystickState.Direction(JoyU(port));
    public static int JoyVDir(int port = 0) => JoystickState.Direction(JoyV(port));
}
