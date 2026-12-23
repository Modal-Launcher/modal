using Modal.Core.Skins;

namespace Modal.Controls;

/// <summary>A point in model pixels (y up, feet at 0, the player faces +z).</summary>
internal readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static double Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
}

/// <summary>Where a box went: its three axes (as columns) and how far it moved.</summary>
internal readonly record struct Affine(Vec3 Ax, Vec3 Ay, Vec3 Az, Vec3 Move)
{
    public static readonly Affine Still = new(new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), default);

    public Vec3 Turn(Vec3 v) => new(
        Ax.X * v.X + Ay.X * v.Y + Az.X * v.Z,
        Ax.Y * v.X + Ay.Y * v.Y + Az.Y * v.Z,
        Ax.Z * v.X + Ay.Z * v.Y + Az.Z * v.Z);

    public Vec3 Apply(Vec3 p) => Turn(p) + Move;

    /// <summary>This one first, then <paramref name="next"/>.</summary>
    public Affine Then(Affine next) => new(next.Turn(Ax), next.Turn(Ay), next.Turn(Az), next.Apply(Move));

    private static Affine About(Vec3 pivot, Affine turn) => turn with { Move = pivot - turn.Turn(pivot) };

    /// <summary>Around the x axis: tips what's above the pivot forwards, and swings what hangs below it backwards.</summary>
    public static Affine Tilt(double degrees, Vec3 pivot)
    {
        if (degrees == 0) return Still;
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return About(pivot, new(new(1, 0, 0), new(0, c, s), new(0, -s, c), default));
    }

    /// <summary>Around the y axis: positive turns the face towards the player's left.</summary>
    public static Affine Yaw(double degrees, Vec3 pivot)
    {
        if (degrees == 0) return Still;
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return About(pivot, new(new(c, 0, -s), new(0, 1, 0), new(s, 0, c), default));
    }

    /// <summary>Around the z axis: positive tips what's above the pivot towards the player's right.</summary>
    public static Affine Roll(double degrees, Vec3 pivot)
    {
        if (degrees == 0) return Still;
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return About(pivot, new(new(c, s, 0), new(-s, c, 0), new(0, 0, 1), default));
    }

    public static Affine Shift(double x, double y, double z) => Still with { Move = new(x, y, z) };

    public static Affine Scale(double xz, double y) => new(new(xz, 0, 0), new(0, y, 0), new(0, 0, xz), default);
}

/// <summary>What can move. Angles in degrees, distances in model pixels.</summary>
internal enum Joint
{
    /// <summary>The whole figure, to the player's left.</summary>
    Step,
    /// <summary>Shorter and wider by this much (0.06 is 6%), as when it lands.</summary>
    Squash,
    /// <summary>The legs together, around: positive brings the right one forwards.</summary>
    Hips,
    /// <summary>The upper body: forwards, around, and to the player's right.</summary>
    Lean, Twist, Tip,
    /// <summary>The head: down, to the player's left, and towards the right shoulder.</summary>
    Nod, Look, Cock,
    /// <summary>An arm: forwards and up, out to the side, turned inwards around its own length, and the elbow.</summary>
    RightRaise, RightOut, RightTurn, RightBend,
    LeftRaise, LeftOut, LeftTurn, LeftBend,
    /// <summary>A leg: forwards and up, out to the side, and the knee.</summary>
    RightLeg, RightLegOut, RightKnee,
    LeftLeg, LeftLegOut, LeftKnee,
    /// <summary>The cape: away from the back, then how much further each of its other three strips goes, and to the player's right.</summary>
    Cape, CapeMiddle, CapeLower, CapeHem, CapeSway,
    Count,
}

/// <summary>How every joint is set at one moment.</summary>
internal sealed class SkinPose
{
    private readonly double[] _at = new double[(int)Joint.Count];

    public double this[Joint joint] { get => _at[(int)joint]; set => _at[(int)joint] = value; }

    /// <summary>Standing: the arms slightly away from the body, as in the game's inventory screen.</summary>
    public static SkinPose Standing() => new() { [Joint.RightOut] = 5, [Joint.LeftOut] = 5, [Joint.Cape] = 8 };

    /// <summary>Partway from one pose to another.</summary>
    public static SkinPose Between(SkinPose from, SkinPose to, double k)
    {
        var pose = new SkinPose();
        for (var i = 0; i < pose._at.Length; i++) pose._at[i] = from._at[i] + (to._at[i] - from._at[i]) * k;
        return pose;
    }

}

