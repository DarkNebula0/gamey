using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using static Gamey.App.Controls.Motion;

namespace Gamey.App.Controls;

/// <summary>The pictures that explain Gamey. The first four are the introduction, the others go with the steps of the setup.</summary>
public enum StoryScene { Welcome, Boxes, Button, Path, Storage, Parts, Engine, Steam, Party }

/// <summary>
/// Draws one small animated picture. Everything in it is drawn by hand: no files, sharp at any size. The words next to it say
/// the same, so nothing is lost for somebody who can't see it.
/// </summary>
public sealed class Story : MotionView
{
    public static readonly StyledProperty<StoryScene> SceneProperty = AvaloniaProperty.Register<Story, StoryScene>(nameof(Scene));
    /// <summary>What the scene is about: the engine's progress, the parts that are there (one bit each), 1 for an external drive, 1 for signed in.</summary>
    public static readonly StyledProperty<double> AmountProperty = AvaloniaProperty.Register<Story, double>(nameof(Amount));

    public StoryScene Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public double Amount { get => GetValue(AmountProperty); set => SetValue(AmountProperty, value); }

    static Story() => AffectsRender<Story>(SceneProperty, AmountProperty);

    /// <summary>Follows <see cref="Amount"/> softly.</summary>
    private double _amount = double.NaN;
    private readonly double[] _part = [double.NaN, double.NaN, double.NaN];
    private double Shown => Moves && !double.IsNaN(_amount) ? _amount : Amount;
    private double PartShown(int i) => Moves && !double.IsNaN(_part[i]) ? _part[i] : Has(i) ? 1 : 0;
    private bool Has(int i) => ((int)Amount >> i & 1) == 1;

