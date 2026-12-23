namespace Modal.Controls;

/// <summary>
/// The figure walking, as its pose at any moment. The legs are worked out from the feet: each one lands on its heel,
/// rolls over onto its toe and pushes off, staying put on the ground (which moves back underneath) while the hips go up
/// and down over it. Everything above follows from that, each part a little later than the one it hangs from: hips,
/// chest, shoulders, forearms, and the cape in a wave down to its hem.
/// </summary>
internal static class SkinWalk
{
    /// <summary>Two steps, one with each foot.</summary>
    public const double Seconds = 1.06;

    /// <summary>Where it starts from standing: one leg straight down, the other just passing it.</summary>
    private const double StartsAt = 0.27;

    // In model pixels, and as a part of the two steps.
    private const double OnGround = 0.60;    // how long a foot is down: over half, so both are for a moment
    private const double LandsAt = 4.0;      // the heel, ahead of the hip
    private const double Stride = 13.2;      // how far back the ground takes it
    private const double FootLift = 2.7;     // on its way forwards
    private const double Speed = Stride / OnGround;

    /// <summary>The hips' height through one step: down into it, up over the straight leg.</summary>
    private static readonly (double At, double Height)[] Hips = { (0, 11.25), (0.085, 10.72), (0.25, 11.55), (0.375, 12.02) };

    // From the hip to the front of the knee, where it's hinged: 2 forwards and 6 down.
    private static readonly double Thigh = Math.Sqrt(40), KneeAhead = Math.Atan2(2, 6);

    // Last of these: it's worked out from the ones above.
    private const int Samples = 256;
    private static readonly (double Raise, double Knee)[] Leg = WorkOutLeg();

    /// <summary>The pose <paramref name="t"/> seconds after it set off.</summary>
    public static SkinPose At(double t)
    {
        var u = StartsAt + t / Seconds; // the right heel lands at 0, the left one at a half
        var pose = new SkinPose();

        // How far along the cycle something is that comes `late` after the step: once per two steps, and once per step.
        double Both(double late) => Math.Cos(2 * Math.PI * (u - late));
        double Each(double late) => Math.Cos(4 * Math.PI * (u - late));

        (pose[Joint.RightLeg], pose[Joint.RightKnee]) = LegAt(u);
        (pose[Joint.LeftLeg], pose[Joint.LeftKnee]) = LegAt(u + 0.5);

        // The weight goes over the foot that's down; the legs lean the other way, so the feet stay where they are.
        var over = Both(0.29);
        pose[Joint.Step] = -0.85 * over;
        pose[Joint.RightLegOut] = 1.2 - 4.2 * over;
        pose[Joint.LeftLegOut] = 1.2 + 4.2 * over;

        // The hips turn with the leg in front, the chest against them.
        pose[Joint.Hips] = 4.5 * Both(0.0);
        pose[Joint.Twist] = -9 * Both(0.03);
        pose[Joint.Tip] = 2.4 * Both(0.27);
        pose[Joint.Lean] = 4.2 + 1.6 * Each(0.12);
        pose[Joint.Squash] = 0.012 * Each(0.09);

        // The arms swing against the legs, not quite the same every time. The forearm trails, folds up in front and
        // falls straight behind; the shoulders give a little on each landing.
        var vigor = 1 + 0.07 * Math.Sin(t * 0.61) + 0.05 * Math.Sin(t * 0.97 + 1);
        (pose[Joint.LeftRaise], pose[Joint.LeftBend], pose[Joint.LeftTurn]) = Arm(1);
        (pose[Joint.RightRaise], pose[Joint.RightBend], pose[Joint.RightTurn]) = Arm(-1);
        pose[Joint.RightOut] = pose[Joint.LeftOut] = 6.5 + 2.2 * Each(0.15);

        (double, double, double) Arm(int side)
        {
            var swing = side * Both(0.045);
            var trailing = side * Both(0.125);
            return (5 + 34 * vigor * swing + 3 * swing * swing, 25 + 21 * vigor * trailing + 5 * trailing * trailing, 7 + 9 * swing);
        }

        // Now and then it looks to one side, and its chest goes along a little.
        var round = t % 17;
        var glance = 27 * Held(round, 5.2, 7.4) - 23 * Held(round, 12.1, 14);
        pose[Joint.Twist] += 0.14 * glance;

        // The head stays on what it's looking at, and bobs a moment after each landing.
        pose[Joint.Look] = 0.9 * 9 * Both(0.045) + glance;
        pose[Joint.Cock] = -2.2 * Both(0.31) + 0.12 * glance;
        pose[Joint.Nod] = -3.4 + 2.5 * Each(0.19) - 0.05 * Math.Abs(glance);

        // The cape: lifted as the body drops, the wave running down it. A slower flutter keeps two steps from being alike.
        var flutter = Math.Sin(t * 1.7) + 0.6 * Math.Sin(t * 2.9 + 2);
        pose[Joint.Cape] = 17 + 4.5 * Each(0.17) + 1.0 * flutter;
        pose[Joint.CapeMiddle] = 3.5 + 6.5 * Each(0.25) + 1.2 * Math.Sin(t * 1.7 - 0.7);
        pose[Joint.CapeLower] = 0.5 + 9 * Each(0.33) + 1.5 * Math.Sin(t * 1.7 - 1.4);
        pose[Joint.CapeHem] = -2 + 11 * Each(0.41) + 2.0 * Math.Sin(t * 1.7 - 2.1);
        pose[Joint.CapeSway] = 3.2 * Both(0.42);
        return pose;
    }