/// <summary>A box of the figure: which texture rows it has, and where it is.</summary>
internal readonly record struct RigBox(SkinPart Part, Vec3 Min, Vec3 Max, bool Mirrored, bool IsCape, int FirstRow, int Rows, bool HasTop, bool HasBottom);

/// <summary>One rigid piece (a limb, or half a bent one): its own box, the outer layer's over it, and where they are.</summary>
internal sealed class RigPiece
{
    public required BodyParts Of { get; init; }
    public required RigBox Base { get; init; }
    public RigBox? Outer { get; init; }
    public required Affine At { get; set; }
    public bool IsCape => Base.IsCape;
    public Vec3 Middle => At.Apply(new((Base.Min.X + Base.Max.X) / 2, (Base.Min.Y + Base.Max.Y) / 2, (Base.Min.Z + Base.Max.Z) / 2));
    public Vec3 Half => new((Base.Max.X - Base.Min.X) / 2, (Base.Max.Y - Base.Min.Y) / 2, (Base.Max.Z - Base.Min.Z) / 2);

    public IEnumerable<Vec3> Corners()
    {
        var (a, b) = (Base.Min, Base.Max);
        for (var i = 0; i < 8; i++)
            yield return At.Apply(new((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z));
    }
}

/// <summary>Puts the figure together in a pose, and works out what's in front of what.</summary>
internal static class SkinRig
{
    /// <summary>Where the arms and legs bend: halfway, on the texture's sixth row.</summary>
    private const int JointRow = 6;

    private static readonly string[] Limbs = { "Head", "Body", "Right arm", "Left arm", "Right leg", "Left leg" };

