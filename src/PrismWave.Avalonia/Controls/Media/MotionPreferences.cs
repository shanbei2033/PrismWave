using System.Runtime.InteropServices;
using System.Text.Json;

namespace PrismWave.Avalonia.Controls.Media;

// Retain the persisted numeric values so existing preferences can be migrated.
internal enum PageMotionMode { Enabled, FollowSystem, Off }

internal static class MotionPreferences
{
    private static readonly string PreferencePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "ui_motion.json");
    private static PageMotionMode _mode = ReadMode(PreferencePath);
    internal static string? PersistencePathOverride { get; set; }
    internal static event EventHandler? Changed;

    internal static PageMotionMode Mode
    {
        get => _mode;
        set
        {
            if (!Enum.IsDefined(value)) return;
            // The former Follow-system value is resolved once; the app now exposes only On/Off.
            var next = value == PageMotionMode.FollowSystem
                ? (SystemAnimationsEnabled ? PageMotionMode.Enabled : PageMotionMode.Off) : value;
            if (_mode == next) return;
            _mode = next;
            var destination = PersistencePathOverride ?? PreferencePath;
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllText(temporary, JsonSerializer.Serialize(next));
                File.Move(temporary, destination, true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    internal static bool AnimationsEnabled
    {
        get => Mode == PageMotionMode.Enabled;
        set => Mode = value ? PageMotionMode.Enabled : PageMotionMode.Off;
    }

    private static bool SystemAnimationsEnabled => !OperatingSystem.IsWindows()
        || !SystemParametersInfo(0x1042, 0, out var enabled, 0) || enabled;

    internal static PageMotionMode ReadMode(string filePath)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<PageMotionMode>(File.ReadAllText(filePath));
            if (saved == PageMotionMode.Enabled || saved == PageMotionMode.Off) return saved;
            if (saved == PageMotionMode.FollowSystem)
                return SystemAnimationsEnabled ? PageMotionMode.Enabled : PageMotionMode.Off;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return PageMotionMode.Enabled;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter,
        [MarshalAs(UnmanagedType.Bool)] out bool enabled, uint flags);
}
