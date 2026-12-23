using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Modal.Core.Settings;
using Modal.UI.Controls;

namespace Modal.Controls;

/// <summary>
/// The easter egg for clicking Home over and over (see LauncherShell): Modal's logo hops and spins, a shower of little
/// Modal blocks tumbles down over the page and bounces once, and a note says "There's no place like home". On Halloween
/// a flock of bats flaps up and away instead, and at Christmas it snows. About three seconds, then it takes itself off; made only when it plays.
/// With reduced motion, just the note.
/// </summary>
public sealed class HomeEgg : Panel
{
    private const double Length = 3.3;

    private readonly Rain _rain;
    private readonly Border _note;
    private readonly Control? _logo;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>When it's over (the host removes it).</summary>
    public event Action? Finished;

    public HomeEgg(Season? season, Control? logo, IBrush noteBackground, IBrush noteText)
    {
        IsHitTestVisible = false;
        _logo = Motion.IsEnabled ? logo : null;
        _rain = new Rain(this, season, noteBackground);
        Children.Add(_rain);
        _note = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 56, 0, 0),
            Padding = new Thickness(16, 8),
            CornerRadius = new CornerRadius(14),
            Background = noteBackground,
            Opacity = 0,
            Child = new TextBlock
            {
                Text = season switch
                {
                    Season.Halloween => "Boo! There's no place like home.",
                    Season.Christmas => "There's no place like home for the holidays.",
                    _ => "There's no place like home.",
                },
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                Foreground = noteText,
            },
        };
        Children.Add(_note);
    }

    private double Elapsed => _clock.Elapsed.TotalSeconds;

    private bool _done;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _clock.Restart();
        Next();
    }

    private void Next()
    {
        if (TopLevel.GetTopLevel(this) is { } top) top.RequestAnimationFrame(_ => Tick());
        else Finish();
    }

    private void Finish()
    {
        if (_done) return;
        _done = true;
        if (_logo is not null) _logo.RenderTransform = null;
        Finished?.Invoke();
    }

    /// <summary>One frame (between renders, never in one): the note and the logo follow the clock, the rain moves on.</summary>
    private void Tick()
    {
        if (_done) return;
        var t = Elapsed;
        _note.Opacity = t < 0.25 ? t / 0.25 : t > Length - 0.5 ? Math.Max(0, (Length - t) / 0.5) : 1;
        _note.RenderTransform = new TranslateTransform(0, (1 - Math.Min(1, t / 0.25)) * -8);
        if (_logo is not null)
        {
            const double spin = 0.9;
            if (t < spin)
            {
                var k = t / spin;
                var eased = 1 - Math.Pow(1 - k, 3);
                var hop = Math.Sin(Math.PI * k) * -10;
                _logo.RenderTransform = new TransformGroup
                {
                    Children = { new RotateTransform(360 * eased), new TranslateTransform(0, hop) },
                };
            }
            else _logo.RenderTransform = null;
        }
        if (t >= Length)
        {
            Finish();
            return;
        }
        _rain.InvalidateVisual();
        Next();
    }

    /// <summary>The falling blocks (or the bats, or the snow), drawn in code; the egg asks it to draw each frame.</summary>
    private sealed class Rain : Control
    {
        private sealed class Drop
        {
            public double X, Y, Vx, Vy, Angle, Spin, Size, Delay, Flap;
            public bool Bounced;
        }

        private readonly HomeEgg _egg;
        private readonly bool _halloween;
        private readonly bool _christmas;
        private readonly IPen _snow;
        private readonly List<Drop> _drops = new();
        private double _last;
        private bool _seeded;

        public Rain(HomeEgg egg, Season? season, IBrush snow)
        {
            _egg = egg;
            _halloween = season == Season.Halloween;
            _christmas = season == Season.Christmas;
            _snow = new Pen(snow, 0.17, lineCap: PenLineCap.Round);
            IsHitTestVisible = false;
        }

        private void Seed(Size size)
        {
            _seeded = true;
            if (!Motion.IsEnabled) return;
            var random = new Random();
            if (_christmas)
            {
                // Snow starts spread out above the page, and falls slowly enough to see its shape.
                for (var i = 0; i < 40; i++)
                    _drops.Add(new Drop
                    {
                        X = random.NextDouble() * size.Width, Y = -20 - random.NextDouble() * size.Height * 0.6,
                        Vy = size.Height * (0.3 + random.NextDouble() * 0.2), Spin = (random.NextDouble() * 2 - 1) * 60,
                        Size = 6 + random.NextDouble() * 8, Flap = random.NextDouble() * 6,
                    });
                return;
            }
            var count = _halloween ? 18 : 42;
            for (var i = 0; i < count; i++)
                _drops.Add(_halloween
                    ? new Drop
                    {
                        // Bats rise from the bottom and flap off up and to the side.
                        X = random.NextDouble() * size.Width, Y = size.Height + 20 + random.NextDouble() * 60,
                        Vx = (random.NextDouble() < 0.5 ? -1 : 1) * (60 + random.NextDouble() * 120),
                        Vy = -(220 + random.NextDouble() * 180), Size = 1.2 + random.NextDouble() * 1.4,
                        Delay = random.NextDouble() * 0.9, Flap = random.NextDouble() * 6,
                    }
                    : new Drop
                    {
                        X = random.NextDouble() * size.Width, Y = -30 - random.NextDouble() * 120,
                        Vx = (random.NextDouble() * 2 - 1) * 40, Vy = 120 + random.NextDouble() * 220,
                        Spin = (random.NextDouble() * 2 - 1) * 320, Size = 12 + random.NextDouble() * 14,
                        Delay = random.NextDouble() * 0.8,
                    });
        }

        public override void Render(DrawingContext context)
        {
            var size = Bounds.Size;
            if (!_seeded && size.Width > 0) Seed(size);
            var t = _egg.Elapsed;
            var dt = Math.Clamp(t - _last, 0, 0.05);
            _last = t;
            var fade = t > Length - 0.6 ? Math.Max(0, (Length - t) / 0.6) : 1;

            using (context.PushOpacity(fade))
                foreach (var d in _drops)
                {
                    if (t < d.Delay) continue;
                    if (_halloween)
                    {
                        d.X += d.Vx * dt;
                        d.Y += d.Vy * dt;
                        d.Flap += dt * 14;
                        DrawBat(context, new Point(d.X, d.Y), d.Size, Math.Sin(d.Flap));
                        continue;
                    }
                    if (_christmas)
                    {
                        d.Flap += dt * 1.6;
                        d.X += Math.Sin(d.Flap) * 24 * dt;
                        d.Y += d.Vy * dt;
                        d.Angle += d.Spin * dt;
                        DrawFlake(context, new Point(d.X, d.Y), d.Size, d.Angle);
                        continue;
                    }
                    d.Vy += 900 * dt;
                    d.X += d.Vx * dt;
                    d.Y += d.Vy * dt;
                    d.Angle += d.Spin * dt;
                    var floor = size.Height - d.Size;
                    if (d.Y > floor && !d.Bounced)
                    {
                        d.Y = floor;
                        d.Vy = -d.Vy * 0.45;
                        d.Spin *= 0.5;
                        d.Bounced = true;
                    }
                    DrawCube(context, new Point(d.X, d.Y), d.Size, d.Angle);
                }
        }

        private static readonly IBrush Top = new ImmutableSolidColorBrush(Color.Parse("#FFFFFF"));
        private static readonly IBrush Left = new ImmutableSolidColorBrush(Color.Parse("#7AD3FF"));
        private static readonly IBrush Right = new ImmutableSolidColorBrush(Color.Parse("#2389C9"));
        private static readonly IBrush BatInk = new ImmutableSolidColorBrush(Color.Parse("#2A1A3A"));
        private static readonly IPen BatEdge = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#99FF8A2B")), 0.6);

        private static readonly Geometry TopFace = Geometry.Parse("M0,-1 L0.866,-0.5 L0,0 L-0.866,-0.5 Z");
        private static readonly Geometry LeftFace = Geometry.Parse("M-0.866,-0.5 L0,0 L0,1 L-0.866,0.5 Z");
        private static readonly Geometry RightFace = Geometry.Parse("M0,0 L0.866,-0.5 L0.866,0.5 L0,1 Z");

        private static void DrawCube(DrawingContext context, Point at, double size, double angle)
        {
            using var _ = context.PushTransform(Matrix.CreateScale(size / 2, size / 2)
                                                * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(at.X, at.Y));
            context.DrawGeometry(Top, null, TopFace);
            context.DrawGeometry(Left, null, LeftFace);
            context.DrawGeometry(Right, null, RightFace);
        }

        private void DrawFlake(DrawingContext context, Point at, double size, double angle)
        {
            using var _ = context.PushTransform(Matrix.CreateScale(size, size) * Matrix.CreateRotation(angle * Math.PI / 180)
                                                * Matrix.CreateTranslation(at.X, at.Y));
            context.DrawGeometry(null, _snow, ChristmasArt.Flake);
        }

        /// <summary>A bat (the sidebar's, from HalloweenArt), its wings beating with <paramref name="beat"/> (-1 to 1).</summary>
        private static void DrawBat(DrawingContext context, Point at, double scale, double beat)
        {
            var lift = 0.45 + 0.55 * Math.Abs(beat);
            using var _ = context.PushTransform(Matrix.CreateTranslation(-12, -10) * Matrix.CreateScale(scale * 1.3, scale * 1.3 * lift)
                                                * Matrix.CreateTranslation(at.X, at.Y));
            context.DrawGeometry(BatInk, BatEdge, HalloweenArt.Bat);
        }
    }
}
