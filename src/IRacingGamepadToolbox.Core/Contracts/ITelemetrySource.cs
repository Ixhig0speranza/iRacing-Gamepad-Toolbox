using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// Abstraction for live or simulated vehicle telemetry sources (e.g., iRacing shared memory or offline track simulator).
/// </summary>
public interface ITelemetrySource : IDisposable
{
    /// <summary>Human-readable source identifier.</summary>
    string SourceName { get; }

    /// <summary>Indicates whether the telemetry source is currently connected and streaming valid data.</summary>
    bool IsConnected { get; }

    /// <summary>Latest parsed session metadata (car, track, shift RPM, etc.).</summary>
    SessionMetadata CurrentSession { get; }

    /// <summary>
    /// Attempts to read the newest telemetry sample without blocking the calling loop.
    /// </summary>
    /// <param name="frame">Latest normalized telemetry frame when available.</param>
    /// <returns><c>true</c> if a fresh or valid frame was read; otherwise <c>false</c>.</returns>
    bool TryReadFrame(out TelemetryFrame frame);
}
