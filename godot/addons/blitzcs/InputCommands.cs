using System;
using Godot;

namespace BlitzCS.GodotHost;

public static partial class Commands
{
    private const int InQueueCapacity = 32;
    private const string InCp1252Special = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";

    private static readonly object _inLock = new();
    private static readonly bool[] _inKeysDown = new bool[256];
    private static readonly int[] _inKeyHits = new int[256];
    private static readonly int[] _inKeyQueue = new int[InQueueCapacity];
    private static readonly bool[] _inMouseDown = new bool[6];
    private static readonly int[] _inMouseHits = new int[6];
    private static readonly int[] _inMouseQueue = new int[InQueueCapacity];

    private static int _inKeyRead;
    private static int _inKeyCount;
    private static int _inMouseRead;
    private static int _inMouseCount;

    private static int _inMouseX;
    private static int _inMouseY;
    private static double _inFractionX, _inFractionY;
    private static int _inMouseWheel;
    private static double _inMouseWheelRemainder;
    private static int _inMouseXBaseline;
    private static int _inMouseYBaseline;
    private static int _inMouseZBaseline;
    private static bool _inHasMousePos;
    private static bool _inPointerVisible = true;
    private static bool _inCaptured;
    private static bool _inPendingWarp;
    private static int _inWarpTargetX;
    private static int _inWarpTargetY;

    internal static void HandleInput(InputEvent e)
    {
        if (e is null) return;

        switch (e)
        {
            case InputEventJoypadButton or InputEventJoypadMotion:
                PadEvent(e);
                break;
            case InputEventKey keyEvent:
                if (keyEvent.Echo) return;
                var dik = InMapKeyToDik(keyEvent);
                var translated = keyEvent.Pressed ? InTranslateKey(keyEvent, dik) : 0;
                lock (_inLock)
                {
                    if (InValidKey(dik))
                    {
                        _inKeysDown[dik] = keyEvent.Pressed;
                        if (keyEvent.Pressed)
                        {
                            InIncrementHit(_inKeyHits, dik);
                        }
                    }
                    if (translated != 0)
                    {
                        InEnqueue(_inKeyQueue, _inKeyRead, ref _inKeyCount, translated);
                    }
                }
                break;

            case InputEventMouseMotion motionEvent:
                var captured = Input.MouseMode == Input.MouseModeEnum.Captured;
                lock (_inLock)
                {
                    if (captured || _inCaptured)
                    {
                        // ScreenRelative is independent of viewport stretch.
                        var delta = motionEvent.ScreenRelative == Vector2.Zero
                            ? motionEvent.Relative : motionEvent.ScreenRelative;
                        _inMouseX += InWholePixels(delta.X, ref _inFractionX);
                        _inMouseY += InWholePixels(delta.Y, ref _inFractionY);
                    }
                    else
                    {
                        int mx = (int)MathF.Round(motionEvent.Position.X);
                        int my = (int)MathF.Round(motionEvent.Position.Y);
                        if (_inPendingWarp && Math.Abs(mx - _inWarpTargetX) <= 2 && Math.Abs(my - _inWarpTargetY) <= 2)
                        {
                            _inPendingWarp = false;
                            _inMouseX = mx;
                            _inMouseY = my;
                            _inMouseXBaseline = mx;
                            _inMouseYBaseline = my;
                        }
                        else
                        {
                            _inMouseX = mx;
                            _inMouseY = my;
                        }
                    }
                    _inHasMousePos = true;
                }
                break;

            case InputEventMouseButton buttonEvent:
                switch (buttonEvent.ButtonIndex)
                {
                    case MouseButton.WheelUp:
                    case MouseButton.WheelDown:
                        if (!buttonEvent.Pressed) return;
                        var factor = buttonEvent.Factor > 0f && float.IsFinite(buttonEvent.Factor)
                            ? buttonEvent.Factor
                            : 1f;
                        var sign = buttonEvent.ButtonIndex == MouseButton.WheelUp ? 1.0 : -1.0;
                        lock (_inLock)
                        {
                            var raw = _inMouseWheelRemainder + sign * factor * 120.0;
                            var units = (int)Math.Clamp(raw, int.MinValue, int.MaxValue);
                            _inMouseWheelRemainder = raw - units;
                            _inMouseWheel = unchecked(_inMouseWheel + units);
                        }
                        break;

                    default:
                        var button = InMapMouseButton(buttonEvent.ButtonIndex);
                        if (!InValidButton(button)) return;
                        var buttonCaptured = Input.MouseMode == Input.MouseModeEnum.Captured;
                        lock (_inLock)
                        {
                            if (!buttonCaptured)
                            {
                                _inMouseX = (int)MathF.Round(buttonEvent.Position.X);
                                _inMouseY = (int)MathF.Round(buttonEvent.Position.Y);
                                _inHasMousePos = true;
                            }
                            _inMouseDown[button] = buttonEvent.Pressed;
                            if (buttonEvent.Pressed)
                            {
                                InIncrementHit(_inMouseHits, button);
                                InEnqueue(_inMouseQueue, _inMouseRead, ref _inMouseCount, button);
                            }
                        }
                        break;
                }
                break;
        }
    }