    /// <summary>The setup can stay open for the whole engine build, which needs the processor more.</summary>
    protected override int Rate => Scene > StoryScene.Path ? 30 : 60;
    protected override double Still => Scene switch { StoryScene.Welcome => 2.05, StoryScene.Boxes => 1.5, StoryScene.Button => 1.95, StoryScene.Path => 6, StoryScene.Storage => 2.3, StoryScene.Party => 1.4, _ => 3 };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty) Restart();
    }

    protected override void OnStep(double s)
    {
        _amount = double.IsNaN(_amount) ? Amount : Mix(_amount, Amount, Math.Min(1, s * 5));
        for (var i = 0; i < 3; i++) _part[i] = double.IsNaN(_part[i]) ? (Has(i) ? 1 : 0) : Math.Clamp(_part[i] + (Has(i) ? s : -s) / .7, 0, 1);
    }

    private static Size Canvas(StoryScene s) => s switch { StoryScene.Welcome or StoryScene.Boxes or StoryScene.Button => new(760, 330), StoryScene.Path => new(760, 270), _ => new(260, 220) };

    public override void Render(DrawingContext g)
    {
        var size = Canvas(Scene);
        var k = Math.Min(Bounds.Width / size.Width, Bounds.Height / size.Height);
        if (k <= 0 || double.IsNaN(k)) return;
        using var fit = g.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation((Bounds.Width - size.Width * k) / 2, (Bounds.Height - size.Height * k) / 2));
        var t = Time;
        switch (Scene)
        {
            case StoryScene.Welcome: Welcome(g, t, !Moves); break;
            case StoryScene.Boxes: Boxes(g, t); break;
            case StoryScene.Button: OneButton(g, t); break;
            case StoryScene.Path: using (g.PushTransform(Matrix.CreateTranslation(0, 78))) Way(g, t); break;
            case StoryScene.Storage: Storage(g, t); break;
            case StoryScene.Parts: Parts(g, t); break;
            case StoryScene.Engine: Engine(g, t); break;
            case StoryScene.Steam: Steam(g, t); break;
            case StoryScene.Party: Party(g, t); break;
        }
    }

    // ================================================================ what the pictures are made of

    private static readonly Color Violet = Color.Parse("#6d5ff2"), Lilac = Color.Parse("#c3bcff"), Orange = Color.Parse("#f0a06a"), Green = Color.Parse("#9deeb4"), Amber = Color.Parse("#ffcf87"), Night = Color.Parse("#17131f");
    private static readonly IBrush White = Brushes.White, NightInk = new SolidColorBrush(Night), GreenInk = new SolidColorBrush(Green);
    private static readonly BoxShadows Lift = BoxShadows.Parse("0 14 34 0 #70000000"), TileLight = BoxShadows.Parse("inset 0 1 0 0 #73ffffff, 0 8 18 0 #60000000");
    private static readonly IBrush Glass = Vertical("#4a4458", "#2a2636"), Metal = Vertical("#d9d6e6", "#8f8aa3"), Bright = Vertical("#7d70ff", "#4f41d4");
    private static readonly IPen Rim = new Pen(Vertical("#99ffffff", "#33ffffff"), 1);

    private static IBrush Vertical(string top, string bottom) => new LinearGradientBrush
    {
        StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Color.Parse(top), 0), new(Color.Parse(bottom), 1) },
    };
    private static IBrush Fill(Color c, double opacity = 1) => new SolidColorBrush(c, opacity);
    private static Pen Line(Color c, double width, double opacity = 1) => new(new SolidColorBrush(c, opacity), width, null, PenLineCap.Round, PenLineJoin.Round);
    private static Rect Around(double x, double y, double w, double h) => new(x - w / 2, y - h / 2, w, h);
    private static void Slab(DrawingContext g, Rect r, double radius, IBrush? fill, IPen? pen = null, BoxShadows shadow = default) => g.DrawRectangle(fill, pen, new RoundedRect(r, radius), shadow);
    private static void Disc(DrawingContext g, double x, double y, double r, IBrush? fill, IPen? pen = null) => g.DrawEllipse(fill, pen, new Point(x, y), r, r);

    /// <summary>A soft light around a point.</summary>
    private static void Shine(DrawingContext g, double x, double y, double r, Color c, double strength)
    {
        if (strength <= 0) return;
        Disc(g, x, y, r, new RadialGradientBrush { RadiusX = new(.5, RelativeUnit.Relative), RadiusY = new(.5, RelativeUnit.Relative), GradientStops = { new(new Color((byte)(255 * Math.Min(1, strength)), c.R, c.G, c.B), 0), new(new Color(0, c.R, c.G, c.B), 1) } });
    }

    /// <summary>Six made-up games: a colour and a sign, drawn in a square of 24.</summary>
    private static readonly (Color Top, Color Bottom, Geometry? Fill, Geometry? Stroke)[] Games =
    [
        (Color.Parse("#e0655f"), Color.Parse("#8f2736"), Geometry.Parse("M20.500 3.500L20 8L11.800 15.200L8.800 12.200L16 4ZM7.600 12.400L11.600 16.400L10.200 17.800L8.600 17L5.600 20.400L3.600 18.400L7 15.400L6.200 13.800Z"), null),
        (Color.Parse("#66b06a"), Color.Parse("#27673f"), Geometry.Parse("F0M3 13L5 8.300Q5.600 7 7 7H17Q18.400 7 19 8.300L21 13V18.200H18.200V16.600H5.800V18.200H3ZM6.400 12.200H17.600L16.500 9H7.500Z"), null),
        (Color.Parse("#7f8ff0"), Color.Parse("#3a3f9e"), Geometry.Parse("M12 6.200A5.800 5.800 0 1 0 12 17.800A5.800 5.800 0 1 0 12 6.200Z"), Geometry.Parse("M6.800 15.200C2.500 18 2 19.800 3.600 19.900C6 20 13 16 17.600 11.600C21 8.200 22.300 5 20.800 4.500C19.800 4.200 18 5.100 16.300 6.400")),
        (Color.Parse("#edae4e"), Color.Parse("#a35b16"), null, Geometry.Parse("M12 5.500A6.500 6.500 0 1 0 12 18.500A6.500 6.500 0 1 0 12 5.500M12 2.800V8.400M12 15.600V21.200M2.800 12H8.400M15.600 12H21.200")),
        (Color.Parse("#c07be0"), Color.Parse("#63308f"), Geometry.Parse("M12 2.500L14.300 9.700L21.500 12L14.300 14.300L12 21.500L9.700 14.300L2.500 12L9.700 9.700Z"), null),
        (Color.Parse("#4fb3c9"), Color.Parse("#1d5f7d"), Geometry.Parse("F0M5 20.500V11A7 7 0 0 1 19 11V20.500L16.700 18.600L14.300 20.500L12 18.600L9.700 20.500L7.300 18.600ZM9.500 9.200A1.300 1.500 0 1 0 9.500 12.200A1.300 1.500 0 1 0 9.500 9.200ZM14.500 9.200A1.300 1.500 0 1 0 14.500 12.200A1.300 1.500 0 1 0 14.500 9.200Z"), null),
    ];

    private static void Game(DrawingContext g, int kind, double x, double y, double size, double turn = 0, double opacity = 1)
    {
        if (size < 1 || opacity <= 0) return;
        var (top, bottom, fill, stroke) = Games[kind % Games.Length];
        using var _ = g.PushOpacity(opacity);
        using var at = g.PushTransform(Matrix.CreateRotation(turn) * Matrix.CreateTranslation(x, y));
        var paint = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(top, 0), new(bottom, 1) } };
        Slab(g, Around(0, 0, size, size), size * .26, paint, null, TileLight);
        var k = size * .66 / 24;
        using var sign = g.PushTransform(Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(k, k));
        if (fill is not null) g.DrawGeometry(White, null, fill);
        if (stroke is not null) g.DrawGeometry(null, Line(Colors.White, 1.900), stroke);
    }

    private static readonly Geometry Hills = Geometry.Parse("M0 62L22 44L40 56L64 34L88 58L110 42L134 60L156 46L180 64L200 62L222 44L240 56L264 34L288 58L310 42L334 60L356 46L380 64L400 62V100H0Z");
    private static readonly Geometry Ground = Geometry.Parse("M0 78L30 68L70 80L110 66L150 79L200 78L230 68L270 80L310 66L350 79L400 78V100H0Z");

    /// <summary>A tiny game that is being played: a landscape going by, in the colours of game number <paramref name="kind"/>.</summary>
    private static void Playing(DrawingContext g, Rect r, double radius, int kind, double t, double light = 1)
    {
        var (top, bottom, _, _) = Games[kind % Games.Length];
        using var clip = g.PushClip(new RoundedRect(r, radius));
        g.FillRectangle(NightInk, r);
        using var _o = g.PushOpacity(light);
        g.FillRectangle(new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(bottom, 0), new(top, .8), new(Orange, 1) } }, r);
        var k = Math.Max(r.Width / 160, r.Height / 100);
        using var move = g.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(r.X, r.Bottom - 100 * k));
        Shine(g, 118, 36, 42, Colors.White, .45);
        Disc(g, 118, 36, 13, Fill(Color.Parse("#fff3dc")));
        using (g.PushTransform(Matrix.CreateTranslation(-(t * 9 % 200), 0))) g.DrawGeometry(Fill(bottom, .9), null, Hills);
        using (g.PushTransform(Matrix.CreateTranslation(-(t * 26 % 200), 0))) g.DrawGeometry(Fill(Night, .92), null, Ground);
    }

    private static readonly Geometry CheckSign = Geometry.Parse("M-5 .5L-1.500 4L5.500 -4");
    private static void Check(DrawingContext g, double x, double y, double r, double drawn = 1)
    {
        if (drawn <= 0) return;
        using var at = g.PushTransform(Matrix.CreateScale(Spring(drawn) * r / 11, Spring(drawn) * r / 11) * Matrix.CreateTranslation(x, y));
        Disc(g, 0, 0, 11, GreenInk);
        g.DrawGeometry(null, Line(Night, 2.300), CheckSign);
    }

    private static readonly Geometry Arrow = Geometry.Parse("M0 0V17.500L4.300 13.700L7 20L10 18.700L7.300 12.600H13Z");
    private static void Pointer(DrawingContext g, double x, double y, double size)
    {
        using var at = g.PushTransform(Matrix.CreateScale(size, size) * Matrix.CreateTranslation(x, y));
        g.DrawGeometry(White, new Pen(NightInk, 1.500, null, PenLineCap.Round, PenLineJoin.Round), Arrow);
    }

    private static void Word(DrawingContext g, string text, double x, double y, double size, double opacity = 1)
    {
        var line = new TextLayout(text, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, Fill(Colors.White, opacity), letterSpacing: size * .035);
        line.Draw(g, new Point(x - line.Width / 2, y - line.Height / 2));
    }

    private static readonly double[] StarX = [40, 118, 232, 330, 420, 512, 600, 706, 86, 280, 660, 470], StarY = [60, 24, 40, 16, 30, 22, 52, 34, 200, 300, 230, 292];
    private static void Stars(DrawingContext g, double t)
    {
        for (var i = 0; i < StarX.Length; i++) Disc(g, StarX[i], StarY[i], 1.300 + i % 3 * .5, Fill(Colors.White, .25 + .25 * Math.Sin(t * 1.300 + i * 1.700)));
    }

    /// <summary>A line that is drawn up to a share of its length.</summary>
    private static void Trail(DrawingContext g, IReadOnlyList<Point> points, IPen pen, double upTo)
    {
        var last = upTo * (points.Count - 1);
        if (last <= 0) return;
        var shape = new StreamGeometry();
        using (var s = shape.Open())
        {
            s.BeginFigure(points[0], false);
            for (var i = 0; i < points.Count - 1 && i < last; i++) s.LineTo(Mix(points[i], points[i + 1], Math.Min(1, last - i)));
            s.EndFigure(false);
        }
        g.DrawGeometry(null, pen, shape);
    }

    // ================================================================ the introduction

    /// <summary>Games fly into a Mac, which starts to play them.</summary>
    private static void Welcome(DrawingContext g, double t, bool still)
    {
        const double round = 11;
        Stars(g, t);
        var cycle = t < 1.200 ? 0 : (int)((t - 1.200) / round);
        var c = t - cycle * round;
        var up = Out(Part(t, 0, .9));
        using var rise = g.PushTransform(Matrix.CreateTranslation(0, (1 - up) * 26));
        using var show = g.PushOpacity(up);
        var glow = still ? 1 : Smooth(Part(c, 3.600, .9)) * (1 - Smooth(Part(c, 9.900, .8)));   // a still picture shows both: the games around and one being played
        Shine(g, 380, 158, 300, Violet, .22 + .4 * glow);

        var screen = new Rect(238, 48, 284, 178);
        Slab(g, screen.Inflate(9), 17, Fill(Color.Parse("#0d0b13")), Rim, Lift);
        Playing(g, screen, 9, cycle + 1, t, .28 + .72 * glow);
        if (glow > 0)
        {
            using var o = g.PushOpacity(glow);                                        // the game's own little signs
            Slab(g, new(252, 61, 74, 7), 3.500, Fill(Colors.Black, .4));
            Slab(g, new(252, 61, 74 * (.72 + .12 * Math.Sin(t * 1.900)), 7), 3.500, GreenInk);
            for (var i = 0; i < 3; i++) Disc(g, 482 + i * 13, 65, 4, Fill(Amber, i < 2 || Math.Sin(t * 2) > 0 ? 1 : .35));
        }
        g.DrawGeometry(Metal, null, Geometry.Parse("M190 238H570L580 247Q581 253 572 253H188Q179 253 180 247Z"));
        Slab(g, new(346, 238, 68, 5), 2.500, Fill(Color.Parse("#6f6a82")));

        var gate = new Point(380, 140);
        Point[] places = [new(92, 82), new(148, 176), new(66, 250), new(668, 82), new(612, 176), new(694, 250)];
        for (var i = 0; i < places.Length; i++)
        {
            var from = places[i] + new Vector(i < 3 ? -190 : 190, 30);
            var arrive = cycle == 0 ? Spring(Part(t, .25 + i * .12, .8)) : Spring(Part(c, 1.200 + i * .1, .7));
            var home = cycle == 0 ? Mix(from, places[i], arrive) : Mix(gate, places[i], arrive);
            home += new Vector(0, Math.Sin(t * 1.200 + i * 1.300) * 6);
            var go = Part(c, 2.300 + i * .2, .75);
            var into = go * go;
            var p = Mix(home, gate, into) - new Vector(0, Math.Sin(go * Math.PI) * 46);
            var size = Mix(62, 10, into) * (cycle == 0 ? 1 : Math.Max(.05, arrive));
            Game(g, i, p.X, p.Y, size, Math.Sin(t * .9 + i) * .07 + into * (i < 3 ? 1 : -1) * .7, 1 - Part(go, .82, .18));
        }
    }

    /// <summary>Three games in boxes of their own. One breaks and is put right again; the others don't even notice.</summary>
    private static void Boxes(DrawingContext g, double t)
    {
        Stars(g, t);
        var c = t % 10;
        for (var i = 0; i < 3; i++)
        {
            var up = Spring(Part(t, .1 + i * .15, .7));
            var middle = i == 1;
            var broken = middle ? Smooth(Part(c, 2.600, .4)) * (1 - Smooth(Part(c, 6.400, .5))) : 0;
            var shake = middle ? Math.Sin(c * 46) * 5 * (1 - Part(c, 2.600, .8)) * (c > 2.600 ? 1 : 0) : 0;
            var x = 150 + i * 230 + shake;
            var y = 158 + (1 - up) * 60 + Math.Sin(t * 1.100 + i * 1.400) * 4 * (1 - broken);
            using var o = g.PushOpacity(Math.Min(1, up));
            Shine(g, x, y, 140, broken > .5 ? Amber : Games[i * 2].Top, .26);
            var box = Around(x, y, 188, 196);
            Slab(g, box, 24, Glass, Rim, Lift);
            for (var d = 0; d < 3; d++) Disc(g, box.X + 20 + d * 12, box.Y + 18, 3.500, Fill(Colors.White, .3));
            var view = new Rect(box.X + 12, box.Y + 34, 164, 114);
            Playing(g, view, 13, i * 2, middle && broken > 0 ? 2.600 : t + i * 3, 1 - .72 * broken);
            Game(g, i * 2, x, view.Center.Y, 58, 0, 1 - .45 * broken);
            Slab(g, new(box.X + 14, box.Bottom - 32, 84, 8), 4, Fill(Colors.White, .32));
            Slab(g, new(box.X + 14, box.Bottom - 19, 52, 6), 3, Fill(Colors.White, .18));

            if (broken > 0)
            {
                var turning = Part(c, 4.300, 2.100);
                var at = view.Center;
                using var _ = g.PushOpacity(broken);
                Disc(g, at.X, at.Y, 29, Fill(Night, .82));
                if (turning <= 0) { g.DrawLine(Line(Amber, 6), new(at.X, at.Y - 13), new(at.X, at.Y + 3)); Disc(g, at.X, at.Y + 14, 3.600, Fill(Amber)); }
                else Round(g, at, 14, -Math.PI / 2 + Smooth(turning) * Math.PI * 4, Lilac);
            }
            var fine = !middle ? Part(t, 1 + i * .15, .4) : c < 2.600 ? Part(t, 1.150, .4) : Part(c, 6.700, .45);
            if (middle && c > 6.700) Disc(g, box.Right - 26, box.Bottom - 25, 13 + 34 * Out(Part(c, 6.700, .9)), null, Line(Green, 2.500, .8 * (1 - Part(c, 6.700, .9))));
            Check(g, box.Right - 26, box.Bottom - 25, 13, fine);
        }
    }

    /// <summary>The round arrow of "start again".</summary>
    private static void Round(DrawingContext g, Point at, double r, double angle, Color c)
    {
        using var turn = g.PushTransform(Matrix.CreateRotation(angle) * Matrix.CreateTranslation(at.X, at.Y));
        var pen = Line(c, 4.500);
        Arc(g, pen, 0, 0, r, .6, Math.PI * 1.600);
        g.DrawLine(pen, new(Math.Cos(.6) * r, Math.Sin(.6) * r), new(Math.Cos(.6) * r + 9, Math.Sin(.6) * r + 1));
        g.DrawLine(pen, new(Math.Cos(.6) * r, Math.Sin(.6) * r), new(Math.Cos(.6) * r - 1, Math.Sin(.6) * r + 9));
    }

    private static void Arc(DrawingContext g, IPen pen, double x, double y, double r, double from, double sweep)
    {
        if (sweep <= .001) return;
        var shape = new StreamGeometry();
        using (var s = shape.Open())
        {
            s.BeginFigure(new(x + Math.Cos(from) * r, y + Math.Sin(from) * r), false);
            var left = Math.Min(sweep, Math.PI * 2 - .0001);
            for (var a = from; left > 0; left -= Math.PI / 2) { a += Math.Min(left, Math.PI / 2); s.ArcTo(new(x + Math.Cos(a) * r, y + Math.Sin(a) * r), new(r, r), 0, false, SweepDirection.Clockwise); }
            s.EndFigure(false);
        }
        g.DrawGeometry(null, pen, shape);
    }

    /// <summary>A click on Install, a moment of work, a click on Play, and the game fills the picture.</summary>
    private static void OneButton(DrawingContext g, double t)
    {
        Stars(g, t);
        const double round = 11.500;
        var c = t % round;
        var leave = Smooth(Part(c, round - .5, .5));
        var up = Spring(Part(c, 0, .7));
        using var o = g.PushOpacity(Math.Min(1, up) * (1 - leave));
        Shine(g, 380, 165, 330, Violet, .32);
        var card = Around(380, 165 + (1 - up) * 40, 470, 250);
        Slab(g, card, 28, Glass, Rim, Lift);
        Playing(g, new(card.X + 14, card.Y + 14, card.Width - 28, 118), 17, 0, 2, .5);
        Game(g, 0, card.X + 66, card.Y + 178, 66);
        Slab(g, new(card.X + 116, card.Y + 157, 130, 13), 6.500, Fill(Colors.White, .85));

        var working = Part(c, 2.500, 2.400);
        string[] says = ["Gets ready", "Downloads", "Sets up"];
        var stage = Math.Min(2, (int)(working * 3));
        if (working is > 0 and < 1)
        {
            Slab(g, new(card.X + 116, card.Y + 184, 130, 8), 4, Fill(Colors.White, .16));
            Slab(g, new(card.X + 116, card.Y + 184, Math.Max(8, 130 * working), 8), 4, Fill(Lilac));
        }
        else Slab(g, new(card.X + 116, card.Y + 184, 92, 8), 4, working >= 1 ? GreenInk : Fill(Colors.White, .3));

        double click1 = 2.100, click2 = 6.200;
        var press = Math.Max(Bump(c, click1), Bump(c, click2));
        var button = new Point(card.Right - 88, card.Y + 178);
        using (g.PushTransform(Matrix.CreateScale(1 - .07 * press, 1 - .07 * press) * Matrix.CreateTranslation(button.X, button.Y)))
        {
            var busy = working is > 0 and < 1;
            if (working >= 1) Shine(g, 0, 0, 96, Violet, .5 + .2 * Math.Sin(t * 4));
            Slab(g, Around(0, 0, 124, 50), 25, busy ? Fill(Colors.White, .14) : Bright, Rim);
            Word(g, busy ? says[stage] : working >= 1 ? "Play" : "Install", 0, 0, busy ? 14 : 18, busy ? .8 : 1);
        }
        foreach (var at in new[] { click1, click2 }) if (c > at) Disc(g, button.X, button.Y, 20 + 70 * Out(Part(c, at, .6)), null, Line(Lilac, 3, .8 * (1 - Part(c, at, .6))));

        var full = Smooth(Part(c, click2 + .35, .8));
        if (full > 0)
        {
            var small = Around(button.X, button.Y, 124, 50);
            var big = new Rect(100, 6, 560, 318);
            var r = new Rect(Mix(small.TopLeft, big.TopLeft, full), Mix(small.BottomRight, big.BottomRight, full));
            Slab(g, r, 22, NightInk, null, Lift);
            Playing(g, r, 22, 0, t, Math.Min(1, full * 1.500));
            Slab(g, r, 22, null, Rim);
            Game(g, 0, r.Center.X, r.Center.Y - 14 + Math.Sin(t * 2.200) * 5, 84 * full, Math.Sin(t * 1.700) * .06);
        }
        var hand = c < click1 + .3 ? Mix(new Point(690, 320), button, Smooth(Part(c, 1, .95))) : Mix(button, new Point(600, 262), Smooth(Part(c, 2.700, .6)));
        if (c > 5) hand = Mix(new Point(600, 262), button, Smooth(Part(c, 5.300, .75)));
        using (g.PushOpacity(Part(c, .8, .3) * (1 - Part(c, click2 + .4, .3)))) Pointer(g, hand.X, hand.Y, 1.700);

        static double Bump(double c, double at) => Math.Sin(Part(c, at - .08, .34) * Math.PI);
    }

    private static readonly Geometry DriveSign = Geometry.Parse("M-15 -9H15A5 5 0 0 1 20 -4V4A5 5 0 0 1 15 9H-15A5 5 0 0 1 -20 4V-4A5 5 0 0 1 -15 -9ZM-13 1H-2M12 1H12.100"),
        BlocksSign = Geometry.Parse("M-16 2H-1V17H-16ZM1 2H16V17H1ZM-7.500 -15H7.500V0H-7.500Z"),
        KeySign = Geometry.Parse("M-10 -7A7 7 0 1 0 -10 7A7 7 0 1 0 -10 -7M-3 0H18M18 0V7M11 0V6"),
        PlaySign = Geometry.Parse("M-6 -9.500L10 0L-6 9.500Z");

    /// <summary>The four steps of the setup on one way, and a light that walks it.</summary>
    private static void Way(DrawingContext g, double t)
    {
        double[] xs = [95, 285, 475, 665], ys = [112, 92, 112, 92];
        var line = new List<Point>();
        for (var i = 0; i <= 90; i++) { var x = 95 + 570 * i / 90.0; line.Add(new(x, 102 + 10 * Math.Cos((x - 95) / 190 * Math.PI))); }
        var walked = Smooth(Part(t, .7, 4.200));
        Trail(g, line, Line(Colors.White, 3, .16), 1);
        Trail(g, line, Line(Lilac, 4), walked);
        var at = line[(int)(walked * 90)];
        if (walked < 1) { Shine(g, at.X, at.Y, 34, Lilac, .9); Disc(g, at.X, at.Y, 6, White); }
        else
        {
            var again = (t - 5) % 3.500 / 2.200;                                       // now and then a spark runs along
            if (again is > 0 and < 1) { var p = line[(int)(Smooth(again) * 90)]; Shine(g, p.X, p.Y, 26, Colors.White, .8); }
        }
        for (var i = 0; i < 4; i++)
        {
            var show = Spring(Part(t, .1 + i * .12, .6));
            var lit = Part(t, .75 + i * 1.360, .5);
            var pulse = 1 + .1 * Math.Sin(lit * Math.PI);
            using var place = g.PushTransform(Matrix.CreateScale(show * pulse, show * pulse) * Matrix.CreateTranslation(xs[i], ys[i]));
            Shine(g, 0, 0, 92, i == 2 ? Orange : Violet, .5 * lit);
            Disc(g, 0, 0, 44, NightInk);
            Disc(g, 0, 0, 44, Glass, Rim);
            if (lit > 0) using (g.PushOpacity(lit)) Disc(g, 0, 0, 44, Bright, Rim);
            var pen = Line(Colors.White, 2.600, .6 + .4 * lit);
            if (i == 2) using (g.PushTransform(Matrix.CreateRotation(lit > 0 ? t * .8 : 0))) g.DrawGeometry(null, pen, Gear(20, 14.500, 8));
            if (i == 2) Disc(g, 0, 0, 5.500, null, pen);
            else g.DrawGeometry(null, pen, i switch { 0 => DriveSign, 1 => BlocksSign, _ => KeySign });
        }
    }

    // ================================================================ next to the steps of the setup

    /// <summary>Games drop into the place that is picked: this Mac, or a drive at its side.</summary>
    private void Storage(DrawingContext g, double t)
    {
        var drive = Shown;
        Shine(g, 130, 130, 130, Violet, .5);
        using (g.PushOpacity(1 - drive))
        {
            Slab(g, new(70, 98, 120, 78), 10, Fill(Color.Parse("#0d0b13")), Rim, Lift);
            Playing(g, new(76, 104, 108, 66), 6, 2, t, .55);
            Slab(g, new(48, 180, 164, 9), 4.500, Metal);
        }
        using (g.PushOpacity(drive))
        {
            Slab(g, new(56, 128, 148, 58), 18, Metal, Rim, Lift);
            Slab(g, new(56, 160, 148, 26), 13, Fill(Color.Parse("#6f6a82"), .5));
            Slab(g, new(74, 134, 112, 5), 2.500, Fill(Night, .5));
            Disc(g, 186, 172, 4, Fill(Green, .55 + .45 * Math.Sin(t * 7)));
        }
        var end = Mix(108, 134, drive);
        using var above = g.PushClip(new Rect(0, 0, 260, end + 4));
        for (var i = 0; i < 3; i++)
        {
            var p = (t / 3.300 + i / 3.0) % 1;
            var fall = Smooth(Part(p, .45, .4));
            Game(g, (int)(t / 3.300 + i / 3.0) + i * 2, 130 + Math.Sin(i * 2.100) * 58 * (1 - fall), Mix(40, end + 30, fall) + Math.Sin(t * 2 + i) * 3 * (1 - fall), Mix(44, 30, fall) * Spring(Part(p, 0, .2)), Math.Sin(t + i) * .1);
        }
    }

    private static readonly Geometry HammerSign = Geometry.Parse("M-9 -8H4L9 -3V-1H4V-3H-9ZM-3 -3H1V11H-3Z"), ChipSign = Geometry.Parse("M-6 -6H6V6H-6ZM-3 -10V-6M3 -10V-6M-3 6V10M3 6V10M-10 -3H-6M-10 3H-6M6 -3H10M6 3H10"), BrushSign = Geometry.Parse("M-10 -8H10V6H-10ZM-10 2L-4 -3L1 2L4 -1L10 4M-4 10H4");

    /// <summary>Three parts that click into each other. One that is there shines, a missing one is only an outline.</summary>
    private void Parts(DrawingContext g, double t)
    {
        Shine(g, 130, 118, 130, Violet, .5);
        (Geometry Sign, Color Top, Color Bottom)[] parts = [(HammerSign, Color.Parse("#8a7dff"), Color.Parse("#4f41d4")), (ChipSign, Color.Parse("#f0a878"), Color.Parse("#a8502c")), (BrushSign, Color.Parse("#6fd0b0"), Color.Parse("#227a62"))];
        var next = Enumerable.Range(0, 3).FirstOrDefault(i => !Has(i), -1);
        for (var i = 0; i < 3; i++)
        {
            var there = PartShown(i);
            var y = 172 - i * 54.0;                                                    // the first one is at the bottom
            var wait = Around(130, y, 150, 48);
            Slab(g, wait, 13, Fill(Colors.White, .05), new Pen(Fill(Colors.White, i == next ? .5 + .4 * Math.Sin(t * 3) : .35), 1.800, new DashStyle([4, 4], i == next ? -t * 4 : 0), PenLineCap.Round));
            g.DrawGeometryAt(null, Line(Colors.White, 1.900, .4), parts[i].Sign, 130, y);
            if (there <= 0) continue;
            var land = Spring(there);
            using var o = g.PushOpacity(Math.Min(1, there * 2));
            var at = y - (1 - land) * 60 + (there >= 1 ? Math.Sin(t * 1.500 + i * .8) * 1.200 : 0);
            var paint = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(parts[i].Top, 0), new(parts[i].Bottom, 1) } };
            Slab(g, Around(130 - 26, at - 25, 22, 10), 4, Fill(parts[i].Top));             // the studs the next part sits on
            Slab(g, Around(130 + 26, at - 25, 22, 10), 4, Fill(parts[i].Top));
            Slab(g, Around(130, at, 150, 48), 13, paint, Rim, BoxShadows.Parse("inset 0 1.5 0 0 #59ffffff, 0 3 8 0 #50000000"));
            g.DrawGeometryAt(null, Line(Colors.White, 2.200), parts[i].Sign, 130, at);
        }
        for (var i = 0; i < 3; i++) Check(g, 197, 172 - i * 54.0, 9, Part(PartShown(i), .7, .3));
    }

    private static readonly Dictionary<(double, double, int), Geometry> Gears = new();
    private static Geometry Gear(double outer, double inner, int teeth)
    {
        if (Gears.TryGetValue((outer, inner, teeth), out var known)) return known;
        var shape = new StreamGeometry();
        using (var s = shape.Open())
        {
            for (var i = 0; i < teeth; i++)
            {
                double A(double part) => (i + part) / teeth * Math.PI * 2;
                Point P(double part, double r) => new(Math.Cos(A(part)) * r, Math.Sin(A(part)) * r);
                if (i == 0) s.BeginFigure(P(0, inner), true); else s.LineTo(P(0, inner));
                s.LineTo(P(.12, outer)); s.LineTo(P(.42, outer)); s.LineTo(P(.54, inner));
            }
            s.EndFigure(true);
        }
        return Gears[(outer, inner, teeth)] = shape;
    }

    /// <summary>Wheels that turn while the engine is built, inside a ring that fills up.</summary>
    private void Engine(DrawingContext g, double t)
    {
        var done = Shown;
        var ready = Amount >= 1;
        Shine(g, 130, 110, 135, ready ? Green : Violet, .45 + .1 * Math.Sin(t * 2));
        Disc(g, 130, 110, 92, null, Line(Colors.White, 9, .14));
        Arc(g, Line(ready ? Green : Lilac, 9), 130, 110, 92, -Math.PI / 2, Math.PI * 2 * done);
        var head = -Math.PI / 2 + Math.PI * 2 * done;
        if (!ready && done > .01) Shine(g, 130 + Math.Cos(head) * 92, 110 + Math.Sin(head) * 92, 22, Colors.White, .8);
        using (g.PushClip(new EllipseGeometry(Around(130, 110, 170, 170)).Rect))
        {
            Wheel(114, 120, 44, 34, 12, t * .7, Violet, Color.Parse("#4336b8"));
            Wheel(168, 82, 26, 18.500, 8, -t * .7 * 12 / 8 + .2, Orange, Color.Parse("#a3512b"));
        }
        if (ready) Check(g, 130, 110, 30, Moves ? Part(t, .2, .5) : 1);

        void Wheel(double x, double y, double outer, double inner, int teeth, double turn, Color top, Color bottom)
        {
            using var at = g.PushTransform(Matrix.CreateRotation(turn) * Matrix.CreateTranslation(x, y));
            var paint = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(top, 0), new(bottom, 1) } };
            g.DrawGeometry(paint, Line(Colors.White, 1, .45), Gear(outer, inner, teeth));
            Disc(g, 0, 0, inner * .45, NightInk, Line(Colors.White, 1, .3));
        }
    }

    /// <summary>One key, and a light that runs from it to every game.</summary>
    private void Steam(DrawingContext g, double t)
    {
        Shine(g, 130, 60, 110, Color.Parse("#5fb0d8"), .6);
        double[] xs = [44, 101, 159, 216];
        for (var i = 0; i < 4; i++)
        {
            var line = new List<Point>();
            for (var n = 0; n <= 16; n++) { var p = n / 16.0; line.Add(new(Mix(130, xs[i], Smooth(p)), Mix(92, 164, p))); }
            Trail(g, line, Line(Colors.White, 2, .22), 1);
            var run = (t * .55 + i * .23) % 1;
            var spot = line[(int)(run * 16)];
            Shine(g, spot.X, spot.Y, 15, Shown > .5 ? Green : Color.Parse("#8fd0f0"), 1);
            var glad = Math.Sin(Part(run, .86, .14) * Math.PI) * 4;
            Game(g, i + 2, xs[i], 186 - glad, 44 + glad);
        }
        Disc(g, 130, 60, 42 + 2 * Math.Sin(t * 2), null, Line(Colors.White, 1.500, .25));
        Disc(g, 130, 60, 36, Vertical("#3d86b5", "#1b4666"), Rim);
        g.DrawGeometryAt(null, Line(Colors.White, 3.400), KeySign, 128, 58);
        if (Amount >= 1) Check(g, 159, 86, 12, Moves ? Part(t, .4, .5) : 1);
    }

    /// <summary>It is done: a tick, and paper flies.</summary>
    private static void Party(DrawingContext g, double t)
    {
        Shine(g, 130, 108, 135, Green, .5);
        Color[] colours = [Lilac, Orange, Green, Amber, Color.Parse("#8fd0f0"), Color.Parse("#e88fb8")];
        for (var i = 0; i < 34; i++)
        {
            var c = t - .25;
            if (c < 0) break;
            var angle = i * 2.399;                                                     // the golden angle spreads them evenly
            var speed = 70 + i * 37 % 80;
            var life = c % 5;
            var x = 130 + Math.Cos(angle) * speed * Out(Math.Min(1, life / 1.200));
            var y = 108 + Math.Sin(angle) * speed * .8 * Out(Math.Min(1, life / 1.200)) + 13 * life * life;
            using var o = g.PushOpacity(1 - Part(life, 2.600, 1.200));
            using var at = g.PushTransform(Matrix.CreateRotation(life * (2 + i % 4)) * Matrix.CreateTranslation(x, y));
            Slab(g, Around(0, 0, 8, 4.500), 1.500, Fill(colours[i % colours.Length]));
        }
        Disc(g, 130, 108, 50 + 60 * Out(Part(t, .1, .9)), null, Line(Green, 4, .7 * (1 - Part(t, .1, .9))));
        Check(g, 130, 108, 46, Part(t, 0, .6));
    }
}

internal static class DrawingExtensions
{
    public static void DrawGeometryAt(this DrawingContext g, IBrush? fill, IPen? pen, Geometry shape, double x, double y)
    {
        using var at = g.PushTransform(Matrix.CreateTranslation(x, y));
        g.DrawGeometry(fill, pen, shape);
    }
}
