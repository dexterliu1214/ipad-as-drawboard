using System.Runtime.InteropServices;

namespace iPadDrawboard.Host.Native;

public sealed class Win32Keyboard
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    private readonly object _lock = new();
    private readonly HashSet<ushort> _heldKeys = new();

    private static readonly Dictionary<string, ushort> KeyMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Control"] = 0x11,
        ["Ctrl"] = 0x11,
        ["Shift"] = 0x10,
        ["Alt"] = 0x12,
        ["Space"] = 0x20,
        [" "] = 0x20,
        ["Tab"] = 0x09,
        ["Enter"] = 0x0D,
        ["Escape"] = 0x1B,
        ["Esc"] = 0x1B,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["BracketLeft"] = 0xDB,   // [
        ["["] = 0xDB,
        ["BracketRight"] = 0xDD,  // ]
        ["]"] = 0xDD,
        ["Equal"] = 0xBB,         // = / +
        ["Plus"] = 0xBB,
        ["Minus"] = 0xBD,         // -
        ["Period"] = 0xBE,
        ["Comma"] = 0xBC,
        ["Slash"] = 0xBF,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
        ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B,
    };

    private static readonly HashSet<ushort> ExtendedKeys = new()
    {
        0x25, 0x26, 0x27, 0x28, 0x2E // Arrow keys, Delete
    };

    public void TapChord(IReadOnlyList<string> keys)
    {
        var vks = ResolveKeys(keys);
        if (vks.Count == 0) return;

        lock (_lock)
        {
            var inputs = new INPUT[vks.Count * 2];
            int idx = 0;

            for (int i = 0; i < vks.Count; i++)
            {
                inputs[idx++] = CreateKeyInput(vks[i], keyUp: false);
            }

            for (int i = vks.Count - 1; i >= 0; i--)
            {
                inputs[idx++] = CreateKeyInput(vks[i], keyUp: true);
            }

            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
    }

    public void KeyDown(IReadOnlyList<string> keys)
    {
        var vks = ResolveKeys(keys);
        if (vks.Count == 0) return;

        lock (_lock)
        {
            var toPress = new List<INPUT>(vks.Count);
            foreach (ushort vk in vks)
            {
                if (_heldKeys.Add(vk))
                {
                    toPress.Add(CreateKeyInput(vk, keyUp: false));
                }
            }

            if (toPress.Count > 0)
            {
                SendInput((uint)toPress.Count, toPress.ToArray(), Marshal.SizeOf<INPUT>());
            }
        }
    }

    public void KeyUp(IReadOnlyList<string> keys)
    {
        var vks = ResolveKeys(keys);
        if (vks.Count == 0) return;

        lock (_lock)
        {
            var toRelease = new List<INPUT>(vks.Count);
            foreach (ushort vk in vks)
            {
                if (_heldKeys.Remove(vk))
                {
                    toRelease.Add(CreateKeyInput(vk, keyUp: true));
                }
            }

            if (toRelease.Count > 0)
            {
                SendInput((uint)toRelease.Count, toRelease.ToArray(), Marshal.SizeOf<INPUT>());
            }
        }
    }

    public void ReleaseAllHeldKeys()
    {
        lock (_lock)
        {
            if (_heldKeys.Count == 0) return;

            var inputs = new INPUT[_heldKeys.Count];
            int i = 0;
            foreach (ushort vk in _heldKeys)
            {
                inputs[i++] = CreateKeyInput(vk, keyUp: true);
            }

            _heldKeys.Clear();
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
    }

    private static List<ushort> ResolveKeys(IReadOnlyList<string> keys)
    {
        var result = new List<ushort>(keys.Count);
        foreach (string raw in keys)
        {
            if (TryResolveVk(raw, out ushort vk))
            {
                result.Add(vk);
            }
        }
        return result;
    }

    private static bool TryResolveVk(string key, out ushort vk)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            vk = 0;
            return false;
        }

        if (KeyMap.TryGetValue(key, out vk))
            return true;

        if (key.Length == 1)
        {
            char c = char.ToUpperInvariant(key[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = c;
                return true;
            }
        }

        vk = 0;
        return false;
    }

    private static INPUT CreateKeyInput(ushort vk, bool keyUp)
    {
        uint flags = keyUp ? KEYEVENTF_KEYUP : 0;
        if (ExtendedKeys.Contains(vk))
        {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUT_UNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero
                }
            }
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUT_UNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_UNION
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);
}
