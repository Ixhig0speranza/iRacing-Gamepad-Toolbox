using System.Globalization;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Telemetry;

/// <summary>
/// Clean-room, zero-dependency lightweight parser for iRacing's SessionInfo YAML string.
/// Extracts track name, player CarIdx, car path/name/class, and engine shift/redline RPM thresholds.
/// </summary>
public static class IRacingSessionYamlParser
{
    public static SessionMetadata Parse(string yaml, int sessionInfoUpdate = 0)
    {
        if (string.IsNullOrWhiteSpace(yaml))
            return SessionMetadata.Empty with { SessionInfoUpdate = sessionInfoUpdate };

        string trackName = string.Empty;
        string trackConfig = string.Empty;
        int playerCarIdx = -1;
        float idleRpm = 1200f;
        float firstRpm = 6800f;
        float blinkRpm = 7800f;
        float redlineRpm = 8000f;

        string carPath = string.Empty;
        string carScreenName = string.Empty;
        string carClassShort = string.Empty;

        string section = string.Empty;
        bool inDriversList = false;
        int currentDriverIdx = -1;
        string curPath = string.Empty;
        string curScreen = string.Empty;
        string curClass = string.Empty;

        using var reader = new StringReader(yaml);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            if (rawLine.Length == 0 || rawLine[0] == '#' || rawLine == "---" || rawLine == "...")
                continue;

            int indent = CountLeadingSpaces(rawLine);
            ReadOnlySpan<char> trimmed = rawLine.AsSpan(indent).TrimEnd();
            if (trimmed.IsEmpty)
                continue;

            if (indent == 0 && trimmed[^1] == ':')
            {
                FlushDriverIfMatched(ref carPath, ref carScreenName, ref carClassShort, playerCarIdx, currentDriverIdx, curPath, curScreen, curClass);
                section = trimmed[..^1].ToString();
                inDriversList = false;
                currentDriverIdx = -1;
                continue;
            }

            if (section == "WeekendInfo")
            {
                if (TrySplitKeyValue(trimmed, out var k, out var v))
                {
                    if (k.Equals("TrackDisplayName", StringComparison.Ordinal))
                        trackName = Unquote(v);
                    else if (k.Equals("TrackConfigName", StringComparison.Ordinal))
                        trackConfig = Unquote(v);
                }
            }
            else if (section == "DriverInfo")
            {
                if (indent is >= 1 and <= 2 && trimmed.Equals("Drivers:", StringComparison.Ordinal))
                {
                    inDriversList = true;
                    currentDriverIdx = -1;
                    continue;
                }

                if (!inDriversList)
                {
                    if (TrySplitKeyValue(trimmed, out var k, out var v))
                    {
                        if (k.Equals("DriverCarIdx", StringComparison.Ordinal) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                            playerCarIdx = idx;
                        else if (k.Equals("DriverCarIdleRPM", StringComparison.Ordinal) && TryParseFloat(v, out float f1))
                            idleRpm = f1;
                        else if (k.Equals("DriverCarSLFirstRPM", StringComparison.Ordinal) && TryParseFloat(v, out float f2))
                            firstRpm = f2;
                        else if (k.Equals("DriverCarSLBlinkRPM", StringComparison.Ordinal) && TryParseFloat(v, out float f3))
                            blinkRpm = f3;
                        else if (k.Equals("DriverCarRedLine", StringComparison.Ordinal) && TryParseFloat(v, out float f4))
                            redlineRpm = f4;
                    }
                }
                else
                {
                    if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                    {
                        FlushDriverIfMatched(ref carPath, ref carScreenName, ref carClassShort, playerCarIdx, currentDriverIdx, curPath, curScreen, curClass);
                        currentDriverIdx = -1;
                        curPath = string.Empty;
                        curScreen = string.Empty;
                        curClass = string.Empty;
                        trimmed = trimmed[2..].TrimStart();
                    }

                    if (TrySplitKeyValue(trimmed, out var k, out var v))
                    {
                        if (k.Equals("CarIdx", StringComparison.Ordinal) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                            currentDriverIdx = idx;
                        else if (k.Equals("CarPath", StringComparison.Ordinal))
                            curPath = Unquote(v);
                        else if (k.Equals("CarScreenName", StringComparison.Ordinal))
                            curScreen = Unquote(v);
                        else if (k.Equals("CarClassShortName", StringComparison.Ordinal))
                            curClass = Unquote(v);
                    }
                }
            }
        }

        FlushDriverIfMatched(ref carPath, ref carScreenName, ref carClassShort, playerCarIdx, currentDriverIdx, curPath, curScreen, curClass);

        if (blinkRpm <= firstRpm)
            blinkRpm = Math.Max(firstRpm + 300f, redlineRpm * 0.96f);

        return new SessionMetadata
        {
            SessionInfoUpdate = sessionInfoUpdate,
            TrackDisplayName = trackName,
            TrackConfigName = trackConfig,
            PlayerCarIdx = playerCarIdx,
            CarPath = carPath,
            CarScreenName = carScreenName,
            CarClassShortName = carClassShort,
            IdleRpm = idleRpm,
            ShiftLightFirstRpm = firstRpm,
            ShiftLightBlinkRpm = blinkRpm,
            RedlineRpm = redlineRpm
        };
    }

    private static void FlushDriverIfMatched(
        ref string carPath, ref string carScreen, ref string carClass,
        int playerIdx, int curIdx, string path, string screen, string cls)
    {
        if (playerIdx >= 0 && curIdx == playerIdx)
        {
            carPath = path;
            carScreen = screen;
            carClass = cls;
        }
    }

    private static int CountLeadingSpaces(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] == ' ')
            i++;
        return i;
    }

    private static bool TrySplitKeyValue(ReadOnlySpan<char> line, out ReadOnlySpan<char> key, out ReadOnlySpan<char> value)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            key = default;
            value = default;
            return false;
        }

        key = line[..colon].Trim();
        value = colon + 1 < line.Length ? line[(colon + 1)..].Trim() : ReadOnlySpan<char>.Empty;
        return !key.IsEmpty;
    }

    private static string Unquote(ReadOnlySpan<char> s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1].ToString();
        return s.ToString();
    }

    private static bool TryParseFloat(ReadOnlySpan<char> s, out float value) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
