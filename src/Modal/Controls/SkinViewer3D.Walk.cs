using Avalonia;
using Modal.UI.Controls;

namespace Modal.Controls;

/// <summary>Setting off, walking, and coming to a stop.</summary>
public partial class SkinViewer3D
{
    private const double StartSeconds = 0.42, StopSeconds = 0.4;

    /// <summary>Walks on the spot. With Reduce motion it stands still.</summary>
    public static readonly StyledProperty<bool> WalksProperty =
        AvaloniaProperty.Register<SkinViewer3D, bool>(nameof(Walks));

    public bool Walks { get => GetValue(WalksProperty); set => SetValue(WalksProperty, value); }

    private bool _walking;
    private double _setOff;             // when the walk began
    private double _striding;           // 0 standing, 1 walking, and in between while it starts or stops
    private double _stridingFrom, _changed;

    /// <summary>For pictures of a certain moment (tests): seconds since it was made, in place of the clock.</summary>
    internal double? FixedTime { get; set; }

    private double Now => FixedTime ?? _clock.Elapsed.TotalSeconds;

    private bool IsMoving => _walking || _striding > 0;

    /// <summary>
    /// The pose to draw now. Called while drawing, so it never asks for a redraw itself. Starting and stopping, it keeps
    /// stepping while the steps grow or die down.
    /// </summary>
    private SkinPose CurrentPose()
    {
        if (!Motion.IsEnabled)
        {
            StandStill();
            return SkinPose.Standing();
        }
        var now = Now;
        if (Walks != _walking)
        {
            _walking = Walks;
            _changed = now;
            _stridingFrom = _striding;
            if (_walking && _striding == 0) _setOff = now;
        }

        var goal = _walking ? 1 : 0;
        if (_striding != goal)
        {
            var k = Math.Clamp((now - _changed) / (_walking ? StartSeconds : StopSeconds), 0, 1);
            _striding = k >= 1 ? goal : _stridingFrom + (goal - _stridingFrom) * k * k * (3 - 2 * k);
        }
        if (_striding == 0) return SkinPose.Standing();
        var walk = SkinWalk.At(now - _setOff);
        return _striding == 1 ? walk : SkinPose.Between(SkinPose.Standing(), walk, _striding);
    }

    private void StandStill()
    {
        _walking = false;
        _striding = 0;
    }
}
