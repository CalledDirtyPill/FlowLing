using System.IO;
using System.Windows;
using FlowLing.Core.Services;
using Newtonsoft.Json;

namespace FlowLing.App.Windows;

/// <summary>
/// Where the floating ball rests, as the centre of the ball in physical screen pixels. Kept in a file of its
/// own: the settings window saves its own copy of config.json and would write an old position back.
/// </summary>
public sealed class BallPositionStore(string filePath)
{
    public BallPositionStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FlowLing", "ball-position.json"))
    {
    }

    public Point? Load()
    {
        try
        {
            return File.Exists(filePath)
                ? JsonConvert.DeserializeObject<SavedPosition>(File.ReadAllText(filePath)) is { } saved
                    ? new Point(saved.X, saved.Y)
                    : null
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save(Point center)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, JsonConvert.SerializeObject(new SavedPosition(center.X, center.Y)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLogger.Log(ex, "BallPosition.Save");
        }
    }

    private sealed record SavedPosition([property: JsonRequired] double X, [property: JsonRequired] double Y);
}

public readonly record struct BallScreen(Rect Bounds, Rect WorkArea, bool IsPrimary);

public static class BallPlacement
{
    /// <summary>
    /// The ball's top-left corner. A saved position counts while its screen is connected, and is moved just
    /// enough to keep the ball whole after the resolution changed. Otherwise the ball rests at the right edge
    /// of the primary screen, a little below the middle: easy to find, and clear of window buttons and text.
    /// </summary>
    public static Point Resolve(Point? savedCenter, IReadOnlyList<BallScreen> screens, Size ball)
    {
        if (savedCenter is { } center)
        {
            var topLeft = new Point(center.X - ball.Width / 2, center.Y - ball.Height / 2);
            var rect = new Rect(topLeft, ball);
            // Dropped half over the edge, the centre may be outside although the ball is still on the screen.
            var screen = screens.Cast<BallScreen?>().FirstOrDefault(s => s!.Value.Bounds.Contains(center))
                         ?? screens.Cast<BallScreen?>().FirstOrDefault(s => s!.Value.Bounds.IntersectsWith(rect));
            if (screen is { Bounds: var bounds })
            {
                return new Point(
                    Math.Clamp(topLeft.X, bounds.Left, Math.Max(bounds.Left, bounds.Right - ball.Width)),
                    Math.Clamp(topLeft.Y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - ball.Height)));
            }
        }

        var area = screens.Where(s => s.IsPrimary).Concat(screens).First().WorkArea;
        return new Point(
            area.Right - ball.Width * 1.5,
            area.Top + (area.Height - ball.Height) * 0.6);
    }
}
