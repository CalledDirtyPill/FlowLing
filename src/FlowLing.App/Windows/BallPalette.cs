using System.Windows.Media;

namespace FlowLing.App.Windows;

/// <summary>
/// Petal colours for every ball state. The mode is told by the palette's hue and the state by the shape
/// and motion, so the two never compete: translation keeps the neutral grey, explain mode uses a slate blue
/// family with the same lightness steps between states.
/// </summary>
internal sealed record BallPalette(
    Color Idle,
    Color Hover,
    Color Pressed,
    Color TextSelected,
    Color TextUncertain,
    Color LongProcessing,
    Color Success,
    Color Error)
{
    public static BallPalette Translate { get; } = new(
        Idle: Color.FromRgb(0x67, 0x67, 0x72),
        Hover: Color.FromRgb(0x5B, 0x5B, 0x65),
        Pressed: Color.FromRgb(0x4F, 0x4F, 0x58),
        TextSelected: Color.FromRgb(0x5F, 0x64, 0x70),
        TextUncertain: Color.FromRgb(0x61, 0x5F, 0x70),
        LongProcessing: Color.FromRgb(0x5E, 0x65, 0x73),
        Success: Color.FromRgb(0x5F, 0x75, 0x67),
        Error: Color.FromRgb(0x7A, 0x5B, 0x58));

    public static BallPalette Explain { get; } = new(
        Idle: Color.FromRgb(0x5B, 0x6B, 0x8C),
        Hover: Color.FromRgb(0x52, 0x61, 0x7F),
        Pressed: Color.FromRgb(0x47, 0x55, 0x71),
        TextSelected: Color.FromRgb(0x4F, 0x64, 0x93),
        TextUncertain: Color.FromRgb(0x58, 0x5F, 0x8A),
        LongProcessing: Color.FromRgb(0x4C, 0x63, 0x99),
        Success: Color.FromRgb(0x4F, 0x7A, 0x72),
        Error: Color.FromRgb(0x8A, 0x5A, 0x63));
}
