using Companion.Core.Screen;

namespace Companion.Core.Tests;

/// <summary>
/// M2.1, pointing from Screen Preview's picture: a point on the picture, as fractions of its width and height, maps to
/// the desktop pixel the picture shows there, on the captured display, in physical virtual-desktop pixels.
/// </summary>
public sealed class ScreenPointMappingTests
{
    [Theory]
    [InlineData(0.0, 0.0, 0, 0)]
    [InlineData(0.5, 0.5, 960, 540)]
    [InlineData(0.25, 0.75, 480, 810)]
    [InlineData(0.9999999, 0.9999999, 1919, 1079)] // The last pixel, never one past the display.
    public void A_point_maps_to_the_pixel_it_shows_on_a_1080p_display(double x, double y, int expectedX, int expectedY)
    {
        Assert.Equal((expectedX, expectedY), new DisplayArea(0, 0, 1920, 1080).PixelAt(x, y));
    }

    [Fact]
    public void The_picture_size_does_not_matter_only_the_fraction()
    {
        // A 3840 × 2160 display at 150 % scaling: physical pixels (what the capture copies, whatever the scaling). Its
        // preview picture is 1920 × 1080 and its full one 3840 × 2160: pixel 1000 of the preview and pixel 2000 of the full
        // picture are the same fraction, so the same desktop pixel.
        var display = new DisplayArea(0, 0, 3840, 2160);
        Assert.Equal(display.PixelAt(1000.0 / 1920, 500.0 / 1080), display.PixelAt(2000.0 / 3840, 1000.0 / 2160));
        Assert.Equal((2000, 1000), display.PixelAt(1000.0 / 1920, 500.0 / 1080));
    }

    [Fact]
    public void Displays_left_of_or_above_the_primary_have_negative_coordinates()
    {
        var left = new DisplayArea(-2560, -360, 2560, 1440);
        Assert.Equal((-2560, -360), left.PixelAt(0, 0));
        Assert.Equal((-1280, 360), left.PixelAt(0.5, 0.5));
        Assert.Equal((-1, 1079), left.PixelAt(0.9999999, 0.9999999));

        var above = new DisplayArea(320, -1080, 1920, 1080);
        Assert.Equal((1280, -540), above.PixelAt(0.5, 0.5));
    }

    [Fact]
    public void A_portrait_display_maps_its_own_way_round()
    {
        var portrait = new DisplayArea(1920, -420, 1080, 1920);
        Assert.Equal((1920 + 270, -420 + 1440), portrait.PixelAt(0.25, 0.75));
    }

    [Fact]
    public void Every_pixel_of_a_display_is_reachable_from_the_center_of_its_picture_pixel()
    {
        // The phone taps the middle of a picture pixel; at full resolution that must be exactly that desktop pixel.
        var display = new DisplayArea(-1366, 0, 1366, 768);
        for (var px = 0; px < 1366; px++)
        {
            Assert.Equal(-1366 + px, display.PixelAt((px + 0.5) / 1366, 0.5).X);
        }
    }

    [Theory]
    [InlineData(1.0, 0.5)]
    [InlineData(-0.0001, 0.5)]
    [InlineData(0.5, 1.5)]
    [InlineData(double.NaN, 0.5)]
    public void Points_outside_the_picture_are_refused(double x, double y)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplayArea(0, 0, 1920, 1080).PixelAt(x, y));
    }

    [Fact]
    public void An_unknown_area_maps_nothing()
    {
        Assert.False(default(DisplayArea).IsKnown);
        Assert.Throws<ArgumentOutOfRangeException>(() => default(DisplayArea).PixelAt(0.5, 0.5));
    }
}
