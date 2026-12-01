using System.Collections.Generic;

namespace Pulsar.Windows;

/// <summary>
/// Holds a value that was just set, so that the UI doesn't "judder" when changing controls.
/// The UI shows the Pending value (always) and then publishes to the underlying manager.
/// The risk being that the underlying publish fails, of course...
/// </summary>
internal sealed class Pending<T> where T : struct
{
    private T? value;

    public void Set(T newValue) => value = newValue;
    public void Clear() => value = null;

    /// <summary>Returns the pending value, or the published one once they agree.</summary>
    public T Resolve(T published)
    {
        if (value is { } v && EqualityComparer<T>.Default.Equals(v, published))
            value = null;
        return value ?? published;
    }
}
