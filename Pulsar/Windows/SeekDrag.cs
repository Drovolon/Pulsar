using System;

namespace Pulsar.Windows;

/// <summary>
/// Drag state for a seek bar. Holds the released value for a moment until the player catches up,
/// to avoid UI "judder" after seeking.
/// </summary>
internal sealed class SeekDrag
{
    private bool dragging;
    private float? pending;

    /// <summary>The bar's value in seconds. Pass by ref to the scrub widget.</summary>
    public float Value;

    public void Reset()
    {
        dragging = false;
        pending = null;
        Value = 0f;
    }

    /// <summary>Call each frame with the player's position. Returns the position to display.</summary>
    public float Track(float live)
    {
        if (pending is { } target && Math.Abs(live - target) < 0.5f)
            pending = null;
        if (!dragging && pending is null)
            Value = live;
        return dragging ? Value : live;
    }

    /// <summary>Returns the seek target if the drag was released this frame.</summary>
    public float? Apply(UiUtil.ScrubResult result)
    {
        if (result.Activated) dragging = true;
        if (!result.Deactivated) return null;
        pending = Value;
        dragging = false;
        return Value;
    }
}
