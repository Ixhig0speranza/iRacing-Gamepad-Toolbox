using System.Buffers.Binary;
using System.Text;
using IRacingGamepadToolbox.Core.Dynamics;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Telemetry;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class IRacingTelemetryTests
{
    [Fact]
    public void SessionYamlParser_ExtractsTrackPlayerCarAndShiftRpms()
    {
        const string sampleYaml = """
---
WeekendInfo:
 TrackDisplayName: Spa-Francorchamps
 TrackConfigName: Grand Prix Pits
DriverInfo:
 DriverCarIdx: 2
 DriverCarIdleRPM: 1500.000
 DriverCarSLFirstRPM: 7100.000
 DriverCarSLBlinkRPM: 7900.000
 DriverCarRedLine: 8100.000
 Drivers:
 - CarIdx: 0
   CarPath: mx5 mx52016
   CarScreenName: Global Mazda MX-5 Cup
 - CarIdx: 2
   CarPath: ferrari296gt3
   CarScreenName: Ferrari 296 GT3
   CarClassShortName: GT3
...
""";

        var meta = IRacingSessionYamlParser.Parse(sampleYaml, sessionInfoUpdate: 7);
        Assert.Equal(7, meta.SessionInfoUpdate);
        Assert.Equal("Spa-Francorchamps", meta.TrackDisplayName);
        Assert.Equal(2, meta.PlayerCarIdx);
        Assert.Equal("ferrari296gt3", meta.CarPath);
        Assert.Equal("Ferrari 296 GT3", meta.CarScreenName);
        Assert.Equal("GT3", meta.CarClassShortName);
        Assert.Equal(7900f, meta.ShiftLightBlinkRpm, 1e-2f);
        Assert.Equal(8100f, meta.RedlineRpm, 1e-2f);
    }

    [Fact]
    public void SharedMemoryParser_SelectsNewestBufferAndDecodesTelemetryFrame()
    {
        // Construct a synthetic iRacing memory map adhering strictly to official irsdk_defines.h layout
        byte[] mem = new byte[4096];
        int varHeaderOffset = 256;
        int buf0Offset = 2048;
        int buf1Offset = 2304;
        int bufLen = 128;

        // Write header
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(0, 4), 2);     // ver
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(4, 4), 1);     // status = connected
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(8, 4), 60);    // tickRate
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(24, 4), 6);    // numVars
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(28, 4), varHeaderOffset);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(32, 4), 2);    // numBufs
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(36, 4), bufLen);

        // Buf 0 (older tick = 100)
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(48, 4), 100);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(52, 4), buf0Offset);
        // Buf 1 (newer tick = 105) -> parser MUST pick this one
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(64, 4), 105);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(68, 4), buf1Offset);

        WriteVarHeader(mem, varHeaderOffset + (0 * 144), IRacingVarType.BoolFlag, 0, "IsOnTrack");
        WriteVarHeader(mem, varHeaderOffset + (1 * 144), IRacingVarType.SinglePrecision, 4, "Speed");
        WriteVarHeader(mem, varHeaderOffset + (2 * 144), IRacingVarType.SignedInteger, 8, "Gear");
        WriteVarHeader(mem, varHeaderOffset + (3 * 144), IRacingVarType.BoolFlag, 12, "BrakeABSactive");
        WriteVarHeader(mem, varHeaderOffset + (4 * 144), IRacingVarType.SinglePrecision, 16, "LFshockVel");
        WriteVarHeader(mem, varHeaderOffset + (5 * 144), IRacingVarType.DoublePrecision, 24, "SessionTime");

        // Populate newer buffer (buf1Offset)
        mem[buf1Offset + 0] = 1;
        BinaryPrimitives.WriteSingleLittleEndian(mem.AsSpan(buf1Offset + 4, 4), 62.5f);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(buf1Offset + 8, 4), 4);
        mem[buf1Offset + 12] = 1;
        BinaryPrimitives.WriteSingleLittleEndian(mem.AsSpan(buf1Offset + 16, 4), -0.42f);
        BinaryPrimitives.WriteDoubleLittleEndian(mem.AsSpan(buf1Offset + 24, 8), 123.456);

        Assert.True(IRacingSharedMemoryParser.TryParseHeader(mem, out var header));
        Assert.True(IRacingSharedMemoryParser.TrySelectNewestBuffer(mem, in header, out var newest));
        Assert.Equal(105, newest.TickCount);
        Assert.Equal(buf1Offset, newest.BufOffset);

        var vars = IRacingSharedMemoryParser.ParseVariableTable(mem, in header);
        var frame = IRacingSharedMemoryParser.DecodeFrame(mem.AsSpan(newest.BufOffset, header.BufLen), newest.TickCount, vars);

        Assert.True(frame.IsOnTrack);
        Assert.Equal(62.5f, frame.SpeedMetersPerSecond, 1e-4f);
        Assert.Equal(4, frame.Gear);
        Assert.True(frame.BrakeAbsActive);
        Assert.Equal(-0.42f, frame.ShockVelLF, 1e-4f);
        Assert.Equal(123.456, frame.SessionTime, 1e-5);
    }

    [Fact]
    public void SharedMemoryParser_AcceptsZeroOffsetSlices_MatchingLiveSharedMemoryReader()
    {
        // Exact regression test for IRacingSharedMemorySource slicing varTable & YAML buffers at offset 0!
        byte[] varSlice = new byte[144 * 2];
        WriteVarHeader(varSlice, 0, IRacingVarType.BoolFlag, 0, "IsOnTrack");
        WriteVarHeader(varSlice, 144, IRacingVarType.SinglePrecision, 4, "Speed");

        var zeroVarHeader = new IRacingHeader(2, 1, 60, 1, 0, 0, 2, VarHeaderOffset: 0, 1, 16);
        var vars = IRacingSharedMemoryParser.ParseVariableTable(varSlice, in zeroVarHeader);
        Assert.Equal(2, vars.Count);
        Assert.True(vars.ContainsKey("IsOnTrack"));
        Assert.True(vars.ContainsKey("Speed"));

        byte[] yamlSlice = Encoding.UTF8.GetBytes("WeekendInfo:\n TrackDisplayName: Monza\n");
        var zeroYamlHeader = new IRacingHeader(2, 1, 60, 1, yamlSlice.Length, SessionInfoOffset: 0, 0, 0, 1, 16);
        string yaml = IRacingSharedMemoryParser.ReadSessionYaml(yamlSlice, in zeroYamlHeader);
        Assert.True(yaml.Contains("Monza", StringComparison.Ordinal));
    }

    [Fact]
    public void OfflineTrackSimulator_KerbSweepSwitchesBiasBetweenLeftAndRight()
    {
        var sim = new OfflineTrackSimulator();
        var est = new VehicleDynamicsEstimator();
        var meta = sim.CurrentSession;

        float minBias = 0f;
        float maxBias = 0f;
        for (int i = 0; i < 400; i++)
        {
            var f = sim.Step(TrackSimScenario.KerbLeftRightSweep, 0.01);
            var d = est.Update(in f, meta, 0.01);
            minBias = Math.Min(minBias, d.KerbSideBias);
            maxBias = Math.Max(maxBias, d.KerbSideBias);
        }

        Assert.True(minBias < -0.75f, $"Expected strong Left kerb bias < -0.75, got {minBias:F2}");
        Assert.True(maxBias > 0.75f, $"Expected strong Right kerb bias > +0.75, got {maxBias:F2}");
    }

    [Fact]
    public void SharedMemoryParser_Decodes360HzSubTickShockAndVertAccelArrays()
    {
        byte[] varSlice = new byte[144 * 4];
        WriteVarHeader(varSlice, 0 * 144, IRacingVarType.SinglePrecision, 0, "LFshockVel", count: 1);
        WriteVarHeader(varSlice, 1 * 144, IRacingVarType.SinglePrecision, 4, "LFshockVel_ST", count: 6);
        WriteVarHeader(varSlice, 2 * 144, IRacingVarType.SinglePrecision, 28, "VertAccel", count: 1);
        WriteVarHeader(varSlice, 3 * 144, IRacingVarType.SinglePrecision, 32, "VertAccel_ST", count: 6);

        var hdr = new IRacingHeader(2, 1, 60, 1, 0, 0, 4, VarHeaderOffset: 0, 1, 64);
        var vars = IRacingSharedMemoryParser.ParseVariableTable(varSlice, in hdr);

        byte[] row = new byte[64];
        // 60 Hz scalar aliases near zero (0.02 m/s), while 360 Hz _ST captures true kerb rib peak (-0.45..+0.30)!
        BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(0, 4), 0.02f);
        float[] lfSt = [0.02f, 0.30f, -0.45f, 0.25f, -0.18f, 0.04f];
        for (int k = 0; k < 6; k++)
            BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(4 + (k * 4), 4), lfSt[k]);

        BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(28, 4), 9.9f);
        float[] vertSt = [9.8f, 13.4f, 6.2f, 10.1f, 9.7f, 9.9f];
        for (int k = 0; k < 6; k++)
            BinaryPrimitives.WriteSingleLittleEndian(row.AsSpan(32 + (k * 4), 4), vertSt[k]);

        var frame = IRacingSharedMemoryParser.DecodeFrame(row, 42, vars);
        Assert.True(frame.HasSubTickShock);
        Assert.Equal(-0.45f, frame.ShockVelPeakLF, 1e-4f);
        Assert.Equal(0.75f, frame.ShockVelSpanLF, 1e-4f);
        Assert.True(frame.HasSubTickVertAccel);
        Assert.Equal(6.2f, frame.VertAccelMin, 1e-4f);
        Assert.Equal(13.4f, frame.VertAccelMax, 1e-4f);
    }

    private static void WriteVarHeader(byte[] mem, int pos, IRacingVarType type, int fieldOffset, string name, int count = 1)
    {
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(pos, 4), (int)type);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(pos + 4, 4), fieldOffset);
        BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(pos + 8, 4), count);
        Encoding.ASCII.GetBytes(name).CopyTo(mem, pos + 16);
    }
}
