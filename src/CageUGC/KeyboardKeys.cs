using Keys = System.Windows.Forms.Keys;

namespace CageUGC;

// Both Enter keys have VK_RETURN. Keep the keypad identity until the native event is encoded.
internal static class KeyboardKeys
{
    internal const Keys PadEnter = (Keys)0x10D;
    internal const int MaxChord = 12;
    private static readonly Dictionary<string, Keys> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Keys, string[]> Labels = new();

    static KeyboardKeys()
    {
        void Add(Keys key, params string[] labels)
        {
            if (labels.Length == 0) labels = [key.ToString()];
            Labels.Add(key, labels);
            foreach (string name in labels) Names.Add(name, key);
        }
        for (int i = 0; i < 26; i++) Add(Keys.A + i);
        for (int i = 0; i < 10; i++)
        {
            Add(Keys.D0 + i, $"{i}", $"D{i}");
            Add(Keys.NumPad0 + i, $"NumPad{i}", $"Num{i}");
        }
        for (int i = 0; i < 24; i++) Add(Keys.F1 + i);
        Add(Keys.ControlKey, "Ctrl", "Control", "ControlKey");
        Add(Keys.ShiftKey, "Shift", "ShiftKey");
        Add(Keys.Menu, "Alt", "Menu");
        Add(Keys.LControlKey, "LCtrl", "LeftCtrl", "LControl", "LControlKey", "LeftControl");
        Add(Keys.RControlKey, "RCtrl", "RightCtrl", "RControl", "RControlKey", "RightControl");
        Add(Keys.LShiftKey, "LShift", "LeftShift", "LShiftKey");
        Add(Keys.RShiftKey, "RShift", "RightShift", "RShiftKey");
        Add(Keys.LMenu, "LAlt", "LeftAlt", "LMenu");
        Add(Keys.RMenu, "RAlt", "RightAlt", "RMenu");
        Add(Keys.LWin, "LWin", "Win", "LeftWin", "Windows");
        Add(Keys.RWin, "RWin", "RightWin");
        Add(Keys.Apps, "Apps", "ContextMenu");
        Add(Keys.Enter, "Enter", "Return");
        Add(Keys.Escape, "Esc", "Escape");
        Add(Keys.Back, "Backspace", "Back");
        Add(Keys.Insert, "Insert", "Ins");
        Add(Keys.Delete, "Delete", "Del");
        Add(Keys.PageUp, "PageUp", "Prior", "PgUp");
        Add(Keys.PageDown, "PageDown", "Next", "PgDn");
        Add(Keys.Left, "Left", "ArrowLeft");
        Add(Keys.Right, "Right", "ArrowRight");
        Add(Keys.Up, "Up", "ArrowUp");
        Add(Keys.Down, "Down", "ArrowDown");
        Add(Keys.Tab);
        Add(Keys.Home);
        Add(Keys.End);
        Add(Keys.Space, "Space", "Spacebar");
        Add(Keys.CapsLock, "CapsLock", "Capital");
        Add(Keys.NumLock);
        Add(Keys.Scroll, "ScrollLock", "Scroll");
        Add(Keys.PrintScreen, "PrintScreen", "PrtSc", "PrtScn", "Snapshot");
        Add(Keys.Pause, "Pause", "PauseBreak");
        Add(Keys.Cancel, "Break", "Cancel");
        Add(Keys.Clear);
        Add(PadEnter, "NumPadEnter", "NumEnter");
        Add(Keys.Add, "NumPadAdd", "NumAdd", "Add", "NumPadPlus");
        Add(Keys.Subtract, "NumPadSubtract", "NumSubtract", "Subtract", "NumPadMinus");
        Add(Keys.Multiply, "NumPadMultiply", "NumMultiply", "Multiply");
        Add(Keys.Divide, "NumPadDivide", "NumDivide", "Divide");
        Add(Keys.Decimal, "NumPadDecimal", "NumDecimal", "Decimal");
        Add(Keys.Separator, "NumPadSeparator", "Separator");
        Add(Keys.OemMinus, "Minus", "-", "OemMinus");
        Add(Keys.Oemplus, "Equal", "=", "Plus", "+", "OemPlus", "Equals");
        Add(Keys.OemOpenBrackets, "BracketLeft", "[", "OemOpenBrackets", "Oem4", "LeftBracket");
        Add(Keys.OemCloseBrackets, "BracketRight", "]", "OemCloseBrackets", "Oem6", "RightBracket");
        Add(Keys.OemPipe, "Backslash", "\\", "OemPipe", "Oem5");
        Add(Keys.OemSemicolon, "Semicolon", ";", "OemSemicolon", "Oem1");
        Add(Keys.OemQuotes, "Quote", "'", "Apostrophe", "OemQuotes", "Oem7");
        Add(Keys.Oemtilde, "Backquote", "`", "Grave", "Tilde", "OemTilde", "Oem3");
        Add(Keys.Oemcomma, "Comma", ",", "OemComma");
        Add(Keys.OemPeriod, "Period", ".", "Dot", "OemPeriod");
        Add(Keys.OemQuestion, "Slash", "/", "OemQuestion", "Oem2");
        Add(Keys.OemBackslash, "IntlBackslash", "OemBackslash", "Oem102");
    }

    internal static object Describe() => new
    {
        count = Labels.Count, maxChord = MaxChord, separator = "+",
        keys = Labels.Select(p => new { name = p.Value[0], aliases = p.Value[1..], vk = VirtualKey(p.Key), extended = Extended(p.Key) != 0 }),
        examples = new[] { "W+D+Space", "RShift+W+A", "Ctrl+Shift+Equal", "NumPadEnter" }
    };

    internal static ushort VirtualKey(Keys key) => (ushort)(key == PadEnter ? Keys.Enter : key);
    internal static uint Extended(Keys key) => key is >= Keys.Prior and <= Keys.Down or Keys.Insert or Keys.Delete or
        Keys.RControlKey or Keys.RMenu or Keys.LWin or Keys.RWin or Keys.Apps or Keys.Divide or PadEnter or
        Keys.PrintScreen or Keys.NumLock or Keys.Cancel ? 1u : 0u;

    private static Keys Family(Keys key) => key switch
    {
        Keys.LControlKey or Keys.RControlKey => Keys.ControlKey,
        Keys.LShiftKey or Keys.RShiftKey => Keys.ShiftKey,
        Keys.LMenu or Keys.RMenu => Keys.Menu,
        _ => key
    };

    internal static bool Modifier(Keys key) => Family(key) is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin;

    internal static Keys[] Validate(Keys[] keys)
    {
        if (keys.Length is < 1 or > MaxChord) throw new CageException("CG304", $"一次组合支持 1–{MaxChord} 个键。");
        var seen = new HashSet<Keys>();
        foreach (var key in keys)
        {
            if (!seen.Add(key) || seen.Any(other => other != key && (Family(key) == other || Family(other) == key ||
                VirtualKey(other) == VirtualKey(key))))
                throw new CageException("CG304", "按键重复或有歧义。请勿混用通用修饰键和同组左右键，或同时指定两种回车。");
        }
        return keys;
    }

    internal static Keys[] Parse(string value)
    {
        value = value.Trim();
        if (value == "+") value = "Equal";
        else if (value.EndsWith("++", StringComparison.Ordinal)) value = value[..^1] + "Equal";
        string[] parts = value.Split('+', StringSplitOptions.TrimEntries);
        return Validate(parts.Select(name => Names.TryGetValue(name, out var key) ? key :
            throw new CageException("CG304", "不支持的按键，请用 cage_key_list 查看可用键名。")).ToArray());
    }
}
