using System.Text;
using System.Text.Json;
using Companion.Core.Actions;
using Companion.Core.Context;
using Companion.Core.Protocol;

namespace Companion.Core.Tests;

/// <summary>
/// The built-in action catalog (src/shared/actions/catalog-v1.json) is only data for the phone: every
/// entry must pass the host's own validation of <c>action.run</c>, with no special treatment.
/// </summary>
public sealed class ActionCatalogTests
{
    private static readonly JsonElement Catalog = Load("catalog-v1.json");
    private static readonly JsonElement Profiles = Load("profiles-v1.json");

    public static TheoryData<string> Ids => [.. Catalog.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()!)];

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_built_in_action_is_a_valid_action_run(string id)
    {
        var entry = Catalog.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);
        var action = entry.GetProperty("action");
        if (action.ValueKind == JsonValueKind.Null)
        {
            // No default key (M1.5): only the user's own key runs it, and that is validated like any action.
            Assert.True(entry.TryGetProperty("configurable", out var configurable) && configurable.GetBoolean(), $"{id} has no key and isn't configurable");
            return;
        }

        var app = entry.TryGetProperty("app", out var appElement) ? $",\"app\":{appElement.GetRawText()}" : string.Empty;
        var message = $"{{\"v\":1,\"type\":\"action.run\",\"seq\":1,\"action\":{action.GetRawText()}{app}}}";

        var result = ClientMessageParser.Parse(Encoding.UTF8.GetBytes(message));

        Assert.True(result.IsSuccess, $"{id}: {result.Detail}");
        var run = Assert.IsType<ActionRunMessage>(result.Message);
        Assert.Equal(ActionTier.InputEquivalent, run.Action.Tier);
        Assert.NotEmpty(Assert.IsType<KeysAction>(run.Action).Chords);
        Assert.Equal(appElement.ValueKind == JsonValueKind.String ? appElement.GetString() : null, run.App);
    }

    [Fact]
    public void App_actions_belong_to_a_known_app_and_sit_in_its_group()
    {
        var apps = Catalog.GetProperty("actions").EnumerateArray().Where(a => a.TryGetProperty("app", out _)).ToList();

        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.Contains(a.GetProperty("app").GetString(), KnownApps.All));
        Assert.All(apps, a => Assert.Equal(a.GetProperty("app").GetString(), a.GetProperty("group").GetString()));
        Assert.All(apps, a => Assert.StartsWith(a.GetProperty("app").GetString() + "-", a.GetProperty("id").GetString(), StringComparison.Ordinal));
        // 'since' only qualifies a default key the user may replace.
        Assert.All(
            Catalog.GetProperty("actions").EnumerateArray().Where(a => a.TryGetProperty("since", out _)),
            a => Assert.True(a.GetProperty("configurable").GetBoolean() && a.GetProperty("since").GetInt32() > 0));
    }

    [Fact]
    public void Built_in_profiles_cover_the_known_apps_and_rows_use_only_valid_actions()
    {
        var actions = Catalog.GetProperty("actions").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetString()!, a => a);
        var profiles = Profiles.GetProperty("profiles").EnumerateArray().ToList();
        var limit = Profiles.GetProperty("rowLimit").GetInt32();

        Assert.Equal(1, Profiles.GetProperty("version").GetInt32());
        Assert.Equal(KnownApps.All, Profiles.GetProperty("apps").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        Assert.Equal(["general", .. KnownApps.All], profiles.Select(p => p.GetProperty("id").GetString()));
        foreach (var profile in profiles)
        {
            var app = profile.GetProperty("app").GetString();
            var row = profile.GetProperty("row").EnumerateArray().Select(i => i.GetString()!).ToList();
            Assert.InRange(row.Count, 1, limit);
            Assert.Equal(row.Count, row.Distinct().Count());
            foreach (var id in row)
            {
                Assert.True(actions.TryGetValue(id, out var action), $"{id} isn't in the catalog");
                // A row holds its own app's actions or general ones, never another app's.
                var owner = action.TryGetProperty("app", out var a) ? a.GetString() : null;
                Assert.True(owner is null || owner == app, $"{id} belongs to {owner}, not {app}");
            }
        }
    }

    [Fact]
    public void Ids_are_unique_labels_present_and_groups_known()
    {
        var actions = Catalog.GetProperty("actions").EnumerateArray().ToList();
        var groups = Catalog.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("id").GetString()).ToHashSet();

        Assert.Equal(1, Catalog.GetProperty("version").GetInt32());
        Assert.Equal(actions.Count, actions.Select(a => a.GetProperty("id").GetString()).Distinct().Count());
        Assert.All(actions, a => Assert.Matches("^[a-z0-9-]{1,32}$", a.GetProperty("id").GetString()));
        Assert.All(actions, a => Assert.False(string.IsNullOrWhiteSpace(a.GetProperty("label").GetString())));
        Assert.All(actions, a => Assert.Contains(a.GetProperty("group").GetString(), groups));
    }

    [Fact]
    public void The_catalog_has_the_shortcuts_M1_2_promises()
    {
        var ids = Catalog.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()).ToHashSet();

        Assert.All(["copy", "paste", "undo", "select-all", "switch-app", "show-desktop"], id => Assert.Contains(id, ids));
    }

    private static JsonElement Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "actions", name);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}