    internal static void ResetInput()
    {
        bool restorePointer;
        lock (_inLock)
        {
            Array.Clear(_inKeysDown);
            Array.Clear(_inKeyHits);
            Array.Clear(_inKeyQueue);
            Array.Clear(_inMouseDown);
            Array.Clear(_inMouseHits);
            Array.Clear(_inMouseQueue);
            _inKeyRead = 0;
            _inKeyCount = 0;
            _inMouseRead = 0;
            _inMouseCount = 0;
            _inMouseX = 0;
            _inMouseY = 0;
            _inFractionX = _inFractionY = 0;
            _inMouseWheel = 0;
            _inMouseWheelRemainder = 0.0;
            _inMouseXBaseline = 0;
            _inMouseYBaseline = 0;
            _inMouseZBaseline = 0;
            _inHasMousePos = false;
            restorePointer = !_inPointerVisible || _inCaptured;
            _inPointerVisible = true;
            _inCaptured = false;
            _inPendingWarp = false;
        }

        if (restorePointer)
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
        }
    }

    public static void ShowPointer()
    {
        bool wasCaptured;
        int rx, ry;
        lock (_inLock)
        {
            if (_inPointerVisible && !_inCaptured) return;
            wasCaptured = _inCaptured;
            _inFractionX = _inFractionY = 0;
            _inPointerVisible = true;
            _inCaptured = false;
            rx = _inMouseX;
            ry = _inMouseY;
        }
        Run(() =>
        {
            Input.MouseMode = Input.MouseModeEnum.Visible;
            if (wasCaptured && DisplayServer.GetName() != "headless")
            {
                var vp = Host?.GetViewport();
                if (vp is not null) vp.WarpMouse(new Vector2(rx, ry));
            }
        });
    }

    public static void HidePointer()
    {
        InEnsureMousePos();
        lock (_inLock)
        {
            if (!_inPointerVisible) return;
            _inPointerVisible = false;
            _inCaptured = true;
            _inPendingWarp = false;
        }
        Run(() =>
        {
            if (DisplayServer.GetName() != "headless")
                Input.MouseMode = Input.MouseModeEnum.Captured;
        });
    }

    public static int KeyDown(int key)
    {
        if (!InValidKey(key)) return 0;
        lock (_inLock)
        {
            return _inKeysDown[key] ? 1 : 0;
        }
    }

    public static int KeyHit(int key)
    {
        if (!InValidKey(key)) return 0;
        lock (_inLock)
        {
            return InReadHits(_inKeyHits, key);
        }
    }

    public static int GetKey()
    {
        lock (_inLock)
        {
            return InDequeue(_inKeyQueue, ref _inKeyRead, ref _inKeyCount);
        }
    }

    public static int WaitKey()
    {
        while (true)
        {
            var key = GetKey();
            if (key != 0) return key;
            YieldFrame();
        }
    }

    public static void FlushKeys()
    {
        lock (_inLock)
        {
            Array.Clear(_inKeyHits);
            _inKeyRead = 0;
            _inKeyCount = 0;
        }
    }

    public static int MouseDown(int button)
    {
        if (!InValidButton(button)) return 0;
        lock (_inLock)
        {
            return _inMouseDown[button] ? 1 : 0;
        }
    }

    public static int MouseHit(int button)
    {
        if (!InValidButton(button)) return 0;
        lock (_inLock)
        {
            return InReadHits(_inMouseHits, button);
        }
    }

    public static int GetMouse()
    {
        lock (_inLock)
        {
            return InDequeue(_inMouseQueue, ref _inMouseRead, ref _inMouseCount);
        }
    }

    public static int WaitMouse()
    {
        while (true)
        {
            var button = GetMouse();
            if (button != 0) return button;
            YieldFrame();
        }
    }

    public static int MouseWait() => WaitMouse();

    public static int MouseX()
    {
        InEnsureMousePos();
        lock (_inLock)
        {
            return _inMouseX;
        }
    }

    public static int MouseY()
    {
        InEnsureMousePos();
        lock (_inLock)
        {
            return _inMouseY;
        }
    }

    public static int MouseZ()
    {
        lock (_inLock)
        {
            return _inMouseWheel / 120;
        }
    }

    public static int MouseXSpeed()
    {
        InEnsureMousePos();
        lock (_inLock)
        {
            return InReadSpeed(_inMouseX, ref _inMouseXBaseline);
        }
    }

    public static int MouseYSpeed()
    {
        InEnsureMousePos();
        lock (_inLock)
        {
            return InReadSpeed(_inMouseY, ref _inMouseYBaseline);
        }
    }

    public static int MouseZSpeed()
    {
        lock (_inLock)
        {
            return InReadSpeed(_inMouseWheel / 120, ref _inMouseZBaseline);
        }
    }

    public static void FlushMouse()
    {
        lock (_inLock)
        {
            Array.Clear(_inMouseHits);
            _inMouseRead = 0;
            _inMouseCount = 0;
        }
    }

    public static void MoveMouse(int x, int y)
    {
        bool captureNow;
        lock (_inLock)
        {
            // Translate the baseline with the virtual cursor, retaining unread motion.
            _inMouseXBaseline = _inCaptured ? x - (_inMouseX - _inMouseXBaseline) : x;
            _inMouseYBaseline = _inCaptured ? y - (_inMouseY - _inMouseYBaseline) : y;
            _inMouseX = x;
            _inMouseY = y;
            _inHasMousePos = true;
            captureNow = !_inPointerVisible;
            if (captureNow)
            {
                _inCaptured = true;
                _inPendingWarp = false;
            }
            else
            {
                _inPendingWarp = true;
                _inWarpTargetX = x;
                _inWarpTargetY = y;
            }
        }
        Run(() =>
        {
            if (DisplayServer.GetName() == "headless") return;
            if (captureNow)
            {
                if (Input.MouseMode != Input.MouseModeEnum.Captured)
                    Input.MouseMode = Input.MouseModeEnum.Captured;
                return;
            }
            var pos = new Vector2(x, y);
            var vp = Host?.GetViewport();
            if (vp is not null)
            {
                vp.WarpMouse(pos);
            }
            else
            {
                Input.WarpMouse(pos);
            }
        });
    }

    private static void InEnsureMousePos()
    {
        lock (_inLock)
        {
            if (_inHasMousePos) return;
        }

        var pos = Call(() =>
        {
            var vp = Host?.GetViewport();
            return vp is not null ? vp.GetMousePosition() : Vector2.Zero;
        });

        lock (_inLock)
        {
            if (!_inHasMousePos)
            {
                var x = (int)MathF.Round(pos.X);
                var y = (int)MathF.Round(pos.Y);
                _inMouseX = x;
                _inMouseY = y;
                _inMouseXBaseline = x;
                _inMouseYBaseline = y;
                _inHasMousePos = true;
            }
        }
    }

    private static bool InValidKey(int dik) => dik > 0 && dik < 256;

    private static bool InValidButton(int button) => button > 0 && button < _inMouseDown.Length;

    private static int InReadHits(int[] hits, int index)
    {
        var value = hits[index];
        hits[index] = 0;
        return value;
    }

    private static void InIncrementHit(int[] hits, int index)
    {
        if (hits[index] < int.MaxValue) hits[index]++;
    }

    private static void InEnqueue(int[] queue, int read, ref int count, int value)
    {
        if (count == InQueueCapacity) return;
        queue[(read + count) & (InQueueCapacity - 1)] = value;
        count++;
    }

    private static int InDequeue(int[] queue, ref int read, ref int count)
    {
        if (count == 0) return 0;
        var value = queue[read];
        read = (read + 1) & (InQueueCapacity - 1);
        count--;
        return value;
    }

    private static int InWholePixels(float delta, ref double remainder)
    {
        remainder += delta;
        int pixels = (int)remainder;
        remainder -= pixels;
        return pixels;
    }

    private static int InReadSpeed(int position, ref int baseline)
    {
        var delta = unchecked(position - baseline);
        baseline = position;
        return delta;
    }

    private static int InMapMouseButton(MouseButton button) => button switch
    {
        MouseButton.Left => 1,
        MouseButton.Right => 2,
        MouseButton.Middle => 3,
        MouseButton.Xbutton1 => 4,
        MouseButton.Xbutton2 => 5,
        _ => 0,
    };

    private static int InMapKeyToDik(InputEventKey e)
    {
        var phys = e.PhysicalKeycode != Key.None ? e.PhysicalKeycode : e.Keycode;
        var right = e.Location == KeyLocation.Right;
        return phys switch
        {
            Key.Escape => 1,
            Key.Key1 => 2,
            Key.Key2 => 3,
            Key.Key3 => 4,
            Key.Key4 => 5,
            Key.Key5 => 6,
            Key.Key6 => 7,
            Key.Key7 => 8,
            Key.Key8 => 9,
            Key.Key9 => 10,
            Key.Key0 => 11,
            Key.Minus => 12,
            Key.Equal => 13,
            Key.Backspace => 14,
            Key.Tab => 15,
            Key.Q => 16,
            Key.W => 17,
            Key.E => 18,
            Key.R => 19,
            Key.T => 20,
            Key.Y => 21,
            Key.U => 22,
            Key.I => 23,
            Key.O => 24,
            Key.P => 25,
            Key.Bracketleft => 26,
            Key.Bracketright => 27,
            Key.Enter => 28,
            Key.Ctrl => right ? 157 : 29,
            Key.A => 30,
            Key.S => 31,
            Key.D => 32,
            Key.F => 33,
            Key.G => 34,
            Key.H => 35,
            Key.J => 36,
            Key.K => 37,
            Key.L => 38,
            Key.Semicolon => 39,
            Key.Apostrophe => 40,
            Key.Quoteleft => 41,
            Key.Shift => right ? 54 : 42,
            Key.Backslash => 43,
            Key.Z => 44,
            Key.X => 45,
            Key.C => 46,
            Key.V => 47,
            Key.B => 48,
            Key.N => 49,
            Key.M => 50,
            Key.Comma => 51,
            Key.Period => 52,
            Key.Slash => 53,
            Key.KpMultiply => 55,
            Key.Alt => right ? 184 : 56,
            Key.Space => 57,
            Key.Capslock => 58,
            Key.F1 => 59,
            Key.F2 => 60,
            Key.F3 => 61,
            Key.F4 => 62,
            Key.F5 => 63,
            Key.F6 => 64,
            Key.F7 => 65,
            Key.F8 => 66,
            Key.F9 => 67,
            Key.F10 => 68,
            Key.Numlock => 69,
            Key.Scrolllock => 70,
            Key.Kp7 => 71,
            Key.Kp8 => 72,
            Key.Kp9 => 73,
            Key.KpSubtract => 74,
            Key.Kp4 => 75,
            Key.Kp5 => 76,
            Key.Kp6 => 77,
            Key.KpAdd => 78,
            Key.Kp1 => 79,
            Key.Kp2 => 80,
            Key.Kp3 => 81,
            Key.Kp0 => 82,
            Key.KpPeriod => 83,
            Key.Less => 86,
            Key.F11 => 87,
            Key.F12 => 88,
            Key.F13 => 100,
            Key.F14 => 101,
            Key.F15 => 102,
            Key.Yen => 125,
            Key.KpEnter => 156,
            Key.KpDivide => 181,
            Key.Print or Key.Sysreq => 183,
            Key.Pause => 197,
            Key.Home => 199,
            Key.Up => 200,
            Key.Pageup => 201,
            Key.Left => 203,
            Key.Right => 205,
            Key.End => 207,
            Key.Down => 208,
            Key.Pagedown => 209,
            Key.Insert => 210,
            Key.Delete => 211,
            Key.Meta => right ? 220 : 219,
            Key.Menu => 221,
            _ => 0,
        };
    }

    private static int InTranslateKey(InputEventKey e, int dik)
    {
        var special = dik switch
        {
            199 => 1,   // Home
            207 => 2,   // End
            210 => 3,   // Insert
            211 => 4,   // Delete
            201 => 5,   // PageUp
            209 => 6,   // PageDown
            14 => 8,    // Backspace
            15 => 9,    // Tab
            28 or 156 => 13, // Enter / Numpad Enter
            1 => 27,    // Escape
            200 => 28,  // Up
            208 => 29,  // Down
            205 => 30,  // Right
            203 => 31,  // Left
            57 => 32,   // Space
            55 => 42,   // Numpad *
            78 => 43,   // Numpad +
            74 => 45,   // Numpad -
            181 => 47,  // Numpad /
            _ => 0,
        };
        if (special != 0) return special;

        var key = e.Keycode != Key.None ? e.Keycode : e.PhysicalKeycode;
        if (e.CtrlPressed && !e.AltPressed)
        {
            if (key is >= Key.A and <= Key.Z) return (int)key - (int)Key.A + 1;
            if (e.Unicode is >= 'a' and <= 'z') return (int)e.Unicode - 'a' + 1;
            if (e.Unicode is >= '@' and <= '_') return (int)e.Unicode & 31;
        }

        if (e.Unicode > 0)
        {
            return InUnicodeToLegacy(e.Unicode);
        }

        return InFallbackAscii(key, e.ShiftPressed);
    }

    private static int InUnicodeToLegacy(long unicode)
    {
        if (unicode is > 0 and <= 127 or >= 160 and <= 255) return (int)unicode;
        if (unicode > char.MaxValue) return 0;
        var idx = InCp1252Special.IndexOf((char)unicode);
        return idx < 0 ? 0 : idx + 128;
    }

    private static int InFallbackAscii(Key key, bool shift)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            var offset = (int)key - (int)Key.A;
            return (shift ? 'A' : 'a') + offset;
        }

        return key switch
        {
            Key.Key0 => shift ? ')' : '0',
            Key.Key1 => shift ? '!' : '1',
            Key.Key2 => shift ? '@' : '2',
            Key.Key3 => shift ? '#' : '3',
            Key.Key4 => shift ? '$' : '4',
            Key.Key5 => shift ? '%' : '5',
            Key.Key6 => shift ? '^' : '6',
            Key.Key7 => shift ? '&' : '7',
            Key.Key8 => shift ? '*' : '8',
            Key.Key9 => shift ? '(' : '9',
            Key.Minus => shift ? '_' : '-',
            Key.Equal => shift ? '+' : '=',
            Key.Bracketleft => shift ? '{' : '[',
            Key.Bracketright => shift ? '}' : ']',
            Key.Backslash => shift ? '|' : '\\',
            Key.Semicolon => shift ? ':' : ';',
            Key.Apostrophe => shift ? '"' : '\'',
            Key.Quoteleft => shift ? '~' : '`',
            Key.Comma => shift ? '<' : ',',
            Key.Period => shift ? '>' : '.',
            Key.Slash => shift ? '?' : '/',
            Key.Kp0 => '0',
            Key.Kp1 => '1',
            Key.Kp2 => '2',
            Key.Kp3 => '3',
            Key.Kp4 => '4',
            Key.Kp5 => '5',
            Key.Kp6 => '6',
            Key.Kp7 => '7',
            Key.Kp8 => '8',
            Key.Kp9 => '9',
            Key.KpPeriod => '.',
            _ => 0,
        };
    }
}
