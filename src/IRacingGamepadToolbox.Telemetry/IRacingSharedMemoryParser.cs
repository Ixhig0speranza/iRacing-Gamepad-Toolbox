using System.Buffers.Binary;
using System.Text;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Telemetry;

public enum IRacingVarType
{
    AsciiChar = 0,
    BoolFlag = 1,
    SignedInteger = 2,
    BitField = 3,
    SinglePrecision = 4,
    DoublePrecision = 5
}

public readonly record struct IRacingHeader(
    int Version,
    int Status,
    int TickRate,
    int SessionInfoUpdate,
    int SessionInfoLen,
    int SessionInfoOffset,
    int NumVars,
    int VarHeaderOffset,
    int NumBufs,
    int BufLen);

public readonly record struct IRacingVarBuf(int TickCount, int BufOffset);

public readonly record struct IRacingVarDesc(IRacingVarType Type, int Offset, int Count, string Name);

/// <summary>
/// Clean-room binary layout parser implementing the official public iRacing SDK
/// shared-memory structures (irsdk_header, irsdk_varBuf, irsdk_varHeader).
/// Operates purely on byte spans for full unit testability without running iRacing.
/// </summary>
public static class IRacingSharedMemoryParser
{
    public const int HeaderCoreBytes = 48; // 10 ints + 2 pad ints
    public const int VarBufBytes = 16;     // tickCount + bufOffset + 2 pad ints
    public const int VarHeaderBytes = 144; // type(4)+offset(4)+count(4)+countAsTime(1)+pad(3)+name(32)+desc(64)+unit(32)
    public const int StatusConnectedFlag = 1;

    public static bool TryParseHeader(ReadOnlySpan<byte> mem, out IRacingHeader header)
    {
        if (mem.Length < HeaderCoreBytes + VarBufBytes)
        {
            header = default;
            return false;
        }

        header = new IRacingHeader(
            Version: BinaryPrimitives.ReadInt32LittleEndian(mem[0..4]),
            Status: BinaryPrimitives.ReadInt32LittleEndian(mem[4..8]),
            TickRate: BinaryPrimitives.ReadInt32LittleEndian(mem[8..12]),
            SessionInfoUpdate: BinaryPrimitives.ReadInt32LittleEndian(mem[12..16]),
            SessionInfoLen: BinaryPrimitives.ReadInt32LittleEndian(mem[16..20]),
            SessionInfoOffset: BinaryPrimitives.ReadInt32LittleEndian(mem[20..24]),
            NumVars: BinaryPrimitives.ReadInt32LittleEndian(mem[24..28]),
            VarHeaderOffset: BinaryPrimitives.ReadInt32LittleEndian(mem[28..32]),
            NumBufs: BinaryPrimitives.ReadInt32LittleEndian(mem[32..36]),
            BufLen: BinaryPrimitives.ReadInt32LittleEndian(mem[36..40]));

        return header.Version >= 1 && header.NumBufs is >= 1 and <= 4 && header.BufLen > 0;
    }

