using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Modal.Core.Skins;

namespace Modal.Controls;

/// <summary>The parts of a player, for hiding some (to paint the sides they cover).</summary>
[Flags]
public enum BodyParts
{
    None = 0,
    Head = 1,
    Body = 2,
    RightArm = 4,
    LeftArm = 8,
    RightLeg = 16,
    LeftLeg = 32,
}

/// <summary>
/// A Minecraft player drawn in 3D from a skin texture: drag to turn it around (and tilt it a little), double-click
/// to reset. The outer layer sits slightly raised as in game, the cape hangs at the back, and pixels stay sharp.
/// <para>
/// Uses an orthographic projection, under which every box face maps exactly onto an affine transform of its
/// texture rectangle, so each face is a transformed, pixel-sharp image. Boxes are drawn back to front; faces
/// pointing away are skipped. <see cref="SkinRig"/> puts the boxes in place, and <see cref="SkinWalk"/> has the walk.
/// </para>
/// </summary>
public partial class SkinViewer3D : Control
{
    public static readonly StyledProperty<Bitmap?> TextureProperty =
        AvaloniaProperty.Register<SkinViewer3D, Bitmap?>(nameof(Texture));

    public static readonly StyledProperty<SkinModel> ModelProperty =
        AvaloniaProperty.Register<SkinViewer3D, SkinModel>(nameof(Model));

    public static readonly StyledProperty<bool> ShowOverlayProperty =
        AvaloniaProperty.Register<SkinViewer3D, bool>(nameof(ShowOverlay), true);

    public static readonly StyledProperty<Bitmap?> CapeProperty =
        AvaloniaProperty.Register<SkinViewer3D, Bitmap?>(nameof(Cape));

    /// <summary>Turns the figure to show its back (animated).</summary>
    public static readonly StyledProperty<bool> ShowBackProperty =
        AvaloniaProperty.Register<SkinViewer3D, bool>(nameof(ShowBack));

    /// <summary>Whether it can be turned with the mouse (off for small thumbnails).</summary>
    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<SkinViewer3D, bool>(nameof(IsInteractive), true);

    /// <summary>The resting angle around the vertical axis, in degrees (0 = facing the viewer).</summary>
    public static readonly StyledProperty<double> RestingYawProperty =
        AvaloniaProperty.Register<SkinViewer3D, double>(nameof(RestingYaw), -28);

    /// <summary>Bump to redraw after the texture's pixels changed in place (the editor does this).</summary>
    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<SkinViewer3D, int>(nameof(Revision));

    /// <summary>Parts left out of the drawing (and so out of painting): the editor hides them to reach what they cover.</summary>
    public static readonly StyledProperty<BodyParts> HiddenPartsProperty =
        AvaloniaProperty.Register<SkinViewer3D, BodyParts>(nameof(HiddenParts));

    public BodyParts HiddenParts { get => GetValue(HiddenPartsProperty); set => SetValue(HiddenPartsProperty, value); }

    /// <summary>The mouse wheel zooms in and out (0.6–3×); double-click goes back to the usual size.</summary>
    public static readonly StyledProperty<bool> CanZoomProperty =
        AvaloniaProperty.Register<SkinViewer3D, bool>(nameof(CanZoom));

    public bool CanZoom { get => GetValue(CanZoomProperty); set => SetValue(CanZoomProperty, value); }

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _walkFrameRequested;
    private double _lastWalkFrame;

    private const double RestingPitch = 12;
    private const double TurnMs = 520;

    private double _yaw, _pitch = RestingPitch;
    private double _fromYaw, _toYaw;
    private readonly Stopwatch _turn = new();
    private bool _frameRequested;
    private Point? _dragFrom;

    /// <summary>Magnification on top of the fitted size (the editor zooms in to paint details).</summary>
    protected double ViewZoom { get; private set; } = 1;

    /// <summary>Offset of the figure from the centre, in pixels (the editor pans while zoomed in).</summary>
    protected Vector ViewPan { get; private set; }

    /// <summary>A face as drawn in the last frame, in drawing order (back to front): what's under a point.</summary>
    protected readonly record struct DrawnFace(SkinPart Part, TextureRect Rect, Point P00, Point P10, Point P01, bool IsOverlay, bool IsCape);

