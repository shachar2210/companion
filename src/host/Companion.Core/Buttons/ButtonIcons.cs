using System.Globalization;
using System.Text.Json;

namespace Companion.Core.Buttons;

/// <summary>
/// The icons a button can have (M2.5): line icons on a <see cref="Grid"/>-unit grid, drawn with a <see cref="Stroke"/>-unit
/// round stroke, read from <c>src/shared/buttons/icons-v1.json</c> (embedded), the same file the phone draws them from. A
/// button names one by its id; the phone and the PC's window draw it in white on the button's color.
/// </summary>
public static class ButtonIconSet
{
    private static readonly Lazy<Loaded> Set = new(Load);

    /// <summary>The icons in the order the editor offers them.</summary>
    public static IReadOnlyList<ButtonIcon> All => Set.Value.Icons;

    /// <summary>The icons' grid: a path's coordinates run from 0 to this.</summary>
    public static int Grid => Set.Value.Grid;

    /// <summary>The stroke's width, in grid units.</summary>
    public static double Stroke => Set.Value.Stroke;

    public static ButtonIcon? Find(string? id) => id is not null && Set.Value.ById.TryGetValue(id, out var icon) ? icon : null;

    public static bool IsIcon(string? id) => Find(id) is not null;

    /// <summary>The icon a button of <paramref name="kind"/> shows when the owner chose none (and an app has no icon of its own).</summary>
    public static string DefaultFor(ButtonKind kind) => Set.Value.Defaults[kind];

    private static Loaded Load()
    {
        using var stream = typeof(ButtonIconSet).Assembly.GetManifestResourceStream("Companion.ButtonIcons.json")
            ?? throw new InvalidOperationException("The button icons are missing from Companion.Core.");
        using var json = JsonDocument.Parse(stream);
        var root = json.RootElement;
        var icons = new List<ButtonIcon>();
        var byId = new Dictionary<string, ButtonIcon>(StringComparer.Ordinal);
        foreach (var item in root.GetProperty("icons").EnumerateArray())
        {
            var icon = new ButtonIcon(item.GetProperty("id").GetString()!, item.GetProperty("name").GetString()!, item.GetProperty("path").GetString()!);
            if (!ButtonIcon.IsId(icon.Id) || !byId.TryAdd(icon.Id, icon))
            {
                throw new InvalidOperationException($"The button icon id '{icon.Id}' is not valid or appears twice.");
            }

            icons.Add(icon);
        }

        var defaults = new Dictionary<ButtonKind, string>();
        foreach (var entry in root.GetProperty("defaults").EnumerateObject())
        {
            if (ButtonRules.KindOf(entry.Name) is not { } kind || entry.Value.GetString() is not { } id || !byId.ContainsKey(id))
            {
                throw new InvalidOperationException($"The default button icon for '{entry.Name}' is not one of the icons.");
            }

            defaults[kind] = id;
        }

        if (defaults.Count != Enum.GetValues<ButtonKind>().Length)
        {
            throw new InvalidOperationException("Every kind of button needs a default icon.");
        }

        return new Loaded(icons, byId, defaults, root.GetProperty("grid").GetInt32(), root.GetProperty("stroke").GetDouble());
    }

    private sealed record Loaded(
        IReadOnlyList<ButtonIcon> Icons, IReadOnlyDictionary<string, ButtonIcon> ById, IReadOnlyDictionary<ButtonKind, string> Defaults, int Grid, double Stroke);
}

/// <summary>One of the icons: its id (what a button keeps and the phone receives), its name for people, and its outline.</summary>
public sealed record ButtonIcon(string Id, string Name, string Path)
{
    /// <summary>The longest id, in characters.</summary>
    public const int MaxIdLength = 16;

    private IReadOnlyList<IconFigure>? _figures;

    /// <summary>The outline as lines and curves, for drawing it on the PC.</summary>
    public IReadOnlyList<IconFigure> Figures => _figures ??= IconPath.Parse(Path);

    /// <summary>Lowercase letters and hyphens, starting with a letter, at most <see cref="MaxIdLength"/> characters.</summary>
    public static bool IsId(string? id) =>
        id is { Length: >= 1 and <= MaxIdLength } && char.IsAsciiLetterLower(id[0]) && id.All(c => char.IsAsciiLetterLower(c) || c == '-');
}

public readonly record struct IconPoint(double X, double Y);

/// <summary>A straight line (<see cref="IsLine"/>) or a cubic Bézier curve, from where the previous one ended to <see cref="End"/>.</summary>
public readonly record struct IconSegment(bool IsLine, IconPoint Control1, IconPoint Control2, IconPoint End)
{
    public static IconSegment Line(IconPoint end) => new(true, end, end, end);

    public static IconSegment Cubic(IconPoint control1, IconPoint control2, IconPoint end) => new(false, control1, control2, end);
}

/// <summary>One stroke of an icon: where it starts, its lines and curves, and whether it closes back to the start.</summary>
public sealed record IconFigure(IconPoint Start, IReadOnlyList<IconSegment> Segments, bool Closed);

