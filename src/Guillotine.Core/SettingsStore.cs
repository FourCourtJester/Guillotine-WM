using System.Text.Json;
using System.Text.Json.Nodes;

namespace Guillotine.Core;

/// <summary>
/// Loads and updates the user's settings.json in %APPDATA%\Guillotine, where unzipping a new version
/// cannot overwrite it. Until that file exists, a settings.json next to the exe (where versions before
/// 0.4.0 kept it) is imported; without either, the built-in settings apply. Updates change only the
/// keys they touch, so the user's other settings and games are kept.
/// </summary>
public sealed class SettingsStore(string userPath, string legacyPath)
{
    public static readonly string DefaultUserPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Guillotine", "settings.json");
    public static readonly string DefaultLegacyPath = Path.Combine(AppContext.BaseDirectory, "settings.json");

    public SettingsStore() : this(DefaultUserPath, DefaultLegacyPath)
    {
    }

    public GuillotineSettings Settings { get; private set; } = GuillotineSettings.BuiltIn;
    public string? LoadError { get; private set; }

    public void Load()
    {
        LoadError = null;
        Settings = GuillotineSettings.BuiltIn;

        bool import = !File.Exists(userPath);
        var source = import ? legacyPath : userPath;
        if (!File.Exists(source))
            return;

        try
        {
            var json = File.ReadAllText(source);
            Settings = GuillotineSettings.FromJson(json);
            if (import)
                TryImport(json);
        }
        catch (Exception ex) when (IsSettingsProblem(ex))
        {
            LoadError = $"{source}: {ex.Message}";
        }
    }

    /// <summary>Sets one top-level key and saves. Returns an error message, or null on success.</summary>
    public string? Save(string key, JsonNode? value)
    {
        try
        {
            var source = File.Exists(userPath) ? userPath : legacyPath;
            var root = ParseObject(File.Exists(source) ? File.ReadAllText(source) : GuillotineSettings.BuiltInJson);
            root[key] = value;
            var json = root.ToJsonString(GuillotineSettings.JsonOptions);

            // Checked before writing, so a file that cannot be loaded again is never saved.
            var settings = GuillotineSettings.FromJson(json);
            Write(json);
            Settings = settings;
            return null;
        }
        catch (Exception ex) when (IsSettingsProblem(ex))
        {
            return $"Could not save {userPath}: {ex.Message}";
        }
    }

    private void TryImport(string json)
    {
        try
        {
            Write(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The settings are loaded all the same; the next Save reports the problem.
        }
    }

    /// <summary>Replaces the file in one step, so an interruption (such as Windows shutting down) cannot leave half a file.</summary>
    private void Write(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(userPath)!);
        var temporary = userPath + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, userPath, overwrite: true);
    }

    // ArgumentException: JsonObject reports a key that appears twice that way.
    private static bool IsSettingsProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException
            or ArgumentException or InvalidOperationException;

    private static JsonObject ParseObject(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) as JsonObject ?? new JsonObject();
}