    /// <summary>The faces drawn in the last frame, back to front.</summary>
    protected List<DrawnFace> DrawnFaces { get; } = new();

    static SkinViewer3D()
    {
        AffectsRender<SkinViewer3D>(TextureProperty, ModelProperty, ShowOverlayProperty, CapeProperty, RevisionProperty, HiddenPartsProperty,
            WalksProperty);
    }

    public SkinViewer3D()
    {
        ClipToBounds = false;
    }

    public Bitmap? Texture { get => GetValue(TextureProperty); set => SetValue(TextureProperty, value); }
    public SkinModel Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public bool ShowOverlay { get => GetValue(ShowOverlayProperty); set => SetValue(ShowOverlayProperty, value); }
    public Bitmap? Cape { get => GetValue(CapeProperty); set => SetValue(CapeProperty, value); }
    public bool ShowBack { get => GetValue(ShowBackProperty); set => SetValue(ShowBackProperty, value); }
    public bool IsInteractive { get => GetValue(IsInteractiveProperty); set => SetValue(IsInteractiveProperty, value); }
    public double RestingYaw { get => GetValue(RestingYawProperty); set => SetValue(RestingYawProperty, value); }
    public int Revision { get => GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _yaw = RestingYaw + (ShowBack ? 180 : 0);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StandStill();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowBackProperty) TurnTo(_yaw + 180);
        else if (change.Property == RestingYawProperty) _yaw = RestingYaw + (ShowBack ? 180 : 0);
        else if (change.Property == IsInteractiveProperty) Cursor = IsInteractive ? new Cursor(StandardCursorType.SizeWestEast) : null;
    }

    // ------------------------------------------------------------ drawing

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0) return;

        // An invisible backdrop: the space around the figure takes the mouse too (dragging there turns it, and the
        // editor's right-click there brings hidden parts back). Without it, clicks there would fall through.
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, width, height));

        var pose = CurrentPose();

        // Fits the figure at any angle: up to ~20 px wide (arms plus a turned head, or a stride) and 33 tall.
        var scale = Math.Min(width / 22, height / 38) * ViewZoom;
        var center = new Point(width / 2, height / 2 + 2 * scale) + ViewPan;
        DrawnFaces.Clear();

        var texture = Texture;
        var yaw = _yaw * Math.PI / 180;
        var pitch = _pitch * Math.PI / 180;
        var (sinY, cosY, sinP, cosP) = (Math.Sin(yaw), Math.Cos(yaw), Math.Sin(pitch), Math.Cos(pitch));

        // Model space → screen: turn around the vertical axis, tilt towards the viewer, then scale (y down).
        Point Project(Vec3 p)
        {
            var x = p.X * cosY + p.Z * sinY;
            var z = -p.X * sinY + p.Z * cosY;
            return new Point(center.X + x * scale, center.Y - ((p.Y - 16) * cosP - z * sinP) * scale);
        }
        var towards = new Vec3(-sinY * cosP, sinP, cosY * cosP); // the viewer's side
        var across = new Vec3(cosY, 0, sinY);
        var upwards = new Vec3(sinY * sinP, cosP, -cosY * sinP);

        if (texture is null || texture.PixelSize.Width < 64)
        {
            DrawShadow(context, new Point(center.X, center.Y + 16.5 * scale), scale, 1);
            return;
        }
        var t = texture.PixelSize.Width / 64.0; // HD skins are multiples of 64
        var legacy = texture.PixelSize.Height * 2 == texture.PixelSize.Width;
        var cape = Cape is { PixelSize.Width: >= 22 } capeTexture ? capeTexture : null;
        var pieces = SkinRig.Build(pose, Model, legacy, ShowOverlay, cape is not null, HiddenParts);

        // Under the figure, and darker under each foot that's down as it walks.
        DrawShadow(context, Project(new(pose[Joint.Step], -0.5, 0)), scale, 1);
        if (_striding > 0)
            foreach (var foot in pieces.Where(p => p.Of is BodyParts.RightLeg or BodyParts.LeftLeg && p.Base.HasBottom))
            {
                var sole = foot.At.Apply(new((foot.Base.Min.X + foot.Base.Max.X) / 2, foot.Base.Min.Y, 0));
                DrawShadow(context, Project(new(sole.X, -0.3, sole.Z)), scale * 0.52, _striding * 0.8 / (1 + Math.Max(0, sole.Y - 0.5) * 0.9));
            }

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            foreach (var piece in SkinRig.BackToFront(pieces, towards))
                foreach (var box in piece.Outer is { } outer ? new[] { piece.Base, outer } : new[] { piece.Base })
                {
                    var image = box.IsCape ? cape! : texture;
                    var scaleT = box.IsCape ? cape!.PixelSize.Width / 64.0 : t;
                    foreach (var (rect, p00, p10, p01, normal) in Faces(box))
                    {
                        var n = piece.At.Turn(normal);
                        var facing = Vec3.Dot(n, towards);
                        if (facing <= 0.001) continue; // facing away
                        var a = Project(piece.At.Apply(p00));
                        var b = Project(piece.At.Apply(p10));
                        var c = Project(piece.At.Apply(p01));
                        DrawFace(context, image, rect, scaleT, a, b, c, box.Part.IsOverlay ? null : Shade(Vec3.Dot(n, across), Vec3.Dot(n, upwards), facing));
                        DrawnFaces.Add(new DrawnFace(box.Part, rect, a, b, c, box.Part.IsOverlay, box.IsCape));
                    }
                }
        }

        RenderOverlay(context);
        if (IsMoving) RequestWalkFrame();
    }

    private static readonly IBrush[] Shadows = Enumerable.Range(0, 57).Select(a => (IBrush)new ImmutableSolidColorBrush(Color.FromArgb((byte)a, 0, 0, 0))).ToArray();

    private static void DrawShadow(DrawingContext context, Point at, double scale, double strength)
        => context.DrawEllipse(Shadows[(int)Math.Round(56 * strength)], null, at, 6.5 * scale, 1.6 * scale);

    /// <summary>Asks for the next moment of the walk: about 60 a second, and half that behind another window (a game, say).</summary>
    private void RequestWalkFrame()
    {
        if (_walkFrameRequested || !IsEffectivelyVisible || !Modal.UI.Controls.AnimationPause.MayContinue(this)) return;
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        _walkFrameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _walkFrameRequested = false;
            var now = _clock.Elapsed.TotalSeconds;
            if (now - _lastWalkFrame < (top is Window { IsActive: false } ? 1 / 32.0 : 1 / 75.0) - 0.001)
            {
                RequestWalkFrame();
                return;
            }
            _lastWalkFrame = now;
            InvalidateVisual();
        });
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!CanZoom || !IsInteractive || e.Handled) return;
        // Just closer or further: around the middle, so scrolling never moves the figure or the view about.
        ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), Math.Pow(1.12, e.Delta.Y));
        e.Handled = true;
    }

    /// <summary>Which body part a box belongs to (the outer layer goes with the part it covers).</summary>
    protected static BodyParts PartOf(string name) => name switch
    {
        "Head" or "Hat" => BodyParts.Head,
        "Body" or "Jacket" => BodyParts.Body,
        "Right arm" or "Right sleeve" => BodyParts.RightArm,
        "Left arm" or "Left sleeve" => BodyParts.LeftArm,
        "Right leg" or "Right trouser" => BodyParts.RightLeg,
        "Left leg" or "Left trouser" => BodyParts.LeftLeg,
        _ => BodyParts.None,
    };

    /// <summary>Drawn on top of the figure (the editor outlines the pixel under the pointer).</summary>
    protected virtual void RenderOverlay(DrawingContext context)
    {
    }

    /// <summary>Turns the figure by a pointer movement (horizontal turns, vertical tilts a little).</summary>
    protected void Turn(Vector delta)
    {
        _turn.Reset();
        _yaw += delta.X * 0.7;
        _pitch = Math.Clamp(_pitch + delta.Y * 0.4, -30, 40);
        InvalidateVisual();
    }

    /// <summary>
    /// Zooms by <paramref name="factor"/>, keeping the point under the cursor in place: 1–5× in the editor (to paint
    /// details), 0.6–3× where <see cref="CanZoom"/> is on (just to look closer).
    /// </summary>
    protected void ZoomAt(Point point, double factor)
    {
        var zoom = CanZoom ? Math.Clamp(ViewZoom * factor, 0.6, 3) : Math.Clamp(ViewZoom * factor, 1, 5);
        // Same centre as Render uses: the middle, lowered by 2 model pixels (which scale with the zoom).
        var fit = Math.Min(Bounds.Width / 22, Bounds.Height / 38);
        Point Center(double z, Vector pan) => new Point(Bounds.Width / 2, Bounds.Height / 2 + 2 * fit * z) + pan;
        var offset = point - Center(ViewZoom, ViewPan);
        ViewPan = ClampPan(point - Center(zoom, default) - offset * (zoom / ViewZoom));
        ViewZoom = zoom;
        InvalidateVisual();
    }

    /// <summary>Moves the figure around, at any zoom (it never goes entirely out of view).</summary>
    protected void PanBy(Vector delta)
    {
        ViewPan = ClampPan(ViewPan + delta);
        InvalidateVisual();
    }

    private Vector ClampPan(Vector pan)
    {
        var limitX = Bounds.Width / 2 * Math.Max(1, ViewZoom * 0.9);
        var limitY = Bounds.Height / 2 * Math.Max(1, ViewZoom * 0.9);
        return new Vector(Math.Clamp(pan.X, -limitX, limitX), Math.Clamp(pan.Y, -limitY, limitY));
    }

    /// <summary>Back to the resting angle, size and position.</summary>
    public void ResetView()
    {
        ViewZoom = 1;
        ViewPan = default;
        _pitch = RestingPitch;
        var target = RestingYaw + (ShowBack ? 180 : 0);
        TurnTo(_yaw + ((target - _yaw) % 360 + 540) % 360 - 180);
    }

    /// <summary>Turns the figure by some degrees (animated): positive brings its right side round.</summary>
    public void TurnBy(double degrees) => TurnTo((_turn.IsRunning ? _toYaw : _yaw) + degrees);

    /// <summary>
    /// Turns to look at one side, by the shortest way round: 0 the front, 180 the back, 90 the player's right side,
    /// −90 the left. The tilt goes back to its resting angle.
    /// </summary>
    public void FaceSide(double yaw)
    {
        _pitch = RestingPitch;
        var from = _turn.IsRunning ? _toYaw : _yaw;
        TurnTo(from + ((yaw - from) % 360 + 540) % 360 - 180);
    }

    /// <summary>Tilts the figure up or down a little (keyboard).</summary>
    public void TiltBy(double degrees)
    {
        _pitch = Math.Clamp(_pitch + degrees, -30, 40);
        InvalidateVisual();
    }

    /// <summary>Darkens faces turned away from a light above and to the front-left, for a sense of depth.</summary>
    private static IBrush? Shade(double x, double y, double z)
    {
        var light = Math.Max(0, -0.35 * x + 0.55 * y + 0.76 * z);
        var alpha = (byte)Math.Clamp((1 - (0.62 + 0.38 * light)) * 255, 0, 255);
        return alpha < 4 ? null : new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
    }

    internal static void DrawFace(DrawingContext context, Bitmap image, TextureRect rect, double t, Point p00, Point p10, Point p01, IBrush? shade)
    {
        double w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0) return;
        // Maps the face's texture rectangle (in texture pixels) onto the projected parallelogram.
        var matrix = new Matrix(
            (p10.X - p00.X) / w, (p10.Y - p00.Y) / w,
            (p01.X - p00.X) / h, (p01.Y - p00.Y) / h,
            p00.X, p00.Y);
        const double seam = 0.03; // a hair of overlap hides hairline gaps between faces
        using (context.PushTransform(matrix))
        {
            context.DrawImage(image, new Rect(rect.X * t, rect.Y * t, w * t, h * t), new Rect(-seam, -seam, w + 2 * seam, h + 2 * seam));
            if (shade is not null) context.DrawRectangle(shade, null, new Rect(-seam, -seam, w + 2 * seam, h + 2 * seam));
        }
    }

    /// <summary>
    /// The box's faces with their texture rectangles and three corners each: the texture's top-left, top-right and
    /// bottom-left, as seen from outside the box. Where a limb bends there's no face: the skin has no picture for it.
    /// </summary>
    private static IEnumerable<(TextureRect Rect, Vec3 P00, Vec3 P10, Vec3 P01, Vec3 Normal)> Faces(RigBox b)
    {
        TextureRect Tex(SkinFace face)
        {
            var rect = b.IsCape ? CapeFace(face) : b.Part.Face(face);
            return face is SkinFace.Top or SkinFace.Bottom ? rect : rect with { Y = rect.Y + b.FirstRow, Height = b.Rows };
        }
        // Mirrored (legacy left limbs): the outer and inner sides swap, and every face flips left to right.
        var rightFace = b.Mirrored ? SkinFace.Left : SkinFace.Right;
        var leftFace = b.Mirrored ? SkinFace.Right : SkinFace.Left;

        (TextureRect, Vec3, Vec3, Vec3, Vec3) F(TextureRect rect, Vec3 p00, Vec3 p10, Vec3 p01, Vec3 normal)
            => b.Mirrored ? (rect, p10, p00, p01 + (p10 - p00), normal) : (rect, p00, p10, p01, normal);

        var (x0, y0, z0) = (b.Min.X, b.Min.Y, b.Min.Z);
        var (x1, y1, z1) = (b.Max.X, b.Max.Y, b.Max.Z);
        yield return F(Tex(SkinFace.Front), new(x0, y1, z1), new(x1, y1, z1), new(x0, y0, z1), new(0, 0, 1));
        yield return F(Tex(SkinFace.Back), new(x1, y1, z0), new(x0, y1, z0), new(x1, y0, z0), new(0, 0, -1));
        yield return F(Tex(rightFace), new(x0, y1, z0), new(x0, y1, z1), new(x0, y0, z0), new(-1, 0, 0));
        yield return F(Tex(leftFace), new(x1, y1, z1), new(x1, y1, z0), new(x1, y0, z1), new(1, 0, 0));
        if (b.HasTop) yield return F(Tex(SkinFace.Top), new(x0, y1, z0), new(x1, y1, z0), new(x0, y1, z1), new(0, 1, 0));
        if (b.HasBottom) yield return F(Tex(SkinFace.Bottom), new(x0, y0, z1), new(x1, y0, z1), new(x0, y0, z0), new(0, -1, 0));
    }

    /// <summary>Where each face of the 10×16×1 cape lives on a 64×32 cape texture (its outside faces backwards).</summary>
    internal static TextureRect CapeFace(SkinFace face) => face switch
    {
        SkinFace.Back => new(1, 1, 10, 16),   // the outside, seen from behind
        SkinFace.Front => new(12, 1, 10, 16), // against the player's back
        SkinFace.Right => new(0, 1, 1, 16),
        SkinFace.Left => new(11, 1, 1, 16),
        SkinFace.Top => new(1, 0, 10, 1),
        _ => new(11, 0, 10, 1),
    };

    // ------------------------------------------------------------ turning

    private void TurnTo(double yaw)
    {
        _fromYaw = _yaw;
        _toYaw = yaw;
        _turn.Restart();
        RequestFrame();
    }

    private void RequestFrame()
    {
        if (_frameRequested || TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            if (!_turn.IsRunning) return;
            var k = Math.Min(1, _turn.Elapsed.TotalMilliseconds / TurnMs);
            var eased = 1 - Math.Pow(1 - k, 3);
            _yaw = _fromYaw + (_toYaw - _fromYaw) * eased;
            InvalidateVisual();
            if (k < 1) RequestFrame();
            else _turn.Reset();
        });
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            ResetView(); // back to the resting angle (keeping front or back as chosen)
            e.Handled = true;
            return;
        }
        _turn.Reset();
        _dragFrom = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from) return;
        var point = e.GetPosition(this);
        Turn(point - from);
        _dragFrom = point;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is null) return;
        _dragFrom = null;
        e.Pointer.Capture(null);
    }
}
