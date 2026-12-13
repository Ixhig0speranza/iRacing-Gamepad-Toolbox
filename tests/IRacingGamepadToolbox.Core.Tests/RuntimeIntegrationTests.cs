using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Profiles;
using IRacingGamepadToolbox.Runtime;
using IRacingGamepadToolbox.Telemetry;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class RuntimeIntegrationTests
{
    [Fact]
    public void RuntimeEngine_RunsIsolatedThreads_PublishesLiveSnapshot_HotSwapsProfile_AndStopsCleanly()
    {
        string tempCfg = Path.Combine(Path.GetTempPath(), $"toolbox_rt_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ProfileStore(tempCfg);
            store.LoadOrCreate();

            using var engine = new ToolboxRuntimeEngine(store);
            engine.Start();
            engine.OfflineScenario = TrackSimScenario.KerbLeftRightSweep;

            // Let 100 Hz haptics thread synthesize several frames
            Thread.Sleep(250);
            var snap = engine.LatestSnapshot;

            Assert.True(snap.TelemetryConnected, "Expected offline simulator to be connected.");
            Assert.True(snap.Dynamics.IsActive, "Expected active dynamics from offline simulator.");
            Assert.True(snap.NodeMeters.ContainsKey(EffectIds.BodyKerbAndOffTrack));
            Assert.True(snap.OutputFrame.BodyLowMotor > 0.05f || snap.OutputFrame.BodyHighMotor > 0.05f,
                "Expected live body rumble output from kerb simulation.");

            // Hot-swap to Forza 8 profile with zero restart
            var forza = BuiltInProfiles.CreateForza8Style();
            engine.ApplyProfileHot(forza, persist: false);
            Thread.Sleep(50);
            Assert.Equal("forza8-style", engine.LatestSnapshot.ActiveProfileId);

            // Clean stop & release must complete rapidly without deadlock
            engine.Stop();
            Assert.True(engine.Log.Snapshot().Count >= 3);
        }
        finally
        {
            if (File.Exists(tempCfg))
                File.Delete(tempCfg);
        }
    }
}
