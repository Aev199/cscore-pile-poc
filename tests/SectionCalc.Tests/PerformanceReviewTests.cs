using System.Text.Json.Nodes;
using SectionCalc;
using SectionCalc.Profile;
using Xunit;

public class PerformanceReviewTests
{
    [Fact]
    public void IndexedInterpolationRetainsBothSidesOfJumpsAndMatchesLinearSearch()
    {
        var random = new Random(735);
        var nodes = Enumerable.Range(0, 100).SelectMany(i => new[]
        {
            new ForceSample(1, -i * 0.17, -i, random.NextDouble(), i),
            new ForceSample(1, -i * 0.17, -i - 10, random.NextDouble(), i + 10),
        }).ToList();
        IEnumerable<ForceSample> Linear(double level)
        {
            var exact = nodes.Where(x => Math.Abs(x.Level - level) <= 1e-4).ToList();
            if (exact.Count > 0) return exact;
            for (int i = 0; i + 1 < nodes.Count; i++)
            {
                var a = nodes[i]; var b = nodes[i + 1];
                if (a.Level <= level || b.Level >= level) continue;
                double t = (a.Level - level) / (a.Level - b.Level);
                return [a with { Level = level, N = a.N + t * (b.N - a.N), M = a.M + t * (b.M - a.M), Q = a.Q + t * (b.Q - a.Q) }];
            }
            return [];
        }
        var levels = nodes.SelectMany(n => new[] { n.Level, n.Level + 0.000099, n.Level - 0.000099, n.Level + 0.000101 })
            .Concat(Enumerable.Range(0, 500).Select(_ => random.NextDouble() * 20 - 18));
        foreach (double level in levels) Assert.Equal(Linear(level), ForceProfile.At(nodes, level));
    }

    [Fact]
    public void PhaseExtremaIncludePartialActivationAndExcludedPhasesBeforePeakCuts()
    {
        var source = ProfileTests.GroupExport(false);
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(source);
        var id = source.Phases[0].Id;
        int obj = source.Objects[0].Id;
        source.Data.RemoveAll(d => d.Phase == id && d.Object != obj);
        p.Phases.First(ph => ph.Id == id).Include = false;
        p.Settings.PeakCuts.Add(new PeakCut { TopLevel = 100, BottomLevel = -100, Method = PeakCutMethod.Limit, Moment = true, MomentLimit = 0 });
        var extremes = ForceProfile.PhaseExtremes(p);
        Assert.True(extremes.ContainsKey(id));
        Assert.True(extremes[id].MAbs > 0);
    }

    [Fact]
    public void SceneReusesCommonProfileWithPileHeadAlignment()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(ProfileTests.GroupExport(false));
        p.Settings.AlignPileHeads = true;
        var forces = ForceProfile.Build(p);
        var stations = forces.Stations(p).Select(s => new StationResult(s, 4321, 0, null, "ok", null, null, 0.8, null, 1)).ToList();
        var profile = new ReinforcementProfile(p, forces, stations);
        var scene = SceneExport.Data(p, null, null, profile: profile);
        foreach (var pile in (JsonArray)scene["piles"]!)
        {
            Assert.Equal(43.21, (double)pile!["stations"]![0]!["as"]!);
            foreach (var step in (JsonArray)pile["steps"]!)
            {
                Assert.True((double)step!["top"]! <= (double)pile["head"]!);
                Assert.True((double)step["bottom"]! >= (double)pile["tip"]!);
            }
        }
        var checkedScene = SceneExport.Data(p, null, null, profile: profile with { IsCheck = true });
        Assert.Null(checkedScene["piles"]![0]!["stations"]![0]!["as"]);
    }
}
