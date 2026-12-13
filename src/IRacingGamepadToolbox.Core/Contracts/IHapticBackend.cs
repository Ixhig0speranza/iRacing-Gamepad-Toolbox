using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// Unified multi-controller haptic output backend (DualSense USB/BT HID, DSX UDP, Xbox One HID/GameInput, XInput fallback).
/// </summary>
public interface IHapticBackend : IDisposable
{
    /// <summary>Unique backend identifier (e.g., "dualsense-hid", "dsx-udp", "xbox-hid", "xbox-gameinput", "xinput").</summary>
    string BackendId { get; }

    /// <summary>Human-readable backend and device label.</summary>
    string DisplayName { get; }

    /// <summary>Honest hardware and transport capability flags used to gate UI controls.</summary>
    HapticCapabilities Capabilities { get; }

    /// <summary>Whether the target controller or endpoint is currently connected and writable.</summary>
    bool IsConnected { get; }

    /// <summary>Attempts to discover and attach to a compatible controller.</summary>
    bool TryConnect();

    /// <summary>Submits a 4-channel normalized haptic frame. Must be non-blocking or strictly bounded.</summary>
    void Submit(in HapticFrame frame);

    /// <summary>Immediately zeroes all grip motors and releases adaptive trigger resistance/vibration.</summary>
    void ReleaseAll();
}
