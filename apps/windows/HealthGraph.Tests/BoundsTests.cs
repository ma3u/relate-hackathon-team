#nullable enable

using Klarbefund.Windows.HealthGraph;
using Xunit;

namespace Klarbefund.Windows.HealthGraph.Tests;

/// <summary>
/// A result printed as a limit, "&lt;5" or "&gt;90", is judged only where the limit settles the question; otherwise it
/// "cannot be judged", never "within range": the cases of tests/test_bounds.py. All values are made up.
/// </summary>
public sealed class BoundsTests
{
    [Theory]
    [InlineData(5.0, "<", 3.0, 30.0, "open")]  // may be under 3
    [InlineData(5.0, "<", 5.0, 30.0, "low")]
    [InlineData(5.0, "<", 10.0, 30.0, "low")]
    [InlineData(5.0, "<=", 5.0, 30.0, "open")]  // may be exactly 5
    [InlineData(5.0, "≤", 5.0, 30.0, "open")]
    [InlineData(5.0, "<=", 6.0, null, "low")]
    [InlineData(5.0, "<", null, 0.5, "open")]  // may be anything below 5
    [InlineData(5.0, "<", null, 5.0, "ok")]
    [InlineData(5.0, "<=", null, 5.0, "ok")]
    [InlineData(5.0, "<", 0.0, 6.0, "ok")]  // a lower limit of 0 rules nothing out
    [InlineData(5.0, "<", 0.0, 3.0, "open")]
    [InlineData(5.0, "<", 3.0, null, "open")]
    [InlineData(90.0, ">", 60.0, 120.0, "open")]  // may be over 120
    [InlineData(90.0, ">", null, 90.0, "high")]
    [InlineData(90.0, ">", null, 60.0, "high")]
    [InlineData(90.0, ">=", null, 90.0, "open")]  // may be exactly 90
    [InlineData(90.0, "≥", null, 90.0, "open")]
    [InlineData(90.0, ">=", null, 80.0, "high")]
    [InlineData(90.0, ">", 100.0, null, "open")]
    [InlineData(90.0, ">", 90.0, null, "ok")]
    [InlineData(90.0, ">", 60.0, null, "ok")]
    [InlineData(90.0, null, 60.0, 120.0, "ok")]
    [InlineData(90.0, "", 60.0, 80.0, "high")]
    [InlineData(5.0, null, 5.0, 30.0, "ok")]
    [InlineData(3.0, null, 5.0, 30.0, "low")]
    public void ALimitIsJudgedOnlyWhereItSettlesTheQuestion(
        double value, string? comparator, double? low, double? high, string side)
    {
        var judgment = DoctorLetterEngine.EvaluateAgainstRange(value, comparator, low, high).Judgment;
        Assert.Equal(side switch
        {
            "low" => RangeJudgment.BelowLow,
            "high" => RangeJudgment.AboveHigh,
            "open" => RangeJudgment.Unsettled,
            _ => RangeJudgment.Within,
        }, judgment);

        var flag = AnamnesisEngine.Flag(value, low, high, comparator);
        if (side == "ok" && !DoctorLetterEngine.IsLimit(comparator))
            Assert.Contains(flag, new[] { "ok", "at_limit", "at_limit_low" });
        else
            Assert.Equal(side, flag);
    }

    [Theory]
    [InlineData("<", "open")]
    [InlineData(">", "high")]
    public void TheAnamnesisKeepsTheLimitWithItsFlag(string comparator, string flag)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["group"] = "ldl", ["code"] = "2089-1", ["display"] = "LDL", ["value"] = 300.0, ["comparator"] = comparator,
            ["unit"] = "mg/dL", ["date"] = "2026-11-01", ["high"] = 116.0, ["source"] = "made up",
        };
        var judged = AnamnesisEngine.Judge(row, "2026-11-15");
        Assert.Equal(flag, judged["flag"]);
        Assert.Equal(comparator, judged["comparator"]);
    }

    [Fact]
    public void ThePlanAndTheLetterSayThatAnOpenLimitCannotBeJudged()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.QueryObjects(
                    "MATCH (o:Observation)-[:CODED_BY]->(c:LoincCode) WHERE c.code IN ['22748-8', '13457-7', '18262-6', '2089-1'] "
                    + "SET o.comparator = '<', o.valueQuantity = 300.0 RETURN count(o) AS n");

                var plan = AnamnesisEngine.BuildPlan(store, "2026-11-15", "en");
                Assert.Contains(plan.GetObjects("unjudged"), u => u.GetString("name") == "LDL cholesterol");
                var letter = DoctorLetterEngine.Build(store, DoctorLetterVariant.Gp(), DoctorLetterDetail.Brief, "en", "2026-11-15");
                Assert.Contains("cannot be judged: ", letter.ToMarkdown(), StringComparison.Ordinal);
                Assert.Contains("cannot be judged: ", letter.ToHtml(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>Earlier versions took "&lt;30" for 30 and stored the result: that one is not used.</summary>
    [Fact]
    public void AStoredScoreFromALimitIsNotUsed()
    {
        var (store, _, dir) = TestFixtures.LoadedStore();
        try
        {
            using (store)
            {
                store.SeedKnowledge();
                store.QueryObjects(
                    "MATCH (o:Observation)-[:CODED_BY]->(c:LoincCode) WHERE c.code IN ['1920-8', '1742-6'] DETACH DELETE o");
                store.QueryObjects(
                    "MATCH (p:Patient) MATCH (rs:RiskScore {id: 'fib4'}) "
                    + "CREATE (p)-[:HAS_SCORE]->(s:ScoreResult {id: 't-fib4', value: 4.4, band: 'high', computedAt: '2026-11-02'})-[:OF]->(rs) "
                    + "CREATE (s)-[:FROM]->(:Observation {resourceId: 't-alt', valueQuantity: 30.0}) RETURN s.id AS id");

                Assert.Contains(AnamnesisEngine.BuildPlan(store, "2026-11-15", "en").GetObjects("findings"), f => f.GetString("id") == "fib4");
                store.QueryObjects("MATCH (o:Observation {resourceId: 't-alt'}) SET o.comparator = '<' RETURN o.resourceId AS id");
                Assert.DoesNotContain(AnamnesisEngine.BuildPlan(store, "2026-11-15", "en").GetObjects("findings"), f => f.GetString("id") == "fib4");
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