/// <summary>
/// Reads an SVG path (M L H V C S Q T A Z, absolute or relative) into lines and cubic curves: quadratic curves become cubic
/// ones and arcs become cubic curves of at most a quarter turn each, as the SVG specification's implementation notes describe,
/// so the PC draws exactly what the phone's browser draws.
/// </summary>
public static class IconPath
{
    public static IReadOnlyList<IconFigure> Parse(string path)
    {
        var figures = new List<IconFigure>();
        var segments = new List<IconSegment>();
        var reader = new PathReader(path);
        IconPoint start = default, current = default;
        IconPoint? cubicControl = null, quadControl = null; // The last control point, reflected by S and T.
        var command = '\0';
        var open = false;

        void Finish(bool closed)
        {
            if (open)
            {
                figures.Add(new IconFigure(start, [.. segments], closed));
            }

            segments.Clear();
            open = false;
        }

        void Begin()
        {
            if (!open)
            {
                start = current; // After Z, the next stroke starts where that one did.
                open = true;
            }
        }

        while (reader.More())
        {
            if (reader.TryCommand(out var next))
            {
                command = next;
            }
            else if (command is '\0' or 'Z' or 'z')
            {
                throw new FormatException("A path's numbers must follow a command.");
            }

            var origin = char.IsLower(command) ? current : new IconPoint(0, 0);
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    Finish(closed: false);
                    current = reader.Point(origin);
                    Begin();
                    command = char.IsLower(command) ? 'l' : 'L'; // More pairs after a move are lines.
                    cubicControl = quadControl = null;
                    continue;
                case 'L':
                    Begin();
                    current = reader.Point(origin);
                    segments.Add(IconSegment.Line(current));
                    cubicControl = quadControl = null;
                    break;
                case 'H':
                    Begin();
                    current = new IconPoint(origin.X + reader.Number(), current.Y);
                    segments.Add(IconSegment.Line(current));
                    cubicControl = quadControl = null;
                    break;
                case 'V':
                    Begin();
                    current = new IconPoint(current.X, (char.IsLower(command) ? current.Y : 0) + reader.Number());
                    segments.Add(IconSegment.Line(current));
                    cubicControl = quadControl = null;
                    break;
                case 'C':
                {
                    Begin();
                    var c1 = reader.Point(origin);
                    var c2 = reader.Point(origin);
                    current = reader.Point(origin);
                    segments.Add(IconSegment.Cubic(c1, c2, current));
                    cubicControl = c2;
                    quadControl = null;
                    break;
                }

                case 'S':
                {
                    Begin();
                    var c1 = cubicControl is { } previous ? Reflect(previous, current) : current;
                    var c2 = reader.Point(origin);
                    current = reader.Point(origin);
                    segments.Add(IconSegment.Cubic(c1, c2, current));
                    cubicControl = c2;
                    quadControl = null;
                    break;
                }

                case 'Q':
                {
                    Begin();
                    var control = reader.Point(origin);
                    var end = reader.Point(origin);
                    segments.Add(Quadratic(current, control, end));
                    current = end;
                    quadControl = control;
                    cubicControl = null;
                    break;
                }

                case 'T':
                {
                    Begin();
                    var control = quadControl is { } previous ? Reflect(previous, current) : current;
                    var end = reader.Point(origin);
                    segments.Add(Quadratic(current, control, end));
                    current = end;
                    quadControl = control;
                    cubicControl = null;
                    break;
                }

                case 'A':
                {
                    Begin();
                    var rx = reader.Number();
                    var ry = reader.Number();
                    var rotation = reader.Number();
                    var large = reader.Flag();
                    var sweep = reader.Flag();
                    var end = reader.Point(origin);
                    Arc(segments, current, end, rx, ry, rotation, large, sweep);
                    current = end;
                    cubicControl = quadControl = null;
                    break;
                }

                case 'Z':
                    Finish(closed: true);
                    current = start;
                    cubicControl = quadControl = null;
                    break;
            }
        }

