using System.Text;
using System.Text.Json;
using Companion.Core.Actions;
using Companion.Core.Protocol;

namespace Companion.Core.Tests;

/// <summary>
/// The built-in action catalog (src/shared/actions/catalog-v1.json) is only data for the phone: every
/// entry must pass the host's own validation of <c>action.run</c>, with no special treatment.
/// </summary>
public sealed class ActionCatalogTests
{
    private static readonly JsonElement Catalog = Load();

    public static TheoryData<string> Ids => [.. Catalog.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("id").GetString()!)];

    [Theory]
    [MemberData(nameof(Ids))]
    public void Every_built_in_action_is_a_valid_action_run(string id)
    {
        var entry = Catalog.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == id);
        var message = $"{{\"v\":1,\"type\":\"action.run\",\"seq\":1,\"action\":{entry.GetProperty("action").GetRawText()}}}";

        var result = ClientMessageParser.Parse(Encoding.UTF8.GetBytes(message));

        Assert.True(result.IsSuccess, $"{id}: {result.Detail}");
        var run = Assert.IsType<ActionRunMessage>(result.Message);
        Assert.Equal(ActionTier.InputEquivalent, run.Action.Tier);
        Assert.NotEmpty(Assert.IsType<KeysAction>(run.Action).Chords);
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

    private static JsonElement Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "actions", "catalog-v1.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }
}
