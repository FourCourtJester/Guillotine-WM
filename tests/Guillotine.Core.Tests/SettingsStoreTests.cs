using System.Text.Json.Nodes;
using Guillotine.Core;

namespace Guillotine.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("guillotine-tests-").FullName;
    private readonly string _user;
    private readonly string _legacy;
    private readonly SettingsStore _store;

    public SettingsStoreTests()
    {
        _user = Path.Combine(_folder, "appdata", "Guillotine", "settings.json");
        _legacy = Path.Combine(_folder, "settings.json");
        _store = new SettingsStore(_user, _legacy);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void WriteUser(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_user)!);
        File.WriteAllText(_user, json);
    }

    [Fact]
    public void Without_any_file_the_built_in_settings_apply()
    {
        _store.Load();

        Assert.Null(_store.LoadError);
        Assert.Equal("Heroes of the Storm", Assert.Single(_store.Settings.Games).Match);
        Assert.False(File.Exists(_user));
    }

    [Fact]
    public void The_first_save_keeps_the_built_in_games()
    {
        _store.Load();

        Assert.Null(_store.Save("hotkey", JsonValue.Create("Ctrl+Alt+H")));

        var settings = GuillotineSettings.Load(_user);
        Assert.Equal("Ctrl+Alt+H", settings.Hotkey);
        Assert.Equal("Heroes of the Storm", Assert.Single(settings.Games).Match);
    }

    [Fact]
    public void A_file_next_to_the_exe_is_imported_unchanged()
    {
        const string json = """{ "desiredWidth": 1920, /* mine */ "desiredHeight": 1080 }""";
        File.WriteAllText(_legacy, json);

        _store.Load();

        Assert.Equal(new PixelSize(1920, 1080), _store.Settings.DesiredSize);
        Assert.Equal(json, File.ReadAllText(_user));
        Assert.Equal(json, File.ReadAllText(_legacy));
    }

    [Fact]
    public void After_that_a_replaced_file_next_to_the_exe_is_ignored()
    {
        WriteUser("""{ "desiredWidth": 1920 }""");
        File.WriteAllText(_legacy, """{ "desiredWidth": 640 }""");

        _store.Load();

        Assert.Equal(1920, _store.Settings.DesiredWidth);
    }

    [Fact]
    public void Saving_keeps_other_settings()
    {
        WriteUser("""{ "desiredWidth": 1920, "somethingElse": 5, "games": [ { "match": "Wow" } ] }""");
        _store.Load();

        Assert.Null(_store.Save("usedSizes", new JsonObject { ["2494x1403"] = 1 }));

        Assert.Contains("somethingElse", File.ReadAllText(_user));
        Assert.Equal("Wow", Assert.Single(_store.Settings.Games).Match);
        Assert.Equal(1, _store.Settings.UsedSizes["2494x1403"]);
        Assert.Equal([_user], Directory.GetFiles(Path.GetDirectoryName(_user)!));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "defaultZone": "middle" }""")]
    [InlineData("""{ "usedSizes": { "big": 1 } }""")]
    [InlineData("""{ "hotkey": "Ctrl+Alt+G", "hotkey": "Ctrl+Alt+H", "defaultZone": "middle" }""")]
    public void A_broken_file_is_reported_and_never_overwritten(string json)
    {
        WriteUser(json);

        _store.Load();

        Assert.NotNull(_store.LoadError);
        Assert.Equal(GuillotineSettings.BuiltIn.ToJson(), _store.Settings.ToJson());
        Assert.NotNull(_store.Save("topmost", JsonValue.Create(true)));
        Assert.Equal(json, File.ReadAllText(_user));
    }
}