    public static List<RigPiece> Build(SkinPose pose, SkinModel model, bool legacy, bool outer, bool cape, BodyParts hidden = BodyParts.None)
    {
        var parts = SkinLayout.Parts(model);
        SkinPart P(string name) => parts.First(p => p.Name == name);
        var arm = model == SkinModel.Slim ? 3 : 4;
        var pieces = new List<RigPiece>(12);

        var waist = new Vec3(0, 12, 0);
        var torso = Affine.Roll(pose[Joint.Tip], waist).Then(Affine.Tilt(pose[Joint.Lean], waist)).Then(Affine.Yaw(pose[Joint.Twist], waist));

        foreach (var name in Limbs)
        {
            var part = name switch
            {
                "Head" => BodyParts.Head,
                "Body" => BodyParts.Body,
                "Right arm" => BodyParts.RightArm,
                "Left arm" => BodyParts.LeftArm,
                "Right leg" => BodyParts.RightLeg,
                _ => BodyParts.LeftLeg,
            };
            var (min, max) = name switch
            {
                "Head" => (new Vec3(-4, 24, -4), new Vec3(4, 32, 4)),
                "Body" => (new Vec3(-4, 12, -2), new Vec3(4, 24, 2)),
                "Right arm" => (new Vec3(-4 - arm, 12, -2), new Vec3(-4, 24, 2)),
                "Left arm" => (new Vec3(4, 12, -2), new Vec3(4 + arm, 24, 2)),
                "Right leg" => (new Vec3(-4, 0, -2), new Vec3(0, 12, 2)),
                _ => (new Vec3(0, 0, -2), new Vec3(4, 12, 2)),
            };
            var middle = (min.X + max.X) / 2;
            var shoulder = new Vec3(middle, 22, 0);
            var hip = new Vec3(middle, 12, 0);
            var neck = new Vec3(0, 24, 0);

            // Raising is forwards, which for something hanging is a tilt back; out is away from the body on either side.
            Affine ArmAt(Joint raise, Joint @out, Joint turn, int side) =>
                Affine.Yaw(-side * pose[turn], shoulder)
                    .Then(Affine.Roll(side * pose[@out], shoulder))
                    .Then(Affine.Tilt(-pose[raise], shoulder))
                    .Then(torso);
            Affine LegAt(Joint raise, Joint @out, int side) =>
                Affine.Roll(side * pose[@out], hip).Then(Affine.Tilt(-pose[raise], hip)).Then(Affine.Yaw(pose[Joint.Hips], waist));

            var (at, bend) = part switch
            {
                BodyParts.Head => (Affine.Roll(pose[Joint.Cock], neck).Then(Affine.Tilt(pose[Joint.Nod], neck)).Then(Affine.Yaw(pose[Joint.Look], neck)).Then(torso), 0.0),
                BodyParts.Body => (torso, 0.0),
                BodyParts.RightArm => (ArmAt(Joint.RightRaise, Joint.RightOut, Joint.RightTurn, -1), pose[Joint.RightBend]),
                BodyParts.LeftArm => (ArmAt(Joint.LeftRaise, Joint.LeftOut, Joint.LeftTurn, 1), pose[Joint.LeftBend]),
                BodyParts.RightLeg => (LegAt(Joint.RightLeg, Joint.RightLegOut, -1), pose[Joint.RightKnee]),
                _ => (LegAt(Joint.LeftLeg, Joint.LeftLegOut, 1), pose[Joint.LeftKnee]),
            };

            // Old skins have no left limbs (the game mirrors the right ones) and no outer layer below the hat.
            var mirrored = legacy && name.StartsWith("Left", StringComparison.Ordinal);
            var own = P(mirrored ? name.Replace("Left", "Right") : name);
            var over = !outer || (legacy && name != "Head") ? null : P(name switch
            {
                "Head" => "Hat",
                "Body" => "Jacket",
                "Right arm" => "Right sleeve",
                "Left arm" => "Left sleeve",
                "Right leg" => "Right trouser",
                _ => "Left trouser",
            });
            var raised = name == "Head" ? 0.5 : 0.25;
            var (outerMin, outerMax) = (min - new Vec3(raised, raised, raised), max + new Vec3(raised, raised, raised));

            RigPiece Piece(double fromY, double toY, int row, int rows, Affine where, bool top, bool bottom) => new()
            {
                Of = part,
                At = where,
                Base = new(own, min with { Y = fromY }, max with { Y = toY }, mirrored, false, row, rows, top, bottom),
                Outer = over is null ? null : new RigBox(over, outerMin with { Y = bottom ? outerMin.Y : fromY },
                    outerMax with { Y = top ? outerMax.Y : toY }, mirrored, false, row, rows, top, bottom),
            };

            if (Math.Abs(bend) < 0.5)
            {
                pieces.Add(Piece(min.Y, max.Y, 0, own.Height, at, true, true));
                continue;
            }
            // Hinged on the side that opens (the kneecap, the back of the elbow), so the halves overlap instead of
            // leaving a gap.
            var isLeg = part is BodyParts.RightLeg or BodyParts.LeftLeg;
            var jointY = max.Y - JointRow;
            var hinge = new Vec3(middle, jointY, isLeg ? max.Z : min.Z);
            pieces.Add(Piece(jointY, max.Y, 0, JointRow, at, true, false));
            pieces.Add(Piece(min.Y, jointY, JointRow, own.Height - JointRow, Affine.Tilt(isLeg ? bend : -bend, hinge).Then(at), false, true));
        }

        if (cape)
        {
            // 10×16×1, hanging from the shoulders. Its inside sits just clear of the jacket layer (2.25 behind the middle).
            // Four strips of four rows, each hinged to the one above on the side that opens, so there's never a gap.
            var at = Affine.Tilt(pose[Joint.Cape], new Vec3(0, 24, -2.55)).Then(Affine.Roll(pose[Joint.CapeSway], new Vec3(0, 24, 0))).Then(torso);
            var bends = new[] { pose[Joint.CapeMiddle], pose[Joint.CapeLower], pose[Joint.CapeHem] };
            var flat = bends.All(b => Math.Abs(b) < 0.05);
            var cloth = new SkinPart("Cape", 0, 0, 10, 16, 1, false);
            for (var strip = 0; strip < (flat ? 1 : 4); strip++)
            {
                var top = 24 - 4 * strip;
                if (strip > 0) at = Affine.Tilt(bends[strip - 1], new Vec3(0, top, bends[strip - 1] > 0 ? -2.55 : -3.55)).Then(at);
                pieces.Add(new RigPiece
                {
                    Of = BodyParts.None,
                    At = at,
                    Base = new(cloth, new(-5, flat ? 8 : top - 4, -3.55), new(5, top, -2.55), false, true,
                        4 * strip, flat ? 16 : 4, strip == 0, flat || strip == 3),
                });
            }
        }

        // On the ground: whichever of the legs and body is lowest touches it.
        var lowest = pieces.Where(p => p.Of is BodyParts.RightLeg or BodyParts.LeftLeg or BodyParts.Body).SelectMany(p => p.Corners()).Min(c => c.Y);
        var squash = pose[Joint.Squash];
        var whole = Affine.Shift(0, Math.Abs(lowest) < 1e-9 ? 0 : -lowest, 0);
        if (squash != 0) whole = whole.Then(Affine.Scale(1 + squash / 2, 1 - squash));
        whole = whole.Then(Affine.Shift(pose[Joint.Step], 0, 0));
        foreach (var piece in pieces) piece.At = piece.At.Then(whole);

        if (hidden != BodyParts.None) pieces.RemoveAll(p => !p.IsCape && (p.Of & hidden) != 0);
        return pieces;
    }

