using System;
using SFML.Window;

namespace KeyOverlay
{
    public enum InputKind
    {
        KeyboardKey,
        MouseButton,
        CapsLock
    }

    public readonly record struct InputBinding(
        InputKind Kind,
        Keyboard.Key KeyboardKey,
        Mouse.Button MouseButton,
        string CanonicalName)
    {
        public static readonly InputBinding CapsLock = new(
            InputKind.CapsLock,
            Keyboard.Key.Unknown,
            Mouse.Button.Left,
            "CapsLock");

        public string DefaultDisplay => Kind switch
        {
            InputKind.CapsLock => "Caps",
            InputKind.MouseButton => MouseButton.ToString(),
            InputKind.KeyboardKey => FormatKeyboardKeyName(KeyboardKey),
            _ => CanonicalName
        };

        public static InputBinding Parse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException($"Invalid key {raw}");

            string trimmed = raw.Trim();

            if (trimmed.Equals("CapsLock", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Caps", StringComparison.OrdinalIgnoreCase))
            {
                return CapsLock;
            }

            if (!IsNumericStart(trimmed) &&
                Enum.TryParse<Keyboard.Key>(trimmed, ignoreCase: true, out var kbKey) &&
                Enum.IsDefined(kbKey) &&
                kbKey != Keyboard.Key.Unknown &&
                kbKey != Keyboard.Key.KeyCount)
            {
                return new InputBinding(
                    InputKind.KeyboardKey,
                    kbKey,
                    Mouse.Button.Left,
                    FormatKeyboardKeyName(kbKey));
            }

            if ((trimmed[0] == 'm' || trimmed[0] == 'M') && trimmed.Length > 1)
            {
                string mousePart = trimmed.Substring(1);
                if (!IsNumericStart(mousePart) &&
                    Enum.TryParse<Mouse.Button>(mousePart, ignoreCase: true, out var mouseButton) &&
                    Enum.IsDefined(mouseButton) &&
                    mouseButton != Mouse.Button.ButtonCount)
                {
                    return new InputBinding(
                        InputKind.MouseButton,
                        Keyboard.Key.Unknown,
                        mouseButton,
                        "m" + mouseButton);
                }
            }

            throw new InvalidOperationException($"Invalid key {raw}");
        }

        private static string FormatKeyboardKeyName(Keyboard.Key key)
        {
            string name = key.ToString();
            return name switch
            {
                "SemiColon" => "Semicolon",
                "BackSpace" => "Backspace",
                "BackSlash" => "Backslash",
                "Return" => "Enter",
                "Dash" => "Hyphen",
                _ => name
            };
        }

        private static bool IsNumericStart(string s)
        {
            char c = s[0];
            return char.IsDigit(c) || c == '-' || c == '+';
        }
    }
}
