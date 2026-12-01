using System;
using System.Collections.Generic;

namespace Pulsar.Listening;

public record PairData(
    string FilePath,
    TimeSpan Position,
    bool IsPlaying,
    DateTimeOffset ObservedAt,
    long CursorEpoch,
    TrackMeta? Meta);

/// <summary>
/// ClearOutcome is what needs to happen when a pair's data is cleared by a sync plugin.
/// </summary>
internal enum ClearOutcome
{
    /// <summary>Current authority needs no changes.</summary>
    Unchanged,

    /// <summary>Current authority is gone and handoff to the next authority happened.</summary>
    HandedOff,

    /// <summary>No authority remains; remove the pair.</summary>
    Empty,
}

/// <summary>
/// Coordinates the sync services for a single character, in registration order. The first owns
/// playback until/unless it's cleared.
/// </summary>
internal sealed class PairAuthorities
{
    private readonly List<(string Authority, PairData Data)> services = [];

    internal PairAuthorities(string authority, PairData initial)
    {
        services.Add((authority, initial));
        Names = [authority];
    }

    internal PairData Current => services[0].Data;

    /// <summary>Names of services, used for UI code.</summary>
    internal IReadOnlyList<string> Names { get; private set; }

    /// <returns>True if this authority's change needs reconciliation.</returns>
    internal bool Set(string authority, PairData data)
    {
        var index = services.FindIndex(service => service.Authority == authority);
        if (index < 0)
        {
            services.Add((authority, data));
            Names = services.ConvertAll(service => service.Authority);
            return false;
        }

        services[index] = (authority, data);
        return index == 0;
    }

    internal ClearOutcome Clear(string authority)
    {
        var index = services.FindIndex(service => service.Authority == authority);
        if (index < 0) return ClearOutcome.Unchanged;
        services.RemoveAt(index);
        Names = services.ConvertAll(service => service.Authority);
        if (index > 0) return ClearOutcome.Unchanged;
        return services.Count == 0 ? ClearOutcome.Empty : ClearOutcome.HandedOff;
    }
}
