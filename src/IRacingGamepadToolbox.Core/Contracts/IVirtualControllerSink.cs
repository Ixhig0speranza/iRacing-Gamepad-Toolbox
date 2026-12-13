using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// Virtual controller output sink (ViGEmBus Xbox 360) for remapped stick and trigger curves.
/// </summary>
public interface IVirtualControllerSink : IDisposable
{
    /// <summary>Whether the virtual controller is currently plugged in and active.</summary>
    bool IsActive { get; }

    /// <summary>Latest diagnostic status message (e.g., driver missing vs connected).</summary>
    string StatusMessage { get; }

    /// <summary>Plugs in the virtual controller if available.</summary>
    bool TryStart();

    /// <summary>Submits a remapped gamepad report to the virtual bus.</summary>
    void SubmitState(in RemappedGamepadState state);

    /// <summary>Centers all sticks, releases triggers/buttons, and keeps the device neutral.</summary>
    void ResetNeutral();

    /// <summary>Unplugs the virtual controller cleanly.</summary>
    void Disconnect();
}
