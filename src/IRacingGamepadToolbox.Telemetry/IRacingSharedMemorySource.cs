using System.IO.MemoryMappedFiles;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Telemetry;

/// <summary>
/// Live Windows Shared Memory reader for iRacing (Local\IRSDKMemMapFileName).
/// Handles hot-attach when iRacing launches and clean auto-detach when iRacing exits.
/// </summary>
public sealed class IRacingSharedMemorySource : ITelemetrySource
{
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _accessor;
    private byte[] _headerScratch = new byte[128];
    private byte[] _rowScratch = Array.Empty<byte>();
    private byte[] _varTableScratch = Array.Empty<byte>();
    private byte[] _yamlScratch = Array.Empty<byte>();

    private Dictionary<string, IRacingVarDesc> _vars = new(StringComparer.Ordinal);
    private int _lastNumVars = -1;
    private int _lastVarHeaderOffset = -1;
    private int _lastSessionUpdate = -1;
    private int _lastTick = -1;
    private DateTime _lastTickUtc = DateTime.MinValue;
    private DateTime _lastProbeUtc = DateTime.MinValue;

    public string SourceName => "iRacing Shared Memory";
    public bool IsConnected { get; private set; }
    public SessionMetadata CurrentSession { get; private set; } = SessionMetadata.Empty;

    public bool TryReadFrame(out TelemetryFrame frame)
    {
        frame = default;

        if (!EnsureOpened())
            return false;

        try
        {
            if (_accessor is null)
                return false;

            _accessor.ReadArray(0, _headerScratch, 0, _headerScratch.Length);
            if (!IRacingSharedMemoryParser.TryParseHeader(_headerScratch, out var header))
            {
                Disconnect();
                return false;
            }

            if ((header.Status & IRacingSharedMemoryParser.StatusConnectedFlag) == 0)
            {
                IsConnected = false;
                return false;
            }

            // Refresh variable table whenever schema changes
            if (header.NumVars != _lastNumVars || header.VarHeaderOffset != _lastVarHeaderOffset)
            {
                int varBytes = header.NumVars * IRacingSharedMemoryParser.VarHeaderBytes;
                if (varBytes > 0 && varBytes < 4 * 1024 * 1024)
                {
                    if (_varTableScratch.Length < varBytes)
                        _varTableScratch = new byte[varBytes];

                    _accessor.ReadArray(header.VarHeaderOffset, _varTableScratch, 0, varBytes);
                    // Build lightweight shifted header referencing offset 0 of scratch
                    var localHeader = header with { VarHeaderOffset = 0 };
                    _vars = IRacingSharedMemoryParser.ParseVariableTable(_varTableScratch.AsSpan(0, varBytes), in localHeader);
                    _lastNumVars = header.NumVars;
                    _lastVarHeaderOffset = header.VarHeaderOffset;
                }
            }

            // Refresh SessionInfo YAML only when SessionInfoUpdate increments
            if (header.SessionInfoUpdate != _lastSessionUpdate && header.SessionInfoLen > 0 && header.SessionInfoLen < 4 * 1024 * 1024)
            {
                if (_yamlScratch.Length < header.SessionInfoLen)
                    _yamlScratch = new byte[header.SessionInfoLen];

                _accessor.ReadArray(header.SessionInfoOffset, _yamlScratch, 0, header.SessionInfoLen);
                var yamlHeader = header with { SessionInfoOffset = 0 };
                string yaml = IRacingSharedMemoryParser.ReadSessionYaml(_yamlScratch.AsSpan(0, header.SessionInfoLen), in yamlHeader);
                CurrentSession = IRacingSessionYamlParser.Parse(yaml, header.SessionInfoUpdate);
                _lastSessionUpdate = header.SessionInfoUpdate;
            }

            // Select newest triple/quad buffer and perform lock-free double-check on tickCount
            int bestIdx = -1;
            int bestTick = int.MinValue;
            int bestOffset = 0;

            for (int i = 0; i < header.NumBufs; i++)
            {
                int pos = IRacingSharedMemoryParser.HeaderCoreBytes + (i * IRacingSharedMemoryParser.VarBufBytes);
                int tick = BitConverter.ToInt32(_headerScratch, pos);
                int offset = BitConverter.ToInt32(_headerScratch, pos + 4);
                if (offset > 0 && tick >= bestTick)
                {
                    bestTick = tick;
                    bestOffset = offset;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0 || header.BufLen <= 0 || header.BufLen > 512 * 1024)
                return false;

            if (_rowScratch.Length < header.BufLen)
                _rowScratch = new byte[header.BufLen];

            // Retry up to 2 times if iRacing overwrote this slot mid-copy
            for (int attempt = 0; attempt < 2; attempt++)
            {
                _accessor.ReadArray(bestOffset, _rowScratch, 0, header.BufLen);
                int pos = IRacingSharedMemoryParser.HeaderCoreBytes + (bestIdx * IRacingSharedMemoryParser.VarBufBytes);
                int verifyTick = _accessor.ReadInt32(pos);
                if (verifyTick == bestTick)
                    break;
                bestTick = verifyTick;
            }

            if (bestTick != _lastTick)
            {
                _lastTick = bestTick;
                _lastTickUtc = DateTime.UtcNow;
            }
            else if (_lastTickUtc != DateTime.MinValue && (DateTime.UtcNow - _lastTickUtc).TotalSeconds > 3.0)
            {
                // Stale memory map after iRacing closed
                Disconnect();
                return false;
            }

            IsConnected = true;
            frame = IRacingSharedMemoryParser.DecodeFrame(_rowScratch.AsSpan(0, header.BufLen), bestTick, _vars);
            return true;
        }
        catch
        {
            Disconnect();
            return false;
        }
    }

    private bool EnsureOpened()
    {
        if (_accessor is not null)
            return true;

        if ((DateTime.UtcNow - _lastProbeUtc).TotalMilliseconds < 500)
            return false;

        _lastProbeUtc = DateTime.UtcNow;

        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            _mmf = MemoryMappedFile.OpenExisting(TelemetryModuleInfo.SharedMemoryMapName, MemoryMappedFileRights.Read);
            _accessor = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            _lastNumVars = -1;
            _lastSessionUpdate = -1;
            _lastTick = -1;
            _lastTickUtc = DateTime.UtcNow;
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch
        {
            Disconnect();
            return false;
        }
    }

    private void Disconnect()
    {
        IsConnected = false;
        _accessor?.Dispose();
        _accessor = null;
        _mmf?.Dispose();
        _mmf = null;
        _vars.Clear();
        _lastNumVars = -1;
        _lastVarHeaderOffset = -1;
        _lastSessionUpdate = -1;
        _lastTick = -1;
        CurrentSession = SessionMetadata.Empty;
    }

    public void Dispose() => Disconnect();
}
