using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarCountdown.Core.Calendar;
using TaskbarCountdown.Core.Models;

namespace TaskbarCountdown.Core.Storage;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppStateDocument))]
[JsonSerializable(typeof(CountdownItem))]
[JsonSerializable(typeof(TaskbarSettings))]
[JsonSerializable(typeof(HolidayCalendarConfig))]
[JsonSerializable(typeof(RecurrenceRule))]
[JsonSerializable(typeof(OnceRule))]
[JsonSerializable(typeof(SolarAnnualRule))]
[JsonSerializable(typeof(LunarAnnualRule))]
[JsonSerializable(typeof(MonthlyRule))]
[JsonSerializable(typeof(WeeklyRule))]
public sealed partial class AppJsonContext : JsonSerializerContext;

public sealed class AppDataStore
{
    public string StateFilePath { get; }

    public AppDataStore(string? customDirectory = null)
    {
        string baseDir = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TaskbarCountdown");
        Directory.CreateDirectory(baseDir);
        StateFilePath = Path.Combine(baseDir, "state.json");
    }

    public AppStateDocument LoadOrCreateDefault(DateTime nowLocal)
    {
        if (File.Exists(StateFilePath))
        {
            try
            {
                byte[] utf8Bytes = File.ReadAllBytes(StateFilePath);
                var doc = JsonSerializer.Deserialize(utf8Bytes, AppJsonContext.Default.AppStateDocument);
                if (doc is not null)
                {
                    bool changed = false;
                    if (doc.SchemaVersion < 3)
                    {
                        doc = doc with
                        {
                            SchemaVersion = 3,
                            Settings = doc.Settings with
                            {
                                Anchor = DockAnchor.TaskbarLeft
                            }
                        };
                        changed = true;
                    }

                    if (doc.SchemaVersion < 4)
                    {
                        HolidayCalendarConfig mergedHolidays = doc.Holidays.StatutoryHolidays.Count == 0 && doc.Holidays.AdjustedWorkdays.Count == 0
                            ? BuiltInHolidayPresets.GetDefaultHolidayConfig()
                            : doc.Holidays;

                        doc = doc with
                        {
                            SchemaVersion = 4,
                            Holidays = mergedHolidays,
                            Settings = doc.Settings with
                            {
                                EnableGlobalHotkey = true,
                                EnableHoverTooltip = true,
                                BuiltInHolidayYear = BuiltInHolidayPresets.SupportedPresetYear
                            }
                        };
                        changed = true;
                    }

                    if (doc.SchemaVersion < 5)
                    {
                        doc = doc with
                        {
                            SchemaVersion = 5,
                            Settings = doc.Settings with
                            {
                                Backdrop = doc.Settings.Backdrop == BackdropMode.Acrylic
                                    ? BackdropMode.Mica
                                    : doc.Settings.Backdrop
                            }
                        };
                        changed = true;
                    }

                    if (changed)
                    {
                        Save(doc);
                    }

                    return doc;
                }
            }
            catch
            {
                // Preserve corrupted file as .bak before regenerating clean defaults
                string backup = StateFilePath + $".corrupt-{nowLocal:yyyyMMddHHmmss}.bak";
                try
                {
                    File.Copy(StateFilePath, backup, overwrite: true);
                }
                catch
                {
                    // Best-effort backup
                }
            }
        }

        AppStateDocument defaults = CreateDefaultState(nowLocal);
        Save(defaults);
        return defaults;
    }

    public void Save(AppStateDocument document)
    {
        string? directory = Path.GetDirectoryName(StateFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = StateFilePath + ".tmp";
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, AppJsonContext.Default.AppStateDocument);
        File.WriteAllBytes(tempPath, jsonBytes);
        File.Move(tempPath, StateFilePath, overwrite: true);
    }

    /// <summary>
    /// Exports a Zstandard-compressed (.tpp.zst) snapshot leveraging .NET 11 native ZstandardStream.
    /// </summary>
    public static void ExportCompressedBackup(AppStateDocument document, string destinationPath)
    {
        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, AppJsonContext.Default.AppStateDocument);
        using FileStream fileStream = File.Create(destinationPath);
        using ZstandardStream zstdStream = new(fileStream, CompressionLevel.Optimal);
        zstdStream.Write(jsonBytes);
    }

    public static AppStateDocument? ImportCompressedBackup(string sourcePath)
    {
        using FileStream fileStream = File.OpenRead(sourcePath);
        using ZstandardStream zstdStream = new(fileStream, CompressionMode.Decompress);
        return JsonSerializer.Deserialize(zstdStream, AppJsonContext.Default.AppStateDocument);
    }

    public static void ExportAnyFormat(AppStateDocument document, string destinationPath)
    {
        if (destinationPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, AppJsonContext.Default.AppStateDocument);
            File.WriteAllBytes(destinationPath, jsonBytes);
            return;
        }

        ExportCompressedBackup(document, destinationPath);
    }

    public static AppStateDocument? ImportBackupAnyFormat(string sourcePath)
    {
        if (sourcePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            byte[] bytes = File.ReadAllBytes(sourcePath);
            return JsonSerializer.Deserialize(bytes, AppJsonContext.Default.AppStateDocument);
        }

        return ImportCompressedBackup(sourcePath);
    }

    public static AppStateDocument CreateDefaultState(DateTime nowLocal)
    {
        var today = DateOnly.FromDateTime(nowLocal);
        var nextYear = new DateOnly(today.Year + 1, 1, 1);

        return new AppStateDocument
        {
            Holidays = BuiltInHolidayPresets.GetDefaultHolidayConfig(),
            Events =
            [
                new CountdownItem
                {
                    Title = "元旦",
                    IconGlyph = "repeat",
                    Rule = new SolarAnnualRule(1, 1),
                    PinnedToTaskbar = true,
                    SortOrder = 0,
                    Accent = AccentPreset.SkyBlue,
                    WarningDaysThreshold = 7,
                    CycleAnchorDate = new DateOnly(nextYear.Year - 1, 1, 1)
                },
                new CountdownItem
                {
                    Title = "春节",
                    IconGlyph = "lunar",
                    Rule = new LunarAnnualRule(1, 1),
                    PinnedToTaskbar = true,
                    SortOrder = 1,
                    Accent = AccentPreset.Coral,
                    WarningDaysThreshold = 7
                },
                new CountdownItem
                {
                    Title = "周末",
                    IconGlyph = "workday",
                    Rule = new WeeklyRule(DayOfWeek.Saturday),
                    PinnedToTaskbar = false,
                    SortOrder = 2,
                    Accent = AccentPreset.Emerald,
                    DisplayMode = CountdownDisplayMode.WorkdaysOnly,
                    WarningDaysThreshold = 1
                }
            ]
        };
    }
}
