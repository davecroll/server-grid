using System.Text.Json;
using System.Text.Json.Nodes;

namespace ServerGrid.Tests;

/// <summary>Wire format and validation: the JS package's contract fixtures must parse and validate against the sample schema.</summary>
public class ProtocolTests
{
    private static readonly string FixtureDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../contracts/fixtures"));

    public static TheoryData<string> Fixtures => new(Directory.GetFiles(FixtureDir, "*.json").Select(Path.GetFileName).Order()!);

    [Theory, MemberData(nameof(Fixtures))]
    public async Task Contract_fixture_queries_are_valid_against_the_sample_schema(string file)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureDir, file)))!;
        var query = json["query"]!.Deserialize<GridQuery>(ServerGridJson.Options)!;

        var grid = TestGrids.InMemory();
        var normalized = GridQueryNormalizer.Normalize(query, grid.Schema, grid.Limits);
        var result = await grid.Rows(query);

        Assert.Equal(normalized.IsGroupLevel, result.Groups is not null);
        Assert.NotNull(result.RowCount);
    }

    [Fact]
    public void Filter_tree_round_trips_with_type_discriminator()
    {
        const string json = """
            {"startRow":0,"endRow":50,"filter":{"filters":[{"type":"condition","column":"trader","operator":"contains","value":"smith"},
             {"type":"set","column":"desk","values":["FX",null],"exclude":true}],"type":"and"},
             "sort":[{"column":"tradeDate","direction":"desc"}],"groupBy":["region"],"groupKeys":[],"aggregates":[{"column":"notional","func":"sum"}]}
            """;
        var query = JsonSerializer.Deserialize<GridQuery>(json, ServerGridJson.Options)!;
        var and = Assert.IsType<AndFilter>(query.Filter);
        Assert.Equal(FilterOperator.Contains, Assert.IsType<ConditionFilter>(and.Filters[0]).Operator);
        Assert.True(Assert.IsType<SetFilter>(and.Filters[1]).Exclude);
        Assert.Equal(SortDirection.Desc, query.Sort[0].Direction);
        Assert.Equal(GridAggFunc.Sum, query.Aggregates[0].Func);

        var back = JsonSerializer.Serialize(query, ServerGridJson.Options);
        Assert.Contains("\"type\":\"and\"", back);
        Assert.Contains("\"operator\":\"contains\"", back);
    }

    [Fact]
    public void Normalizer_converts_values_to_column_types()
    {
        var grid = TestGrids.InMemory();
        var query = new GridQuery
        {
            Filter = GridFilter.All(
                new ConditionFilter("quantity", FilterOperator.Between, JsonValue("100"), JsonValue("2.5e3")),
                new SetFilter("status", [JsonValue("\"settled\""), JsonValue("\"\"")]),
                new ConditionFilter("bookedAt", FilterOperator.EqualTo, "2024-03-01")),
            GroupBy = ["isSettled"],
            GroupKeys = ["false"],
        };
        var n = GridQueryNormalizer.Normalize(query, grid.Schema, grid.Limits);
        var filters = Assert.IsType<AndFilter>(n.Filter).Filters;
        var between = Assert.IsType<ConditionFilter>(filters[0]);
        Assert.Equal(100, between.Value);
        Assert.Equal(2500, between.Value2);
        Assert.Equal(new object?[] { ServerGridSample.Data.TradeStatus.Settled, null }, Assert.IsType<SetFilter>(filters[1]).Values);
        Assert.Equal(new DateOnly(2024, 3, 1), Assert.IsType<ConditionFilter>(filters[2]).Value);
        Assert.Equal(new object?[] { false }, n.GroupKeys);
    }

    [Theory]
    [InlineData("""{"filter":{"type":"condition","column":"nope","operator":"contains","value":"x"}}""", "Unknown column")]
    [InlineData("""{"filter":{"type":"condition","column":"quantity","operator":"contains","value":"x"}}""", "not valid")]
    [InlineData("""{"filter":{"type":"condition","column":"quantity","operator":"equalTo","value":"abc"}}""", "not valid for column")]
    [InlineData("""{"groupBy":["notes"]}""", "cannot be grouped")]
    [InlineData("""{"groupBy":["desk"],"aggregates":[{"column":"price","func":"sum"}]}""", "not allowed")]
    [InlineData("""{"groupBy":["desk"],"groupKeys":["a","b"]}""", "More group keys")]
    public void Normalizer_rejects_invalid_queries(string json, string message)
    {
        var grid = TestGrids.InMemory();
        var query = JsonSerializer.Deserialize<GridQuery>(json, ServerGridJson.Options)!;
        var ex = Assert.Throws<GridQueryException>(() => GridQueryNormalizer.Normalize(query, grid.Schema, grid.Limits));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Blocks_larger_than_the_limit_are_rejected()
    {
        // Clamping would make a full block look short, which a client reads as the last block: rows would vanish.
        var grid = TestGrids.InMemory();
        var max = grid.Limits.MaxBlockSize;
        Assert.Equal(10 + max, GridQueryNormalizer.Normalize(new GridQuery { StartRow = 10, EndRow = 10 + max }, grid.Schema, grid.Limits).EndRow);
        var ex = Assert.Throws<GridQueryException>(() => GridQueryNormalizer.Normalize(new GridQuery { StartRow = 10, EndRow = 11 + max }, grid.Schema, grid.Limits));
        Assert.Contains($"at most {max} rows", ex.Message);
    }

    [Fact]
    public void Value_lists_drop_only_their_own_column()
    {
        var filter = GridFilter.All(
            new SetFilter("desk", ["FX"]),
            new ConditionFilter("region", FilterOperator.EqualTo, "EMEA"),
            new OrFilter([new ConditionFilter("desk", FilterOperator.Contains, "x"), new ConditionFilter("trader", FilterOperator.Contains, "y")]));
        var query = new GridValuesQuery { Column = "desk", Filter = filter };
        Assert.Equal(new ConditionFilter("region", FilterOperator.EqualTo, "EMEA"), query.EffectiveFilter());
    }

    private static JsonElement JsonValue(string raw) => JsonDocument.Parse(raw).RootElement.Clone();
}
