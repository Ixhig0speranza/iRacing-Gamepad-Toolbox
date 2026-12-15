using System.Text.Json;
using System.Text.Json.Serialization;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Profiles;

public sealed record ToolboxConfigurationFile
{
    public const int CurrentSchemaVersion = 15;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public AppSettings Settings { get; init; } = new();
    public List<AppProfile> Profiles { get; init; } = [];
    public List<string> DeletedBuiltInIds { get; init; } = [];
}

/// <summary>
/// Persists, hot-loads, imports, exports, and car-matches iRacing 手柄工具箱 JSON profiles.
/// </summary>
public sealed class ProfileStore
{
    public static JsonSerializerOptions SerializerOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new PreferredTriggerRouteJsonConverter(), new JsonStringEnumConverter() }
    };

    private readonly string _configPath;

    public AppSettings Settings { get; private set; } = new();
    public List<AppProfile> Profiles { get; private set; } = [];
    private readonly HashSet<string> _deletedBuiltInIds = new(StringComparer.OrdinalIgnoreCase);

    public ProfileStore(string configPath)
    {
        _configPath = configPath;
        EnsureDefaults();
    }

    public void LoadOrCreate()
    {
        if (!File.Exists(_configPath))
        {
            EnsureDefaults();
            Save();
            return;
        }

        bool migrated = false;
        try
        {
            string json = File.ReadAllText(_configPath);
            var parsed = JsonSerializer.Deserialize<ToolboxConfigurationFile>(json, SerializerOptions);
            if (parsed is not null)
            {
                Settings = parsed.Settings ?? new AppSettings();
                Profiles = parsed.Profiles is { Count: > 0 } ? parsed.Profiles : [];
                _deletedBuiltInIds.Clear();
                if (parsed.DeletedBuiltInIds is { Count: > 0 })
                {
                    foreach (string delId in parsed.DeletedBuiltInIds)
                    {
                        if (!BuiltInProfiles.IsProtectedDefaultId(delId))
                            _deletedBuiltInIds.Add(delId);
                    }
                }

                // Migrate older built-in profiles cleanly to latest calibrated body/Xbox-trigger defaults
                if (parsed.SchemaVersion < ToolboxConfigurationFile.CurrentSchemaVersion)
                {
                    if (parsed.SchemaVersion < 13)
                        Profiles.RemoveAll(p => string.Equals(p.Id, "light-pure-vib", StringComparison.OrdinalIgnoreCase));

                    var freshBuiltIns = BuiltInProfiles.CreateAll().ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < Profiles.Count; i++)
                    {
                        if (freshBuiltIns.TryGetValue(Profiles[i].Id, out var updated))
                        {
                            var migratedProfile = Profiles[i] with
                            {
                                Name = updated.Name,
                                Description = updated.Description,
                                Triggers = Profiles[i].Triggers with { XboxOne = updated.Triggers.XboxOne },
                                XboxTriggers = Profiles[i].XboxTriggers ?? AppProfile.BuildDefaultXboxTriggers(Profiles[i].Triggers with { XboxOne = updated.Triggers.XboxOne })
                            };
                            if (parsed.SchemaVersion < 7)
                                migratedProfile = migratedProfile with { Body = updated.Body };
                            if (parsed.SchemaVersion < 11 && string.Equals(Profiles[i].Id, "lmu-style", StringComparison.OrdinalIgnoreCase))
                            {
                                migratedProfile = migratedProfile with
                                {
                                    Input = migratedProfile.Input with
                                    {
                                        LeftStick = updated.Input.LeftStick with
                                        {
                                            CenterOffsetX = migratedProfile.Input.LeftStick.CenterOffsetX,
                                            CenterOffsetY = migratedProfile.Input.LeftStick.CenterOffsetY
                                        }
                                    }
                                };
                            }
                            if (parsed.SchemaVersion < 12)
                            {
                                // v0.4 migration: disable constant straight-line EngineRpm cruise buzz, upgrade L/R slip separation,
                                // and update DS5 L2 mechanical sweet-spot frequencies while preserving user stick curves & offsets.
                                migratedProfile = migratedProfile with
                                {
                                    Triggers = migratedProfile.Triggers with
                                    {
                                        LeftTrigger = migratedProfile.Triggers.LeftTrigger with
                                        {
                                            AbsPulse = migratedProfile.Triggers.LeftTrigger.AbsPulse with
                                            {
                                                MinFrequencyHz = updated.Triggers.LeftTrigger.AbsPulse.MinFrequencyHz,
                                                MaxFrequencyHz = updated.Triggers.LeftTrigger.AbsPulse.MaxFrequencyHz
                                            },
                                            NonAbsLockup = migratedProfile.Triggers.LeftTrigger.NonAbsLockup with
                                            {
                                                MinFrequencyHz = updated.Triggers.LeftTrigger.NonAbsLockup.MinFrequencyHz,
                                                MaxFrequencyHz = updated.Triggers.LeftTrigger.NonAbsLockup.MaxFrequencyHz
                                            }
                                        }
                                    },
                                    Body = migratedProfile.Body with
                                    {
                                        RightHighMotorGain = updated.Body.RightHighMotorGain,
                                        TireSlipPanStrength = updated.Body.TireSlipPanStrength,
                                        KerbImpactPanStrength = updated.Body.KerbImpactPanStrength,
                                        AsymmetricMotorCompensation = updated.Body.AsymmetricMotorCompensation,
                                        EngineRpm = migratedProfile.Body.EngineRpm with { Enabled = false }
                                    }
                                };
                            }
                            if (parsed.SchemaVersion < 14)
                            {
                                // v0.5 unified 72% steering max output across built-ins while preserving any user-customized ceiling
                                float curMax = migratedProfile.Input.LeftStick.MaxOutputX;
                                bool wasLegacyFactoryCeiling = curMax <= 0.01f || curMax >= 0.995f || Math.Abs(curMax - 0.68f) < 0.005f;
                                if (wasLegacyFactoryCeiling)
                                {
                                    migratedProfile = migratedProfile with
                                    {
                                        Input = migratedProfile.Input with
                                        {
                                            LeftStick = migratedProfile.Input.LeftStick with
                                            {
                                                MaxOutputX = BuiltInProfiles.DefaultSteeringMaxOutputX
                                            }
                                        }
                                    };
                                }
                            }
                            if (parsed.SchemaVersion < 15 &&
                                string.Equals(Profiles[i].Id, "dse-soft-linear", StringComparison.OrdinalIgnoreCase))
                            {
                                migratedProfile = migratedProfile with { Body = updated.Body };
                            }
                            Profiles[i] = migratedProfile;
                        }
                        else if (Profiles[i].XboxTriggers is null)
                        {
                            Profiles[i] = Profiles[i] with
                            {
                                XboxTriggers = AppProfile.BuildDefaultXboxTriggers(Profiles[i].Triggers)
                            };
                        }
                    }
                    migrated = true;
                }
            }
        }
        catch
        {
            // Preserve safety if file was corrupted externally
            EnsureDefaults();
        }

        EnsureDefaults();
        if (migrated)
            Save();
    }

    public void Save()
    {
        string? dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var file = new ToolboxConfigurationFile
        {
            SchemaVersion = ToolboxConfigurationFile.CurrentSchemaVersion,
            Settings = Settings,
            Profiles = Profiles,
            DeletedBuiltInIds = _deletedBuiltInIds.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList()
        };

        string json = JsonSerializer.Serialize(file, SerializerOptions);
        File.WriteAllText(_configPath, json);
    }

    public void UpdateSettings(AppSettings settings)
    {
        Settings = settings;
        Save();
    }

    public void UpsertProfile(AppProfile profile)
    {
        _deletedBuiltInIds.Remove(profile.Id);
        int idx = Profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            Profiles[idx] = profile;
        else
            Profiles.Add(profile);
        Save();
    }

    public bool DeleteProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || BuiltInProfiles.IsProtectedDefaultId(profileId))
            return false;

        int removed = Profiles.RemoveAll(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
            return false;

        if (BuiltInProfiles.IsBuiltInId(profileId))
            _deletedBuiltInIds.Add(profileId);

        EnsureDefaults();
        if (string.Equals(Settings.ActiveProfileId, profileId, StringComparison.OrdinalIgnoreCase))
            Settings = Settings with { ActiveProfileId = Profiles[0].Id };

        Save();
        return true;
    }

    public AppProfile GetActiveProfile()
    {
        return Profiles.FirstOrDefault(p => string.Equals(p.Id, Settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase))
               ?? Profiles.FirstOrDefault()
               ?? BuiltInProfiles.CreateIRacingNative();
    }

    public AppProfile? MatchProfileForCar(SessionMetadata session)
    {
        if (string.IsNullOrWhiteSpace(session.CarPath) && string.IsNullOrWhiteSpace(session.CarScreenName))
            return null;

        string haystack = $"{session.CarPath} {session.CarScreenName} {session.CarClassShortName}";
        foreach (var profile in Profiles)
        {
            if (profile.CarMatchKeywords is not { Count: > 0 })
                continue;

            foreach (var keyword in profile.CarMatchKeywords)
            {
                if (!string.IsNullOrWhiteSpace(keyword) &&
                    haystack.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return profile;
                }
            }
        }
        return null;
    }

    public static string ExportProfileJson(AppProfile profile) => JsonSerializer.Serialize(profile, SerializerOptions);

    public static AppProfile? ImportProfileJson(string json) => JsonSerializer.Deserialize<AppProfile>(json, SerializerOptions);

    private void EnsureDefaults()
    {
        foreach (var builtIn in BuiltInProfiles.CreateAll())
        {
            if (!BuiltInProfiles.IsProtectedDefaultId(builtIn.Id) && _deletedBuiltInIds.Contains(builtIn.Id))
                continue;
            if (!Profiles.Any(p => string.Equals(p.Id, builtIn.Id, StringComparison.OrdinalIgnoreCase)))
                Profiles.Add(builtIn);
        }

        if (!Profiles.Any(p => string.Equals(p.Id, Settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase)))
            Settings = Settings with { ActiveProfileId = Profiles[0].Id };
    }
}