    /// <summary>0, then up to 1 and held between the two times, and back to 0.</summary>
    private static double Held(double t, double from, double to) => Smooth((t - from) / 0.55) * (1 - Smooth((t - to) / 0.7));

    private static double Smooth(double k)
    {
        k = Math.Clamp(k, 0, 1);
        return k * k * k * (k * (k * 6 - 15) + 10);
    }

    // ------------------------------------------------------------ the legs

    private static (double Raise, double Knee) LegAt(double u)
    {
        var at = (u - Math.Floor(u)) * Samples;
        var i = (int)at;
        var (a, b, k) = (Leg[i % Samples], Leg[(i + 1) % Samples], at - i);
        return (a.Raise + (b.Raise - a.Raise) * k, a.Knee + (b.Knee - a.Knee) * k);
    }

    /// <summary>A leg's two angles through both steps, worked out once.</summary>
    private static (double Raise, double Knee)[] WorkOutLeg()
    {
        // Where the foot (the middle of its sole) leaves the ground and lands, and how fast it's going then.
        const double moment = 0.001, forwards = 1 - OnGround;
        var (off, before) = (SoleAt(OnGround), SoleAt(OnGround - moment));
        var (down, after) = (SoleAt(0), SoleAt(moment));
        var leaving = ((off.Z - before.Z) / moment * forwards * 0.8, (off.Y - before.Y) / moment * forwards * 0.8);
        var landing = ((after.Z - down.Z) / moment * forwards * 0.5, (after.Y - down.Y) / moment * forwards * 0.5);

        var leg = new (double Raise, double Knee)[Samples];
        for (var i = 0; i < Samples; i++)
        {
            var u = i / (double)Samples;
            if (u <= OnGround)
            {
                leg[i] = Planted(u);
                continue;
            }
            var k = (u - OnGround) / forwards;
            var lift = FootLift * Math.Pow(Math.Sin(Math.PI * Math.Pow(k, 0.8)), 1.5);
            leg[i] = Reach(Curve(off.Z, leaving.Item1, down.Z, landing.Item1, k), Curve(off.Y, leaving.Item2, down.Y, landing.Item2, k) + lift, HipsAt(u), 0);
        }

        // Rounds off the moments where the foot goes from heel to toe and leaves the ground.
        const int reach = 5;
        var even = new (double, double)[Samples];
        for (var i = 0; i < Samples; i++)
        {
            double raise = 0, knee = 0, total = 0;
            for (var j = -reach; j <= reach; j++)
            {
                var (weight, one) = (Math.Exp(-j * j / 7.0), leg[(i + j + Samples) % Samples]);
                (raise, knee, total) = (raise + one.Raise * weight, knee + one.Knee * weight, total + weight);
            }
            even[i] = (raise / total, knee / total);
        }
        return even;
    }

    /// <summary>On the ground: standing on the heel until the foot is flat, then on the toe.</summary>
    private static (double Raise, double Knee) Planted(double u)
    {
        var heel = LandsAt - Speed * u;
        var onHeel = Reach(heel, 0, HipsAt(u), -2);
        return onHeel.Raise > onHeel.Knee ? onHeel : Reach(heel + 4, 0, HipsAt(u), 2);
    }

    /// <summary>
    /// The angles that put a point of the sole (<paramref name="ahead"/> of its middle) at a place, with the hip right
    /// above 0 at a height.
    /// </summary>
    private static (double Raise, double Knee) Reach(double z, double y, double hip, double ahead)
    {
        var shin = Math.Sqrt((ahead - 2) * (ahead - 2) + 36);
        var longest = Math.Sqrt(ahead * ahead + 144); // with the knee straight
        var far = Math.Min(Math.Sqrt(z * z + (hip - y) * (hip - y)), longest);
        double Between(double a, double b, double opposite) => Math.Acos(Math.Clamp((a * a + b * b - opposite * opposite) / (2 * a * b), -1, 1));
        var knee = Between(Thigh, shin, longest) - Between(Thigh, shin, far);
        var raise = Math.Atan2(z, hip - y) + Between(Thigh, far, shin) - KneeAhead;
        return (raise * 180 / Math.PI, knee * 180 / Math.PI);
    }

    private static (double Z, double Y) SoleAt(double u)
    {
        var (raise, knee) = Planted(u);
        var (s, c) = Math.SinCos(raise * Math.PI / 180);
        var (s2, c2) = Math.SinCos((raise - knee) * Math.PI / 180);
        return (2 * c + 6 * s - 2 * c2 + 6 * s2, HipsAt(u) + 2 * s - 6 * c - 2 * s2 - 6 * c2);
    }

    /// <summary>A smooth curve through the heights, the same for every step.</summary>
    private static double HipsAt(double u)
    {
        u = u % 0.5;
        (double At, double Height) Key(int i) => (Hips[(i + 8) % 4].At + 0.5 * Math.Floor(i / 4.0), Hips[(i + 8) % 4].Height);
        var n = 3;
        while (u < Key(n).At) n--;
        var (a, b, c, d) = (Key(n - 1), Key(n), Key(n + 1), Key(n + 2));
        var wide = c.At - b.At;
        return Curve(b.Height, (c.Height - a.Height) / (c.At - a.At) * wide, c.Height, (d.Height - b.Height) / (d.At - b.At) * wide, (u - b.At) / wide);
    }

    /// <summary>From one value to another, starting and ending at the given speeds.</summary>
    private static double Curve(double from, double leaving, double to, double arriving, double k)
    {
        var (k2, k3) = (k * k, k * k * k);
        return (2 * k3 - 3 * k2 + 1) * from + (k3 - 2 * k2 + k) * leaving + (3 * k2 - 2 * k3) * to + (k3 - k2) * arriving;
    }
}
