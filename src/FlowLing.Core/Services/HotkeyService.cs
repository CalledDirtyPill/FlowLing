using System.Windows.Input;
using FlowLing.Core.Services.Interop;

namespace FlowLing.Core.Services;

public class HotkeyService
{
    private bool _isTranslationMode;

    public bool IsTranslationMode
    {
        get => _isTranslationMode;
        private set
        {
            if (_isTranslationMode != value)
            {
                _isTranslationMode = value;
                TranslationModeChanged?.Invoke(this, value);
            }
        }
    }

    public event EventHandler<bool>? TranslationModeChanged;

    public bool Toggle()
    {
        IsTranslationMode = !IsTranslationMode;
        return IsTranslationMode;
    }

    public void Enable() => IsTranslationMode = true;
    public void Disable() => IsTranslationMode = false;

    public static (int modifiers, int vk) ParseHotkey(string hotkey)
    {
        if (!TryParseHotkey(hotkey, out var modifiers, out var vk))
            throw new ArgumentException($"Invalid hotkey: {hotkey}", nameof(hotkey));

        return (modifiers, vk);
    }

    public static bool TryParseHotkey(string hotkey, out int modifiers, out int vk)
    {
        var parts = hotkey.Split('+');
        modifiers = 0;
        vk = 0;

        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            switch (trimmed.ToUpperInvariant())
            {
                case "CTRL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    break;
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    break;
                default:
                    if (!Enum.TryParse<Key>(trimmed, ignoreCase: true, out var key) || IsModifierKey(key))
                        return false;

                    if (vk != 0)
                        return false;

                    vk = KeyInterop.VirtualKeyFromKey(key);
                    break;
            }
        }

        return modifiers != 0 && vk != 0;
    }

    private static bool IsModifierKey(Key key)
    {
        return key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            or Key.System or Key.ImeProcessed or Key.DeadCharProcessed;
    }
}
