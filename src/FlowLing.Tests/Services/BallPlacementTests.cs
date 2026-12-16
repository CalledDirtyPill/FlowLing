using System.IO;
using System.Windows;
using FlowLing.App.Windows;
using Xunit;

namespace FlowLing.Tests.Services;

public class BallPlacementTests
{
    private static readonly Size Ball = new(52, 52);
    private static readonly BallScreen Primary = new(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), true);
    private static readonly BallScreen Left = new(new Rect(-2560, 0, 2560, 1440), new Rect(-2560, 0, 2560, 1400), false);

    [Fact]
    public void Without_a_saved_position_the_ball_rests_at_the_right_of_the_primary_screen()
    {
        var position = BallPlacement.Resolve(null, [Left, Primary], Ball);

        Assert.InRange(position.X, 1920 * 0.9, 1920 - Ball.Width);
        Assert.InRange(position.Y, 1040 * 0.5, 1040 * 0.75);
    }

    [Fact]
    public void A_saved_position_is_restored_on_its_screen()
    {
        Assert.Equal(new Point(-1026, 474), BallPlacement.Resolve(new Point(-1000, 500), [Primary, Left], Ball));
    }

    [Fact]
    public void A_position_on_a_disconnected_screen_falls_back_to_the_default()
    {
        Assert.Equal(
            BallPlacement.Resolve(null, [Primary], Ball),
            BallPlacement.Resolve(new Point(-1000, 500), [Primary], Ball));
    }

    [Theory]
    [InlineData(1919, 1079, 1868, 1028)]
    [InlineData(1930, 500, 1868, 474)]
    [InlineData(5, 5, 0, 0)]
    public void The_ball_is_always_whole(double x, double y, double left, double top)
    {
        Assert.Equal(new Point(left, top), BallPlacement.Resolve(new Point(x, y), [Primary], Ball));
    }

    [Fact]
    public void The_position_survives_a_restart_and_a_damaged_file_is_ignored()
    {
        var path = Path.Combine(Path.GetTempPath(), $"flowling-ball-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(new BallPositionStore(path).Load());
            new BallPositionStore(path).Save(new Point(-12.5, 300));
            Assert.Equal(new Point(-12.5, 300), new BallPositionStore(path).Load());

            foreach (var damaged in new[] { "", "{", "{}", "null", "[1]" })
            {
                File.WriteAllText(path, damaged);
                Assert.Null(new BallPositionStore(path).Load());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