    /// <summary>
    /// The pieces back to front, seen along <paramref name="view"/> (towards the viewer). There's no depth buffer, and
    /// a box's middle says little about a raised arm: so for each two boxes, the flat gap between them decides (one is
    /// wholly on the viewer's side of it), and the pieces are drawn in an order that keeps to all of those.
    /// </summary>
    public static List<RigPiece> BackToFront(List<RigPiece> pieces, Vec3 view)
    {
        var count = pieces.Count;
        var behind = new bool[count, count]; // [a, b]: a is drawn before b
        for (var a = 0; a < count; a++)
            for (var b = a + 1; b < count; b++)
            {
                var side = Compare(pieces[a], pieces[b], view);
                if (side > 0) behind[a, b] = true;
                else if (side < 0) behind[b, a] = true;
            }

        var left = Enumerable.Range(0, count).OrderBy(i => Vec3.Dot(pieces[i].Middle, view)).ToList();
        var order = new List<RigPiece>(count);
        while (left.Count > 0)
        {
            // The furthest one nothing else has to come before. Three boxes can go round in a circle: then the furthest,
            // with the head and the cape still in their order (it's the one that shows).
            var next = left.FindIndex(i => left.All(j => j == i || !behind[j, i]));
            if (next < 0) next = left.FindIndex(i => !left.Any(j => behind[j, i] && IsHeadAndCape(pieces[i], pieces[j])));
            if (next < 0) next = 0;
            order.Add(pieces[left[next]]);
            left.RemoveAt(next);
        }
        return order;
    }

    /// <summary>Above 0 when <paramref name="b"/> is nearer the viewer than <paramref name="a"/>, below 0 when it's further, 0 when it doesn't matter.</summary>
    private static double Compare(RigPiece a, RigPiece b, Vec3 view)
    {
        var apart = b.Middle - a.Middle;
        double best = double.NegativeInfinity, facing = 0;
        void Try(Vec3 axis)
        {
            var length = Math.Sqrt(Vec3.Dot(axis, axis));
            if (length < 1e-6) return;
            axis = new(axis.X / length, axis.Y / length, axis.Z / length);
            var way = Vec3.Dot(apart, axis);
            var gap = Math.Abs(way) - Reach(a, axis) - Reach(b, axis);
            var towards = Vec3.Dot(axis, view) * Math.Sign(way);
            // About as good a gap: the one seen more face-on says more.
            if (gap > best + 0.75 || (gap > best - 0.75 && Math.Abs(towards) > Math.Abs(facing)))
            {
                best = Math.Max(gap, best);
                facing = towards;
            }
        }
        if (IsHeadAndCape(a, b))
        {
            // The cape hangs from right under the head, whose outer layer reaches over its top.
            Try((a.IsCape ? b : a).At.Ay);
            return Math.Abs(facing) < 1e-4 ? 0 : facing;
        }
        foreach (var box in new[] { a, b })
        {
            Try(box.At.Ax);
            Try(box.At.Ay);
            Try(box.At.Az);
        }
        return Math.Abs(facing) < 1e-4 ? 0 : facing;
    }

    private static bool IsHeadAndCape(RigPiece a, RigPiece b) => (a.IsCape && b.Of == BodyParts.Head) || (b.IsCape && a.Of == BodyParts.Head);

    /// <summary>How far a box reaches from its middle along a direction.</summary>
    private static double Reach(RigPiece p, Vec3 axis)
    {
        var half = p.Half;
        return Math.Abs(Vec3.Dot(p.At.Ax, axis)) * half.X + Math.Abs(Vec3.Dot(p.At.Ay, axis)) * half.Y + Math.Abs(Vec3.Dot(p.At.Az, axis)) * half.Z;
    }
}
