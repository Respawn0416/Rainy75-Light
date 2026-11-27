using System.Windows.Input;

namespace Rainy75.App;

internal static class MacroKeyUsage
{
    public static byte? FromKey(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return (byte)(key - Key.A + 4);
        }
        if (key is >= Key.D1 and <= Key.D9)
        {
            return (byte)(key - Key.D1 + 0x1e);
        }
        if (key is >= Key.F1 and <= Key.F12)
        {
            return (byte)(key - Key.F1 + 0x3a);
        }
        if (key is >= Key.F13 and <= Key.F24)
        {
            return (byte)(key - Key.F13 + 0x68);
        }
        if (key is >= Key.NumPad1 and <= Key.NumPad9)
        {
            return (byte)(key - Key.NumPad1 + 0x59);
        }
        return key switch
        {
            Key.D0 => 0x27, Key.Return => 0x28, Key.Escape => 0x29, Key.Back => 0x2a,
            Key.Tab => 0x2b, Key.Space => 0x2c, Key.OemMinus => 0x2d, Key.OemPlus => 0x2e,
            Key.OemOpenBrackets => 0x2f, Key.OemCloseBrackets => 0x30, Key.OemPipe => 0x31,
            Key.OemSemicolon => 0x33, Key.OemQuotes => 0x34, Key.OemTilde => 0x35,
            Key.OemComma => 0x36, Key.OemPeriod => 0x37, Key.OemQuestion => 0x38, Key.CapsLock => 0x39,
            Key.PrintScreen => 0x46, Key.Scroll => 0x47, Key.Pause => 0x48, Key.Insert => 0x49,
            Key.Home => 0x4a, Key.PageUp => 0x4b, Key.Delete => 0x4c, Key.End => 0x4d,
            Key.PageDown => 0x4e, Key.Right => 0x4f, Key.Left => 0x50, Key.Down => 0x51, Key.Up => 0x52,
            Key.NumLock => 0x53, Key.Divide => 0x54, Key.Multiply => 0x55, Key.Subtract => 0x56,
            Key.Add => 0x57, Key.NumPad0 => 0x62, Key.Decimal => 0x63, Key.OemBackslash => 0x64,
            Key.Apps => 0x65, Key.LeftCtrl => 0xe0, Key.LeftShift => 0xe1, Key.LeftAlt => 0xe2,
            Key.LWin => 0xe3, Key.RightCtrl => 0xe4, Key.RightShift => 0xe5, Key.RightAlt => 0xe6, Key.RWin => 0xe7,
            _ => null
        };
    }
}