        Finish(closed: false);
        return figures;
    }

    private static IconPoint Reflect(IconPoint control, IconPoint about) => new((2 * about.X) - control.X, (2 * about.Y) - control.Y);

    private static IconSegment Quadratic(IconPoint from, IconPoint control, IconPoint to) => IconSegment.Cubic(
        new IconPoint(from.X + (2.0 / 3 * (control.X - from.X)), from.Y + (2.0 / 3 * (control.Y - from.Y))),
        new IconPoint(to.X + (2.0 / 3 * (control.X - to.X)), to.Y + (2.0 / 3 * (control.Y - to.Y))),
        to);

    /// <summary>An elliptical arc as cubic curves (SVG 1.1, appendix F.6.5: from the endpoints to the center).</summary>
    private static void Arc(List<IconSegment> segments, IconPoint from, IconPoint to, double rx, double ry, double degrees, bool large, bool sweep)
    {
        if (from == to)
        {
            return;
        }

        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if (rx == 0 || ry == 0)
        {
            segments.Add(IconSegment.Line(to));
            return;
        }

        var phi = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Cos(phi), Math.Sin(phi));
        var dx = (from.X - to.X) / 2;
        var dy = (from.Y - to.Y) / 2;
        var x1 = (cos * dx) + (sin * dy);
        var y1 = (-sin * dx) + (cos * dy);

        // Radii too small for the endpoints grow just enough.
        var lambda = (x1 * x1 / (rx * rx)) + (y1 * y1 / (ry * ry));
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        var numerator = (rx * rx * ry * ry) - (rx * rx * y1 * y1) - (ry * ry * x1 * x1);
        var denominator = (rx * rx * y1 * y1) + (ry * ry * x1 * x1);
        var coefficient = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, numerator / denominator));
        var cx1 = coefficient * (rx * y1 / ry);
        var cy1 = coefficient * -(ry * x1 / rx);
        var cx = (cos * cx1) - (sin * cy1) + ((from.X + to.X) / 2);
        var cy = (sin * cx1) + (cos * cy1) + ((from.Y + to.Y) / 2);

        var startAngle = Angle(1, 0, (x1 - cx1) / rx, (y1 - cy1) / ry);
        var delta = Angle((x1 - cx1) / rx, (y1 - cy1) / ry, (-x1 - cx1) / rx, (-y1 - cy1) / ry);
        if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }
        else if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }

        var pieces = Math.Max(1, (int)Math.Ceiling((Math.Abs(delta) / (Math.PI / 2)) - 1e-9));
        var step = delta / pieces;
        var k = 4.0 / 3 * Math.Tan(step / 4);
        var angle = startAngle;
        for (var i = 0; i < pieces; i++)
        {
            var next = angle + step;
            var p0 = Point(angle);
            var p3 = i == pieces - 1 ? to : Point(next);
            var d0 = Tangent(angle);
            var d3 = Tangent(next);
            segments.Add(IconSegment.Cubic(
                new IconPoint(p0.X + (k * d0.X), p0.Y + (k * d0.Y)),
                new IconPoint(p3.X - (k * d3.X), p3.Y - (k * d3.Y)),
                p3));
            angle = next;
        }

        IconPoint Point(double t) => new(
            cx + (rx * cos * Math.Cos(t)) - (ry * sin * Math.Sin(t)),
            cy + (rx * sin * Math.Cos(t)) + (ry * cos * Math.Sin(t)));

        IconPoint Tangent(double t) => new(
            (-rx * cos * Math.Sin(t)) - (ry * sin * Math.Cos(t)),
            (-rx * sin * Math.Sin(t)) + (ry * cos * Math.Cos(t)));

        static double Angle(double ux, double uy, double vx, double vy) => Math.Atan2((ux * vy) - (uy * vx), (ux * vx) + (uy * vy));
    }

    private sealed class PathReader(string text)
    {
        private int _at;

        public bool More()
        {
            Skip();
            return _at < text.Length;
        }

        public bool TryCommand(out char command)
        {
            Skip();
            if (_at < text.Length && char.IsAsciiLetter(text[_at]))
            {
                command = text[_at++];
                return "MmLlHhVvCcSsQqTtAaZz".Contains(command, StringComparison.Ordinal)
                    ? true
                    : throw new FormatException($"'{command}' is not a path command.");
            }

            command = '\0';
            return false;
        }

        public IconPoint Point(IconPoint origin)
        {
            var x = Number();
            var y = Number();
            return new IconPoint(origin.X + x, origin.Y + y);
        }

        public double Number()
        {
            Skip();
            var begin = _at;
            if (_at < text.Length && text[_at] is '+' or '-')
            {
                _at++;
            }

            var digits = Digits();
            if (_at < text.Length && text[_at] == '.')
            {
                _at++;
                digits |= Digits();
            }

            if (!digits)
            {
                throw new FormatException("A path expected a number.");
            }

            if (_at < text.Length && text[_at] is 'e' or 'E')
            {
                var mark = _at++;
                if (_at < text.Length && text[_at] is '+' or '-')
                {
                    _at++;
                }

                if (!Digits())
                {
                    _at = mark;
                }
            }

            return double.Parse(text.AsSpan(begin, _at - begin), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <summary>An arc's flag: one character, 0 or 1 (SVG lets flags run together, "a1 1 0 01 2 2").</summary>
        public bool Flag()
        {
            Skip();
            return _at < text.Length && text[_at] is '0' or '1'
                ? text[_at++] == '1'
                : throw new FormatException("A path expected an arc flag, 0 or 1.");
        }

        private bool Digits()
        {
            var begin = _at;
            while (_at < text.Length && char.IsAsciiDigit(text[_at]))
            {
                _at++;
            }

            return _at > begin;
        }

        private void Skip()
        {
            while (_at < text.Length && (char.IsWhiteSpace(text[_at]) || text[_at] == ','))
            {
                _at++;
            }
        }
    }
}
