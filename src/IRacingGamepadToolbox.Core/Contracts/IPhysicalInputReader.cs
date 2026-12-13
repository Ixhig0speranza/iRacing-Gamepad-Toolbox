using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// High-frequency physical gamepad input reader feeding the >=250 Hz curve remapper thread.
/// </summary>
public interface IPhysicalInputReader : IDisposable
{
    /// <summary>Identifier for the active physical input driver.</summary>
    string ReaderId { get; }

    /// <summary>Human-readable physical device description.</summary>
    string DeviceName { get; }

    /// <summary>Indicates whether the physical controller handle is currently open.</summary>
    bool IsConnected { get; }

    /// <summary>Attempts to open a physical controller.</summary>
    bool TryOpen();

    /// <summary>Reads the latest raw physical sticks, triggers, and buttons.</summary>
    bool TryPoll(out RawGamepadState state);
}