    public static bool TrySelectNewestBuffer(ReadOnlySpan<byte> mem, in IRacingHeader header, out IRacingVarBuf newest)
    {
        newest = default;
        bool found = false;
        int bestTick = int.MinValue;

        for (int i = 0; i < header.NumBufs; i++)
        {
            int pos = HeaderCoreBytes + (i * VarBufBytes);
            if (pos + VarBufBytes > mem.Length)
                break;

            int tick = BinaryPrimitives.ReadInt32LittleEndian(mem[pos..(pos + 4)]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(mem[(pos + 4)..(pos + 8)]);

            if (offset > 0 && offset + header.BufLen <= mem.Length && tick >= bestTick)
            {
                bestTick = tick;
                newest = new IRacingVarBuf(tick, offset);
                found = true;
            }
        }

        return found;
    }

    public static Dictionary<string, IRacingVarDesc> ParseVariableTable(ReadOnlySpan<byte> mem, in IRacingHeader header)
    {
        var map = new Dictionary<string, IRacingVarDesc>(Math.Max(16, header.NumVars), StringComparer.Ordinal);
        if (header.VarHeaderOffset < 0 || header.NumVars <= 0)
            return map;

        for (int i = 0; i < header.NumVars; i++)
        {
            int pos = header.VarHeaderOffset + (i * VarHeaderBytes);
            if (pos + VarHeaderBytes > mem.Length)
                break;

            var type = (IRacingVarType)BinaryPrimitives.ReadInt32LittleEndian(mem[pos..(pos + 4)]);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(mem[(pos + 4)..(pos + 8)]);
            int count = BinaryPrimitives.ReadInt32LittleEndian(mem[(pos + 8)..(pos + 12)]);
            string name = ReadNullTerminatedAscii(mem[(pos + 16)..(pos + 48)]);

            if (!string.IsNullOrEmpty(name))
                map[name] = new IRacingVarDesc(type, offset, count, name);
        }

        return map;
    }

    public static string ReadSessionYaml(ReadOnlySpan<byte> mem, in IRacingHeader header)
    {
        if (header.SessionInfoOffset < 0 || header.SessionInfoLen <= 0 ||
            header.SessionInfoOffset + header.SessionInfoLen > mem.Length)
            return string.Empty;

        var slice = mem.Slice(header.SessionInfoOffset, header.SessionInfoLen);
        int nullIdx = slice.IndexOf((byte)0);
        if (nullIdx >= 0)
            slice = slice[..nullIdx];

        return Encoding.UTF8.GetString(slice);
    }

    public static TelemetryFrame DecodeFrame(ReadOnlySpan<byte> row, int tickCount, IReadOnlyDictionary<string, IRacingVarDesc> vars)
    {
        float speed = ReadFloat(row, vars, "Speed");
        float rpm = ReadFloat(row, vars, "RPM");
        float shiftPct = ReadFloat(row, vars, "ShiftIndicatorPct");
        int gear = ReadInt(row, vars, "Gear");

        float throttle = ReadFloat(row, vars, "Throttle");
        float throttleRaw = vars.ContainsKey("ThrottleRaw") ? ReadFloat(row, vars, "ThrottleRaw") : throttle;
        float brake = ReadFloat(row, vars, "Brake");
        float brakeRaw = vars.ContainsKey("BrakeRaw") ? ReadFloat(row, vars, "BrakeRaw") : brake;
        float clutch = vars.ContainsKey("Clutch") ? ReadFloat(row, vars, "Clutch") : 1.0f;

        bool absActive = ReadBool(row, vars, "BrakeABSactive");
        float absCut = ReadFloat(row, vars, "BrakeABSCutPct");

        int trkLoc = vars.ContainsKey("PlayerTrackSurface") ? ReadInt(row, vars, "PlayerTrackSurface") : (int)TrackSurfaceKind.OnTrack;
        bool hasNativeTire = vars.ContainsKey("TireLF_GRIPFRICTION") || vars.ContainsKey("TireRF_GRIPFRICTION");

        float vertAccel = vars.ContainsKey("VertAccel") ? ReadFloat(row, vars, "VertAccel") : 9.81f;
        float pitchRate = ReadFloat(row, vars, "PitchRate");
        float rollRate = ReadFloat(row, vars, "RollRate");
        float steerTorque = ReadFloat(row, vars, "SteeringWheelTorque");
        bool hasLiveShockVel = vars.ContainsKey("LFshockVel") || vars.ContainsKey("RFshockVel");
        float svLF = ReadFloat(row, vars, "LFshockVel");
        float svRF = ReadFloat(row, vars, "RFshockVel");
        float svLR = ReadFloat(row, vars, "LRshockVel");
        float svRR = ReadFloat(row, vars, "RRshockVel");

        bool hasStLF = TryReadSubTickShock(row, vars, "LFshockVel_ST", svLF, out float svPeakLF, out float svSpanLF);
        bool hasStRF = TryReadSubTickShock(row, vars, "RFshockVel_ST", svRF, out float svPeakRF, out float svSpanRF);
        bool hasStLR = TryReadSubTickShock(row, vars, "LRshockVel_ST", svLR, out float svPeakLR, out float svSpanLR);
        bool hasStRR = TryReadSubTickShock(row, vars, "RRshockVel_ST", svRR, out float svPeakRR, out float svSpanRR);
        bool hasSubTickShock = hasStLF || hasStRF || hasStLR || hasStRR;

        bool hasSubTickVert = TryReadSubTickMinMax(row, vars, "VertAccel_ST", vertAccel, out float vertMin, out float vertMax);
        bool hasSubTickSteerTq = TryReadSubTickShock(row, vars, "SteeringWheelTorque_ST", steerTorque, out float steerTqPeak, out float steerTqSpan);
        bool hasSubTickRoll = TryReadSubTickShock(row, vars, "RollRate_ST", rollRate, out float rollPeak, out float rollSpan);
        bool hasSubTickPitch = TryReadSubTickShock(row, vars, "PitchRate_ST", pitchRate, out float pitchPeak, out float pitchSpan);

        return new TelemetryFrame
        {
            SessionTime = ReadDouble(row, vars, "SessionTime"),
            TickCount = tickCount,
            IsOnTrack = vars.ContainsKey("IsOnTrack") ? ReadBool(row, vars, "IsOnTrack") : true,
            IsInGarage = ReadBool(row, vars, "IsInGarage"),
            TrackSurface = Enum.IsDefined(typeof(TrackSurfaceKind), trkLoc) ? (TrackSurfaceKind)trkLoc : TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = speed,
            Rpm = rpm,
            ShiftIndicatorPct = shiftPct,
            Gear = gear,
            Throttle = throttle,
            ThrottleRaw = throttleRaw,
            Brake = brake,
            BrakeRaw = brakeRaw,
            Clutch = clutch,
            SteeringWheelAngleRad = ReadFloat(row, vars, "SteeringWheelAngle"),
            SteeringWheelAngleMaxRad = ReadFloat(row, vars, "SteeringWheelAngleMax"),
            BrakeAbsActive = absActive,
            BrakeAbsCutPct = absCut,
            LongitudinalAccel = ReadFloat(row, vars, "LongAccel"),
            LateralAccel = ReadFloat(row, vars, "LatAccel"),
            VerticalAccel = vertAccel,
            YawRateRadPerSec = ReadFloat(row, vars, "YawRate"),
            PitchRateRadPerSec = pitchRate,
            RollRateRadPerSec = rollRate,
            ShockDeflLF = ReadFloat(row, vars, "LFshockDefl"),
            ShockDeflRF = ReadFloat(row, vars, "RFshockDefl"),
            ShockDeflLR = ReadFloat(row, vars, "LRshockDefl"),
            ShockDeflRR = ReadFloat(row, vars, "RRshockDefl"),
            ShockVelLF = svLF,
            ShockVelRF = svRF,
            ShockVelLR = svLR,
            ShockVelRR = svRR,
            HasLiveShockVel = hasLiveShockVel,
            HasSubTickShock = hasSubTickShock,
            ShockVelPeakLF = svPeakLF,
            ShockVelPeakRF = svPeakRF,
            ShockVelPeakLR = svPeakLR,
            ShockVelPeakRR = svPeakRR,
            ShockVelSpanLF = svSpanLF,
            ShockVelSpanRF = svSpanRF,
            ShockVelSpanLR = svSpanLR,
            ShockVelSpanRR = svSpanRR,
            HasSubTickVertAccel = hasSubTickVert,
            VertAccelMin = vertMin,
            VertAccelMax = vertMax,
            RollRad = ReadFloat(row, vars, "Roll"),
            VelocityZ = ReadFloat(row, vars, "VelocityZ"),
            SteeringWheelTorqueNm = steerTorque,
            HasSubTickSteerTorque = hasSubTickSteerTq,
            SteerTorquePeakNm = steerTqPeak,
            SteerTorqueSpanNm = steerTqSpan,
            HasSubTickRollRate = hasSubTickRoll,
            RollRatePeak = rollPeak,
            RollRateSpan = rollSpan,
            HasSubTickPitchRate = hasSubTickPitch,
            PitchRatePeak = pitchPeak,
            PitchRateSpan = pitchSpan,
            BrakePressLF = ReadFloat(row, vars, "LFbrakeLinePress"),
            BrakePressRF = ReadFloat(row, vars, "RFbrakeLinePress"),
            BrakePressLR = ReadFloat(row, vars, "LRbrakeLinePress"),
            BrakePressRR = ReadFloat(row, vars, "RRbrakeLinePress"),
            RumblePitchLF = ReadFloat(row, vars, "TireLF_RumblePitch"),
            RumblePitchRF = ReadFloat(row, vars, "TireRF_RumblePitch"),
            RumblePitchLR = ReadFloat(row, vars, "TireLR_RumblePitch"),
            RumblePitchRR = ReadFloat(row, vars, "TireRR_RumblePitch"),
            SurfaceTypeLF = vars.ContainsKey("SurfaceType_LF") ? ReadInt(row, vars, "SurfaceType_LF") : -1,
            SurfaceTypeRF = vars.ContainsKey("SurfaceType_RF") ? ReadInt(row, vars, "SurfaceType_RF") : -1,
            SurfaceTypeLR = vars.ContainsKey("SurfaceType_LR") ? ReadInt(row, vars, "SurfaceType_LR") : -1,
            SurfaceTypeRR = vars.ContainsKey("SurfaceType_RR") ? ReadInt(row, vars, "SurfaceType_RR") : -1,
            HasNativeTireData = hasNativeTire,
            NativeGripLF = hasNativeTire ? ReadFloat(row, vars, "TireLF_GRIPFRICTION") : 0f,
            NativeGripRF = hasNativeTire ? ReadFloat(row, vars, "TireRF_GRIPFRICTION") : 0f,
            NativeGripLR = hasNativeTire ? ReadFloat(row, vars, "TireLR_GRIPFRICTION") : 0f,
            NativeGripRR = hasNativeTire ? ReadFloat(row, vars, "TireRR_GRIPFRICTION") : 0f,
            NativeSlipLF = hasNativeTire ? ReadFloat(row, vars, "TireLF_SLIP") : 0f,
            NativeSlipRF = hasNativeTire ? ReadFloat(row, vars, "TireRF_SLIP") : 0f,
            NativeSlipLR = hasNativeTire ? ReadFloat(row, vars, "TireLR_SLIP") : 0f,
            NativeSlipRR = hasNativeTire ? ReadFloat(row, vars, "TireRR_SLIP") : 0f,
            WheelSpeedLF = ReadFloat(row, vars, "WheelSpeed_LF"),
            WheelSpeedRF = ReadFloat(row, vars, "WheelSpeed_RF"),
            WheelSpeedLR = ReadFloat(row, vars, "WheelSpeed_LR"),
            WheelSpeedRR = ReadFloat(row, vars, "WheelSpeed_RR"),
            TrackSurfaceMaterial = ReadInt(row, vars, "PlayerTrackSurfaceMaterial"),
            OnPitRoad = ReadBool(row, vars, "OnPitRoad"),
            EngineWarnings = ReadInt(row, vars, "EngineWarnings"),
            PitSpeedLimiterActive = (ReadInt(row, vars, "EngineWarnings") & 0x10) != 0,
            SteeringWheelPctTorque = ReadFloat(row, vars, "SteeringWheelPctTorque")
        };
    }

    private static bool TryReadSubTickShock(
        ReadOnlySpan<byte> row,
        IReadOnlyDictionary<string, IRacingVarDesc> vars,
        string name,
        float fallbackScalar,
        out float signedPeak,
        out float peakToPeakSpan)
    {
        signedPeak = fallbackScalar;
        peakToPeakSpan = 0f;

        if (!vars.TryGetValue(name, out var d) ||
            d.Type != IRacingVarType.SinglePrecision ||
            d.Offset < 0 ||
            d.Count < 2 ||
            d.Offset + (d.Count * 4) > row.Length)
        {
            return false;
        }

        float minV = float.MaxValue;
        float maxV = float.MinValue;
        float bestSigned = 0f;
        float bestAbs = -1f;

        for (int k = 0; k < d.Count; k++)
        {
            float v = BinaryPrimitives.ReadSingleLittleEndian(row.Slice(d.Offset + (k * 4), 4));
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
            float a = Math.Abs(v);
            if (a > bestAbs)
            {
                bestAbs = a;
                bestSigned = v;
            }
        }

        signedPeak = bestSigned;
        peakToPeakSpan = Math.Max(0f, maxV - minV);
        return true;
    }

    private static bool TryReadSubTickMinMax(
        ReadOnlySpan<byte> row,
        IReadOnlyDictionary<string, IRacingVarDesc> vars,
        string name,
        float fallbackScalar,
        out float minVal,
        out float maxVal)
    {
        minVal = fallbackScalar;
        maxVal = fallbackScalar;

        if (!vars.TryGetValue(name, out var d) ||
            d.Type != IRacingVarType.SinglePrecision ||
            d.Offset < 0 ||
            d.Count < 2 ||
            d.Offset + (d.Count * 4) > row.Length)
        {
            return false;
        }

        float mn = float.MaxValue;
        float mx = float.MinValue;
        for (int k = 0; k < d.Count; k++)
        {
            float v = BinaryPrimitives.ReadSingleLittleEndian(row.Slice(d.Offset + (k * 4), 4));
            if (v < mn) mn = v;
            if (v > mx) mx = v;
        }

        minVal = mn;
        maxVal = mx;
        return true;
    }

    private static float ReadFloat(ReadOnlySpan<byte> row, IReadOnlyDictionary<string, IRacingVarDesc> vars, string name)
    {
        if (!vars.TryGetValue(name, out var d) || d.Offset < 0)
            return 0f;

        return d.Type switch
        {
            IRacingVarType.SinglePrecision when d.Offset + 4 <= row.Length => BinaryPrimitives.ReadSingleLittleEndian(row.Slice(d.Offset, 4)),
            IRacingVarType.DoublePrecision when d.Offset + 8 <= row.Length => (float)BinaryPrimitives.ReadDoubleLittleEndian(row.Slice(d.Offset, 8)),
            IRacingVarType.SignedInteger when d.Offset + 4 <= row.Length => BinaryPrimitives.ReadInt32LittleEndian(row.Slice(d.Offset, 4)),
            _ => 0f
        };
    }

    private static double ReadDouble(ReadOnlySpan<byte> row, IReadOnlyDictionary<string, IRacingVarDesc> vars, string name)
    {
        if (!vars.TryGetValue(name, out var d) || d.Offset < 0)
            return 0.0;

        return d.Type switch
        {
            IRacingVarType.DoublePrecision when d.Offset + 8 <= row.Length => BinaryPrimitives.ReadDoubleLittleEndian(row.Slice(d.Offset, 8)),
            IRacingVarType.SinglePrecision when d.Offset + 4 <= row.Length => BinaryPrimitives.ReadSingleLittleEndian(row.Slice(d.Offset, 4)),
            _ => 0.0
        };
    }

    private static int ReadInt(ReadOnlySpan<byte> row, IReadOnlyDictionary<string, IRacingVarDesc> vars, string name)
    {
        if (!vars.TryGetValue(name, out var d) || d.Offset < 0 || d.Offset + 4 > row.Length)
            return 0;

        return BinaryPrimitives.ReadInt32LittleEndian(row.Slice(d.Offset, 4));
    }

    private static bool ReadBool(ReadOnlySpan<byte> row, IReadOnlyDictionary<string, IRacingVarDesc> vars, string name)
    {
        if (!vars.TryGetValue(name, out var d) || d.Offset < 0 || d.Offset >= row.Length)
            return false;

        return row[d.Offset] != 0;
    }

    private static string ReadNullTerminatedAscii(ReadOnlySpan<byte> bytes)
    {
        int len = bytes.IndexOf((byte)0);
        if (len >= 0)
            bytes = bytes[..len];
        return Encoding.ASCII.GetString(bytes);
    }
}
