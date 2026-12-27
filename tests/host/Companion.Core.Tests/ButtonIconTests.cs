using Companion.Core.Buttons;

namespace Companion.Core.Tests;

/// <summary>The buttons' shared icons (M2.5) and the path reader that draws them on the PC as the phone's browser does.</summary>
public sealed class ButtonIconTests
{
    [Fact]
    public void The_set_has_named_unique_icons_and_a_default_for_every_kind()
    {
        Assert.Equal(48, ButtonIconSet.All.Count);
        Assert.Equal(ButtonIconSet.All.Count, ButtonIconSet.All.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(ButtonIconSet.All, icon =>
        {
            Assert.True(ButtonIcon.IsId(icon.Id), icon.Id);
            Assert.False(string.IsNullOrWhiteSpace(icon.Name));
        });
        Assert.Equal(24, ButtonIconSet.Grid);
        Assert.Equal(2, ButtonIconSet.Stroke);
        Assert.Equal(
            ["app", "folder", "globe", "pen", "keyboard"],
            Enum.GetValues<ButtonKind>().Select(ButtonIconSet.DefaultFor));
        Assert.True(ButtonIconSet.IsIcon("mic-off"));
        Assert.False(ButtonIconSet.IsIcon("Mic-off"));
        Assert.False(ButtonIconSet.IsIcon("<svg>"));
        Assert.False(ButtonIconSet.IsIcon(null));
    }

    [Fact]
    public void Every_icon_reads_and_stays_inside_its_grid()
    {
        foreach (var icon in ButtonIconSet.All)
        {
            var figures = icon.Figures;
            Assert.NotEmpty(figures);
            foreach (var point in figures.SelectMany(f => f.Segments.SelectMany(s => new[] { s.Control1, s.Control2, s.End }).Prepend(f.Start)))
            {
                // A 2-unit stroke must not be cut off at the edge: everything at least one unit in.
                Assert.InRange(point.X, 1, 23);
                Assert.InRange(point.Y, 1, 23);
            }
        }
    }

    [Fact]
    public void An_arc_becomes_curves_that_stay_on_the_circle()
    {
        var circle = Assert.Single(IconPath.Parse("M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0z"));
        Assert.True(circle.Closed);
        Assert.Equal(new IconPoint(21, 12), circle.Start);
        Assert.Equal(4, circle.Segments.Count); // Two half turns, each as two quarter turns.
        var from = circle.Start;
        foreach (var segment in circle.Segments)
        {
            Assert.False(segment.IsLine);
            foreach (var t in new[] { 0.25, 0.5, 0.75, 1.0 })
            {
                var p = OnCurve(from, segment, t);
                Assert.Equal(9, Math.Sqrt(((p.X - 12) * (p.X - 12)) + ((p.Y - 12) * (p.Y - 12))), 0.02);
            }

            from = segment.End;
        }

        // The sweep decides the side: the mic's cup curves down, under its capsule.
        var cup = Assert.Single(IconPath.Parse("M18.5 11a6.5 6.5 0 0 1-13 0"));
        Assert.True(cup.Segments.All(s => s.End.Y >= 11 - 1e-9));
        Assert.Equal(17.5, cup.Segments[0].End.Y, 3);
    }

    [Fact]
    public void Relative_and_absolute_commands_and_compact_numbers_read_as_in_a_browser()
    {
        // m then implicit lines, h/v, a closed figure, a dot of .01 and numbers that run together.
        var figures = IconPath.Parse("m2 3 4 0h1.5.5V8 z M10-1e1L0,0M6.5 6.5h.01");
        Assert.Equal(3, figures.Count);
        Assert.Equal(new IconPoint(2, 3), figures[0].Start);
        Assert.Equal(
            [new IconPoint(6, 3), new IconPoint(7.5, 3), new IconPoint(8, 3), new IconPoint(8, 8)],
            figures[0].Segments.Select(s => s.End));
        Assert.True(figures[0].Closed);
        Assert.Equal(new IconPoint(10, -10), figures[1].Start);
        Assert.Equal(new IconPoint(6.51, 6.5), figures[2].Segments.Single().End);

        // Arc flags may run together ("01"), and S and T reflect the previous control point.
        var arc = Assert.Single(IconPath.Parse("M0 0a1 1 0 012 0"));
        Assert.Equal(new IconPoint(2, 0), arc.Segments[^1].End);
        var smooth = Assert.Single(IconPath.Parse("M0 0C0 1 1 2 2 2S4 3 4 4")).Segments;
        Assert.Equal(new IconPoint(3, 2), smooth[1].Control1);
        var quad = Assert.Single(IconPath.Parse("M0 0Q3 0 3 3T6 6")).Segments;
        Assert.Equal(new IconPoint(2, 0), quad[0].Control1);
        Assert.Equal(new IconPoint(3, 5), quad[1].Control1); // The reflected control (3, 6) at two thirds.
    }

    [Theory]
    [InlineData("12 4L3 3")]
    [InlineData("M1 1X2 2")]
    [InlineData("M1 1L2")]
    [InlineData("M0 0a1 1 0 2 1 2 2")]
    [InlineData("M1 1z 2 2")]
    public void A_malformed_path_is_refused(string path) => Assert.Throws<FormatException>(() => IconPath.Parse(path));

    private static IconPoint OnCurve(IconPoint p0, IconSegment s, double t)
    {
        var u = 1 - t;
        return new IconPoint(
            (u * u * u * p0.X) + (3 * u * u * t * s.Control1.X) + (3 * u * t * t * s.Control2.X) + (t * t * t * s.End.X),
            (u * u * u * p0.Y) + (3 * u * u * t * s.Control1.Y) + (3 * u * t * t * s.Control2.Y) + (t * t * t * s.End.Y));
    }
}
