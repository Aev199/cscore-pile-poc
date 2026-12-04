using System.Diagnostics;
using SectionCalc;
using SectionCalc.Profile;
using Xunit;
using Xunit.Abstractions;

public class ProfileTests(ITestOutputHelper output)
{
    /// <summary>
    /// Synthetic Output of PLAXIS 2D: a vertical plate x = 5 m from level 0 to −15 m in N and mm, nodes every 0.25 m.
    /// Phases: three excavation stages; the moment grows with the stage, the axial force with the depth.
    /// </summary>
    internal static PlaxisExport WallExport(string kind = "Plate", double depth = 15)
    {
        var export = new PlaxisExport
        {
            Info = new PlaxisInfo { UnitForce = "N", UnitLength = "mm", Version = "22.01", Title = "Котлован" },
            Objects = [new PlaxisObject { Id = 0, Kind = kind, Name = kind + "_1" }],
            Phases = [new PlaxisPhase { Id = 1, Name = "Phase_1", Title = "Выемка 1" }, new PlaxisPhase { Id = 2, Name = "Phase_2", Title = "Выемка 2" },
                      new PlaxisPhase { Id = 3, Name = "Phase_3", Title = "Дно" }],
            Columns = ["x", "y", "n", "m", "q"],
        };
        foreach (var phase in export.Phases)
        {
            double k = phase.Id / 3.0;
            var nodes = new List<double[]>();
            for (double z = 0; z <= depth + 1e-9; z += 0.25)
            {
                // kN/m and kN·m/m: a span moment and an opposite moment at the toe.
                double w = 1.3 * Math.PI / depth;
                double m = k * 280 * Math.Sin(w * z), q = k * 280 * w * Math.Cos(w * z);
                double n = -25 * z * (0.5 + 0.5 * k);
                // Project units N and mm: N per mm, N·mm per mm.
                nodes.Add([5000, -z * 1000, n, m * 1000, q]);
            }
            export.Data.Add(new PlaxisSeries { Object = 0, Phase = phase.Id, Nodes = nodes });
        }
        return export;
    }

    internal static ProfileProject Wall()
    {
        var p = new ProfileProject { Title = "СВГ-1" };
        p.Section = SectionProject.Example(SectionKind.Wall);
        p.Section.Wall.WidthMm = 1000; p.Section.Wall.ThicknessMm = 600;
        p.Section.Conditions.MuX = 0.7; p.Section.Conditions.MuY = 0.7;
        p.Section.Conditions.ElementLengthM = 15; p.Section.Conditions.OnePlane = true;
        p.UseSource(WallExport());
        p.Settings.Confirmed = true;
        p.Settings.StationStepM = 1.5;
        return p;
    }

    [Fact]
    public void ProfileUsesUserConditionsAndExportsAllSimultaneousStates()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(GroupExport(envelope: false));
        p.Section.Conditions.ElementLengthM = 6;
        p.Section.Conditions.MuX = 0.8;
        p.Section.Conditions.MuY = 1.1;
        p.Section.Conditions.OnePlane = false;
        p.Settings.ServiceDivisor = 1.2;
        p.Settings.SustainedShare = 0.7;
        p.Phases[1].ShortTerm = true;
        var forces = ForceProfile.Build(p);
        Assert.NotEqual(6d, forces.Length);
        var prepared = RequiredReinforcement.Prepare(p);
        Assert.Equal(6d, prepared.Section.Conditions.ElementLengthM);
        Assert.Equal(0.8, prepared.Section.Conditions.MuX);
        Assert.Equal(1.1, prepared.Section.Conditions.MuY);
        Assert.False(prepared.Section.Conditions.OnePlane);
        var rows = forces.AllCombinations(p);
        Assert.Equal(forces.Samples.Count, rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.Name).Distinct().Count());
        Assert.All(rows, r => { Assert.Equal(1.2, r.LoadFactor); Assert.Equal(0.7, r.SustainedShare); });
        Assert.Contains(rows, r => r.ShortTerm && r.Name.Contains("Phase_2"));
        Assert.Contains(rows, r => r.Name.Contains("EmbeddedBeam_2") && Math.Abs(r.Mx - 200) < 1e-6 && r.N == -200);
        p.Settings.StationStepM = 12;
        var result = RequiredReinforcement.Check(p);
        var st = result.Stations.First(s => s.K != null);
        var section = ProjectStore.Deserialize(ProjectStore.Serialize(p.Section));
        var check = RequiredReinforcement.KFor(section, st.Station.Rsu, default);
        Assert.Equal(check.K, st.K);
    }

    [Fact]
    public void PileCheckDoesNotReplaceSixMetresWithGeometricLength()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        var export = GroupExport(envelope: false);
        foreach (var series in export.Data)
            foreach (var node in series.Nodes)
            {
                node[2] *= 20.3 / 12;
                node[3] = -2667; node[4] = 800; node[5] = node[6] = node[7] = 0;
            }
        p.UseSource(export);
        var s = p.Section;
        s.Pile.DiameterMm = 880; s.Pile.CoverReference = CoverReference.Bar;
        s.Pile.CoverMm = 93; s.Pile.BarCount = 20; s.Pile.BarDiameterMm = 25;
        s.Pile.SpiralDiameterMm = 12;
        s.ConcreteClass = "B35"; s.RebarClass = "A500"; s.Concrete.Gb5 = 0.68;
        s.Conditions.ElementLengthM = 6; s.Conditions.MuX = s.Conditions.MuY = 1;
        s.Conditions.ShearCheck = false;
        s.Loads = [new LoadRow { Name = "manual", N = -2667, Mx = 800 }];
        p.Settings.Mode = ProfileMode.Check; p.Settings.StationStepM = 25;
        var manual = RequiredReinforcement.KFor(s, s.Loads, default);
        Assert.NotNull(manual.K);
        var demand = PileTyping.ForCheck(p);
        var types = SavedPileType.Restore(demand, [PileTyping.GivenType(demand, [0, 1])], true);
        var checkedTypes = PileTyping.Verify(types, redesign: false);
        Assert.Equal(manual.K!.Value, checkedTypes.Types[0].Zones[0].K!.Value, 8);
        var profile = RequiredReinforcement.Check(p);
        Assert.All(profile.Stations.Where(st => st.K is not null), st => Assert.Equal(manual.K!.Value, st.K!.Value, 8));
        var longSection = ProjectStore.Deserialize(ProjectStore.Serialize(s));
        longSection.Conditions.ElementLengthM = 20.3;
        var longer = Engine.Check(longSection).Rows.Where(r => r.CheckId == "normal_member_strength").Max(r => r.Utilization);
        Assert.True(longer > 1);
        Assert.Equal(6d, s.Conditions.ElementLengthM);
    }

    [Fact]
    public void GoverningCheckLabelIgnoresIncompleteCheckWarning()
    {
        Assert.Equal("N,M", PileTyping.Short("Прочность нормального сечения с учётом прогиба · Phase_12; Не завершена проверка: Ширина раскрытия трещин, продолжительное"));
        Assert.Equal("трещ.", PileTyping.Short("Ширина раскрытия трещин, продолжительное · Phase_12"));
        Assert.Equal("Q", PileTyping.Short("Прочность наклонного сечения на Q · Phase_12"));
    }

    [Fact]
    public void ForcesAreConvertedToKiloNewtonsPerSectionWidth()
    {
        var p = Wall();
        p.Section.Wall.WidthMm = 2000;
        var f = ForceProfile.Build(p);
        Assert.Equal(0, f.TopLevel, 9);
        Assert.Equal(-15, f.BottomLevel, 9);
        var peak = f.Envelope.MaxBy(e => e.MMax)!;
        // Phase 3 peak ≈ 260 kN·m/m near mid-depth, times b = 2 m.
        Assert.Equal(2 * 280, peak.MMax, 0);
        Assert.Equal(-25 * 15 * 2, f.Envelope.Last().NMin, 6);
        Assert.Equal(0.001 * 2, f.ForceScale, 12);
    }

    [Fact]
    public void StationsCoverTheIntervalAndPickRsu()
    {
        var p = Wall();
        var f = ForceProfile.Build(p);
        var stations = f.Stations(p);
        Assert.Equal(11, stations.Count);
        Assert.Equal(0, stations[0].Level, 9);
        Assert.Equal(-15, stations[^1].Level, 9);
        var mid = stations.MinBy(s => Math.Abs(s.Level + 7.5))!;
        var mmax = mid.Rsu.Single(r => r.Name.Contains("Mmax"));
        Assert.StartsWith("Phase_3", mmax.Name);
        // Within ±0.75 m of the station the largest moment is taken, not the value at the station.
        Assert.True(mmax.Mx >= f.Samples.Where(x => x.Phase == 3 && Math.Abs(x.Level + 7.5) < 0.76).Max(x => x.M) - 1e-9);
        Assert.All(mid.Rsu, r => Assert.True(r.Q >= 0));
        p.Settings.MomentSign = -1;
        Assert.Equal(-mmax.Mx, f.Stations(p).MinBy(s => Math.Abs(s.Level + 7.5))!.Rsu.Single(r => r.Name.Contains("Mmax")).Mx, 9);
    }

    [Fact]
    public void ElementsOnDifferentVerticalsAreRejected()
    {
        var p = Wall();
        p.Source!.Data[1].Nodes[3][0] = 5100;
        Assert.Contains("вертикали", Assert.Throws<InvalidOperationException>(() => ForceProfile.Build(p)).Message);
    }

    [Fact]
    public void RequiredAreaIsTheSmallestThatPasses()
    {
        var p = Wall();
        var sw = Stopwatch.StartNew();
        var r = RequiredReinforcement.Run(p);
        output.WriteLine($"{r.Stations.Count} stations, {sw.Elapsed.TotalSeconds:0.0} s, {r.Stations.Sum(s => s.Evaluations)} engine checks");
        foreach (var s in r.Stations)
            output.WriteLine($"{s.Station.Level,6:0.00}  right {s.AsRightMm2 / 100,6:0.00}  left {s.AsLeftMm2 / 100,6:0.00} cm²  {s.Status,-9} K={s.K:0.000} {s.Governing} | {s.Combination} | {s.Evaluations} {s.Note}");
        Assert.All(r.Stations, s => Assert.Contains(s.Status, new[] { "ok", "minimum" }));
        var peak = r.Stations.MaxBy(s => s.AsRightMm2)!;
        Assert.InRange(peak.Station.Level, -7.5, -4);
        Assert.Equal("ok", peak.Status);
        // The toe moment is opposite: the left face needs more than the minimum there.
        Assert.True(r.Stations[^1].AsLeftMm2 > r.Stations[0].AsLeftMm2 * 1.5);

        // Check the peak: with the found areas every check passes, with 5 % less on the right face something fails.
        var basis = ProjectStore.Deserialize(ProjectStore.Serialize(p.Section));
        basis.Loads = peak.Station.Rsu.ToList();
        double K(double right)
        {
            var q = ProjectStore.Deserialize(ProjectStore.Serialize(basis));
            q.Wall.PositiveFace.BarDiameterMm = Math.Sqrt(4 * right / (q.Wall.PositiveFace.BarCount * Math.PI));
            q.Wall.NegativeFace.BarDiameterMm = Math.Sqrt(4 * peak.AsLeftMm2 / (q.Wall.NegativeFace.BarCount * Math.PI));
            return Engine.Check(q).Rows.Where(x => x.CheckId is "normal_member_strength" or "crack_width_long" or "crack_width_short")
                .Max(x => x.Utilization) ?? 0;
        }
        Assert.True(K(peak.AsRightMm2) <= 1);
        Assert.True(K(peak.AsRightMm2 * 0.95) > 0.97);
    }

    [Fact]
    public void PileFromEmbeddedBeamRowAndRevitJson()
    {
        var p = new ProfileProject { Title = "БНС-1", Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(WallExport("EmbeddedBeamRow", depth: 12));
        p.Settings.PileSpacingM = 2.4;
        p.Settings.StationStepM = 6;
        p.Settings.MinPercent = 0.2;
        Assert.False(p.Settings.Confirmed);
        var r = RequiredReinforcement.Run(p);
        Assert.Equal(3, r.Stations.Count);
        Assert.All(r.Stations, st => Assert.Equal(0, st.AsLeftMm2));
        // Per pile: 280 kN·m/m × 2.4 m spacing.
        Assert.InRange(r.Forces.Envelope.Max(e => e.MMax), 280 * 2.4 * 0.99, 280 * 2.4);
        var mid = r.Stations[1];
        Assert.True(mid.AsRightMm2 > 0.2 / 100 * Math.PI * 800 * 800 / 4);

        var json = System.Text.Json.Nodes.JsonNode.Parse(RevitExport.Json(r, new DateTime(2026, 10, 20)))!;
        Assert.Equal(RevitExport.Format, (string)json["format"]!);
        Assert.Equal("pile", (string)json["element"]!["type"]!);
        Assert.Equal(0, (double)json["element"]!["top_level_m"]!, 9);
        Assert.Equal(-12, (double)json["element"]!["bottom_level_m"]!, 9);
        var stations = json["stations"]!.AsArray();
        Assert.Equal(3, stations.Count);
        Assert.Equal(Math.Round(mid.AsRightMm2 / 100, 2), (double)stations[1]!["as_cm2"]!, 9);
        Assert.Equal(6, (double)stations[1]!["depth_m"]!, 9);
        Assert.Null(stations[1]!["as_right_cm2"]);
        Assert.Equal("main", (string)json["source"]!["phases"]![0]!["kind"]!);
        Assert.True(json["envelope"]!.AsArray().Count > 40);
    }

    [Fact]
    public void ProfileProjectRoundTripsWithSource()
    {
        var p = Wall();
        p.Phases[0].Include = false; p.Phases[2].Seismic = true;
        var copy = ProfileProject.Deserialize(p.Serialize());
        Assert.Equal(p.Serialize(), copy.Serialize());
        Assert.Equal(3, copy.Source!.Data.Count);
        // A new export does not inherit the phase settings: Phase_N names are local to a model.
        copy.UseSource(WallExport());
        Assert.True(copy.Phases[0].Include);
        Assert.False(copy.Phases[2].Seismic);
        Assert.False(copy.Settings.Confirmed);
    }

    [Fact]
    public void ExporterOutputParses()
    {
        string json = """{"info":{"UnitForce":"kN","UnitLength":"m","Version":"22.01","Title":"T"},"objects":[{"id":0,"kind":"Plate","name":"Plate_1"}],"phases":[{"id":1,"name":"Phase_1","title":"A"}],"columns":["x","y","n","m","q"],"data":[{"object":0,"phase":1,"nodes":[[5,0,-1,2,3],[5,-1,-2,3,4]]}]}""";
        var e = PlaxisBridge.Parse(json);
        Assert.Equal("Plate", e.Objects[0].Kind);
        Assert.Equal(-1, e.Data[0].Nodes[1][1]);
        Assert.Throws<InvalidDataException>(() => PlaxisBridge.Parse(json.Replace("[5,-1,-2,3,4]", "[5,-1,-2,3]")));

        // Read through Input: selection, calculation types, Safety and inactive phases.
        string input = json.Replace("\"title\":\"A\"}", "\"title\":\"A\",\"calc_type\":\"Plastic\"}")
            .Replace("]}]}", "]}],\"selection\":[\"Plate_1\"],\"excluded_phases\":[{\"name\":\"Phase_9\",\"title\":\"FS\",\"calc_type\":\"Safety\"}],\"inactive_phases\":[\"InitialPhase\"]}");
        var i = PlaxisBridge.Parse(input);
        Assert.Equal("Plastic", i.Phases[0].CalcType);
        Assert.Equal(["Plate_1"], i.Selection);
        Assert.Equal("Safety", i.ExcludedPhases.Single().CalcType);
        Assert.Equal(["InitialPhase"], i.InactivePhases);
    }

    [Fact]
    public void DemoExportInExamplesParsesWithUnits()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "examples"))) root = Path.GetDirectoryName(root)!;
        var e = PlaxisBridge.Parse(File.ReadAllText(Path.Combine(root, "examples", "profile", "svg-demo.plaxis.json")));
        Assert.Equal("kN", e.Info.UnitForce);
        Assert.Equal("m", e.Info.UnitLength);
        Assert.Equal(3, e.Phases.Count);
        Assert.Equal("Выемка 1", e.Phases[0].Title);
    }

    /// <summary>The whole chain with a real Python and a stand-in plxscripting (tests/fake_plxscripting).</summary>
    [Fact]
    public async Task InputSelectionThroughPython()
    {
        string python = new[] { "/usr/bin/python3", "/usr/local/bin/python3" }.FirstOrDefault(File.Exists) ?? "";
        if (python.Length == 0) return;
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "tests", "fake_plxscripting"))) root = Path.GetDirectoryName(root)!;
        string old = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
        Environment.SetEnvironmentVariable("PYTHONPATH", Path.Combine(root, "tests", "fake_plxscripting"));
        try
        {
            var steps = new List<string>();
            var e = await PlaxisBridge.FromInput(python, 10000, "secret", log: steps.Add);
            Assert.Contains(steps, x => x.Contains("Output: подключение"));
            Assert.Contains("Огибающая", File.ReadAllText(PlaxisBridge.LogPath));
            Assert.Equal(["Plate_1"], e.Selection);
            Assert.Equal(2, e.Objects.Count);
            Assert.True(e.IsEnvelope);
            Assert.Equal(["Phase_1"], e.Phases.Select(p => p.Name));
            Assert.Equal(["InitialPhase", "Phase_1"], e.Phases[0].Covers);
            Assert.Equal("Safety", e.ExcludedPhases.Single().CalcType);
            var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Wall) };
            p.UseSource(e);
            var f = ForceProfile.Build(p);
            Assert.True(f.IsEnvelope);
            Assert.Equal(0, f.TopLevel, 9);
            Assert.Equal(-10, f.BottomLevel, 9);
            // Envelope at −10 m: M from 500 to 1000 kN·m/m, N from −220 to −110 kN/m (wall b = 1 m).
            var bottom = f.Envelope.Last();
            Assert.Equal(1000, bottom.MMax, 6); Assert.Equal(500, bottom.MMin, 6);
            Assert.Equal(-220, bottom.NMin, 6); Assert.Equal(-110, bottom.NMax, 6);
            p.Settings.StationStepM = 5;
            var rsu = f.Stations(p)[^1].Rsu;
            Assert.Equal(4, rsu.Count);
            Assert.Contains(rsu, r => r.Mx == 1000 && r.N == -220);
            // Extremes over the whole interval −7,5…−10 m: Nmax = −85 at −7,5 m.
            Assert.Contains(rsu, r => r.Mx == 1000 && Math.Abs(r.N + 85) < 1e-9);
            Assert.All(rsu, r => Assert.Equal(100, r.Q, 6));
            p.Settings.Confirmed = true;
            var reinforcement = RequiredReinforcement.Run(p);
            Assert.All(reinforcement.Stations, st => Assert.Contains(st.Status, new[] { "ok", "minimum", "exceeded" }));
            Assert.Contains("огибающая", reinforcement.Stations[^1].Combination);
            Assert.Equal("envelope", (string)System.Text.Json.Nodes.JsonNode.Parse(RevitExport.Json(reinforcement))!["source"]!["forces"]!);
            var wrong = await Assert.ThrowsAsync<InvalidOperationException>(() => PlaxisBridge.FromInput(python, 10000, "wrong"));
            Assert.Contains("Input", wrong.Message);
        }
        finally { Environment.SetEnvironmentVariable("PYTHONPATH", old); }
    }

    [Fact]
    public void WallRowsLayout()
    {
        var w = new WallGeometry { WidthMm = 1000, ThicknessMm = 800, CoverMm = 50, CoverReference = CoverReference.Bar, StirrupDiameterMm = 12,
            PositiveFace = new WallFace { BarCount = 5, BarDiameterMm = 32, Rows = 3, RowGapMm = 32 },
            NegativeFace = new WallFace { BarCount = 5, BarDiameterMm = 20, Rows = 1 } };
        var layout = RequestBuilder.WallLayout(w);
        Assert.Null(layout.Problem);
        Assert.Equal(20, layout.Bars.Count);
        var ys = layout.Bars.Where(b => b.YMm > 0).Select(b => b.YMm).Distinct().OrderByDescending(y => y).ToList();
        // Rows at 50 + 16, + 64, + 128 mm from the face.
        Assert.Equal([400 - 66, 400 - 130, 400 - 194], ys);
        Assert.Equal(3 * 5 * Math.PI * 32 * 32 / 4 + 5 * Math.PI * 20 * 20 / 4, layout.SteelAreaMm2, 6);
        Assert.Equal(66 + 64, w.CentroidMm(w.PositiveFace), 9);
        w.PositiveFace.Rows = 4;
        Assert.NotNull(RequestBuilder.WallLayout(w).Problem);
    }

    [Fact]
    public void PeakCutsByChordAndLimit()
    {
        var p = Wall();
        var f0 = ForceProfile.Build(p);
        double peak = f0.Envelope.Max(e => e.MMax);
        double level = f0.Envelope.MaxBy(e => e.MMax)!.Level;
        p.Settings.PeakCuts = [new PeakCut { TopLevel = level + 1, BottomLevel = level - 1, Moment = true, Method = PeakCutMethod.Chord }];
        var f1 = ForceProfile.Build(p);
        double edges = Math.Max(f0.Envelope.Where(e => Math.Abs(e.Level - (level + 1)) < 0.13).Max(e => e.MMax),
            f0.Envelope.Where(e => Math.Abs(e.Level - (level - 1)) < 0.13).Max(e => e.MMax));
        Assert.True(f1.Envelope.Max(e => e.MMax) <= edges + 1e-6);
        Assert.Equal(peak, f1.OriginalEnvelope.Max(e => e.MMax), 9);
        // Q is untouched by a moment-only cut.
        Assert.Equal(f0.Envelope.Max(e => e.QAbsMax), f1.Envelope.Max(e => e.QAbsMax), 9);

        p.Settings.PeakCuts = [new PeakCut { TopLevel = 0, BottomLevel = -15, Moment = true, Shear = true, Method = PeakCutMethod.Limit, MomentLimit = 200, ShearLimit = 50 }];
        var f2 = ForceProfile.Build(p);
        Assert.Equal(200, f2.Envelope.Where(e => e.Level < -0.01 && e.Level > -14.99).Max(e => e.MMax), 9);
        Assert.True(f2.Envelope.Where(e => e.Level < -0.01 && e.Level > -14.99).Max(e => e.QAbsMax) <= 50 + 1e-9);
    }

    [Fact]
    public void AxialForceCanBeIgnored()
    {
        var p = Wall();
        p.Settings.IgnoreAxialForce = true;
        var stations = ForceProfile.Build(p).Stations(p);
        Assert.All(stations.SelectMany(s => s.Rsu), r => Assert.Equal(0, r.N));
    }

    [Fact]
    public void RequiredAreaDoesNotDependOnTheGivenBars()
    {
        static ProfileProject Make(int bars)
        {
            var p = Wall();
            p.Settings.StationStepM = 7.5;
            p.Section.Wall.PositiveFace.BarCount = bars; p.Section.Wall.NegativeFace.BarCount = bars;
            return p;
        }
        var a = RequiredReinforcement.Run(Make(4));
        var b = RequiredReinforcement.Run(Make(9));
        Assert.Equal(a.Stations.Select(s => Math.Round(s.AsRightMm2, 3)), b.Stations.Select(s => Math.Round(s.AsRightMm2, 3)));
        Assert.Equal(a.Stations.Select(s => Math.Round(s.AsLeftMm2, 3)), b.Stations.Select(s => Math.Round(s.AsLeftMm2, 3)));
        Assert.True(a.Stations[1].AsRightMm2 > a.Stations[0].AsRightMm2);
    }

    [Fact]
    public void MomentSignHintIsAdopted()
    {
        var p = Wall();
        var e = WallExport();
        e.MomentSign = new MomentSignHint { Sign = -1, Agreement = 0.95, Phase = "Phase_3" };
        p.UseSource(e);
        Assert.Equal(-1, p.Settings.MomentSign);
        e.MomentSign = new MomentSignHint { Sign = 1, Agreement = 0.3 };
        p.UseSource(e);
        Assert.Equal(-1, p.Settings.MomentSign);
        e.MomentSign = new MomentSignHint { Sign = 1, Agreement = 0.9, Excavation = "left" };
        p.UseSource(e);
        Assert.Equal(-1, p.Settings.ExcavationSide);
        var json = System.Text.Json.Nodes.JsonNode.Parse(RevitExport.Json(new ReinforcementProfile(p, ForceProfile.Build(p), [])))!;
        Assert.Equal("left", (string)json["faces"]!["excavation"]!);
        Assert.Contains("(котлован)", (string)json["faces"]!["left"]!);
    }

    /// <summary>
    /// PLAXIS 3D, kN and m: two piles of a group as embedded beams. EmbeddedBeam_1 (two Output segments) has its head
    /// at 0 and 12 m long; EmbeddedBeam_2 has its head at −1 m, 10 m long, and twice the moments.
    /// </summary>
    internal static PlaxisExport GroupExport(bool envelope)
    {
        var export = new PlaxisExport
        {
            Info = new PlaxisInfo { UnitForce = "kN", UnitLength = "m", Version = "2024.1", Title = "Котлован 3D", Dimension = "3D" },
            Objects = [new PlaxisObject { Id = 0, Kind = "EmbeddedBeam", Name = "EmbeddedBeam_1_1", Pile = "EmbeddedBeam_1" },
                       new PlaxisObject { Id = 1, Kind = "EmbeddedBeam", Name = "EmbeddedBeam_1_2", Pile = "EmbeddedBeam_1" },
                       new PlaxisObject { Id = 2, Kind = "EmbeddedBeam", Name = "EmbeddedBeam_2_1", Pile = "EmbeddedBeam_2" }],
            Phases = [new PlaxisPhase { Id = 1, Name = "Phase_1" }, new PlaxisPhase { Id = 2, Name = "Phase_2" }],
            Columns = [.. envelope ? PlaxisExport.EnvelopeColumns3D : PlaxisExport.PhaseColumns3D],
            Mode = envelope ? "envelope" : null,
        };
        void Add(int obj, double head, double from, double to, double x, double k)
        {
            foreach (var phase in export.Phases)
            {
                var nodes = new List<double[]>();
                for (double t = from; t <= to + 1e-9; t += 0.5)
                {
                    // M2 = 30, M3 = 40 → resultant 50 kN·m at the head, decreasing to zero at 8 m below it.
                    double m = Math.Max(0, 1 - t / 8) * k * phase.Id, n = -100 * k, q = 5 * k;
                    nodes.Add(envelope
                        ? [x, 2, head - t, n * 1.2, n * 0.8, -30 * m, 30 * m, -40 * m * 0.5, 40 * m, -3 * q, 3 * q, -4 * q, 4 * q]
                        : [x, 2, head - t, n, 30 * m, -40 * m, 3 * q, -4 * q]);
                }
                export.Data.Add(new PlaxisSeries { Object = obj, Phase = phase.Id, Nodes = nodes });
            }
        }
        Add(0, 0, 0, 6, 1, 1);
        Add(1, 0, 6, 12, 1, 1);
        Add(2, -1, 0, 10, 4, 2);
        return export;
    }

    [Fact]
    public void PileGroupFrom3DGetsOneReinforcement()
    {
        var p = new ProfileProject { Title = "Группа", Section = SectionProject.Example(SectionKind.Pile) };
        var e = PlaxisBridge.Parse(System.Text.Json.JsonSerializer.Serialize(GroupExport(envelope: false),
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        Assert.True(e.Is3D);
        p.UseSource(e);
        p.Settings.PileSpacingM = 99; // not used in 3D: forces are per pile
        var f = ForceProfile.Build(p);
        Assert.True(f.IsGroup);
        Assert.Equal(["EmbeddedBeam_1", "EmbeddedBeam_2"], f.Piles.Select(x => x.Name));
        // Heads aligned: pile 2 is moved up by 1 m, the profile runs from 0 to −12.
        Assert.Equal(1, f.Piles[1].Shift, 9);
        Assert.Equal(0, f.TopLevel, 9); Assert.Equal(-12, f.BottomLevel, 9);
        // Resultant √(30² + 40²) = 50 per unit; pile 2, phase 2: 50 × 2 × 2 = 200 kN·m at the head.
        Assert.Equal(200, f.Envelope[0].MMax, 6);
        Assert.Equal(5 * 5 * 2, f.Envelope[0].QAbsMax, 6);
        Assert.Equal(-200, f.Envelope[0].NMin, 6);
        // Each phase alone: phase 1 gives half the moment of phase 2.
        var extremes = ForceProfile.PhaseExtremes(p);
        Assert.Equal(100, extremes[1].MAbs, 6); Assert.Equal(200, extremes[2].MAbs, 6);

        p.Settings.StationStepM = 6; p.Settings.Confirmed = true;
        var stations = f.Stations(p);
        Assert.Contains(stations[0].Rsu, r => r.Name.StartsWith("EmbeddedBeam_2, Phase_2") && Math.Abs(r.Mx - 200) < 1e-6);
        var r = RequiredReinforcement.Run(p);
        Assert.Equal(3, r.Stations.Count);
        Assert.Contains("EmbeddedBeam_2", r.Stations[0].Combination);
        Assert.True(r.Stations[0].AsRightMm2 >= r.Stations[2].AsRightMm2);
        var json = System.Text.Json.Nodes.JsonNode.Parse(RevitExport.Json(r))!;
        Assert.Equal("PLAXIS 3D", (string)json["source"]!["program"]!);
        var group = json["element"]!["group"]!;
        Assert.Equal("head", (string)group["level_reference"]!);
        Assert.Equal(-1, (double)group["piles"]![1]!["head_level_m"]!, 9);
        Assert.Equal(-11, (double)group["piles"]![1]!["tip_level_m"]!, 9);
        Assert.Null(json["element"]!["pile"]!["spacing_m"]);

        // Without alignment the model elevations are kept: pile 2 starts at −1.
        p.Settings.AlignPileHeads = false;
        var g = ForceProfile.Build(p);
        Assert.Equal(0, g.Piles[1].Shift, 9);
        Assert.Equal(100, g.Envelope[0].MMax, 6);
    }

    [Fact]
    public void PileGroupEnvelopesCombineM2AndM3OnTheSafeSide()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(GroupExport(envelope: true));
        var f = ForceProfile.Build(p);
        Assert.True(f.IsEnvelope);
        // Largest |M2| = 30, |M3| = 40 per unit: 50 × 2 × 2 = 200; N from −240 to −160 (pile 2).
        Assert.Equal(200, f.Envelope[0].MMax, 6);
        Assert.Equal(-240, f.Envelope[0].NMin, 6);
        p.Settings.StationStepM = 6;
        var rsu = f.Stations(p)[0].Rsu;
        Assert.Contains(rsu, r => r.Name.Contains("EmbeddedBeam_2 (из 2 свай)"));
        Assert.Contains(rsu, r => Math.Abs(r.Mx - 200) < 1e-6);
    }

    [Fact]
    public void InclinedPileIsRejected()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        var e = GroupExport(envelope: false);
        e.Data[0].Nodes[^1][0] += 0.2;
        p.UseSource(e);
        var ex = Assert.Throws<InvalidOperationException>(() => ForceProfile.Build(p));
        Assert.Contains("EmbeddedBeam_1", ex.Message);
    }

    [Fact]
    public void RetainingPilesFromPlateAreForcesPerMetreTimesSpacing()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(WallExport());
        Assert.Equal(ProfileScenario.Wall, p.Settings.Scenario);
        // Plate with a pile section: the scenario must be chosen.
        Assert.Contains("СВГ", Assert.Throws<InvalidOperationException>(() => ForceProfile.Build(p)).Message);
        p.Settings.Scenario = ProfileScenario.RetainingPiles;
        p.Settings.PileSpacingM = 1.5;
        var f = ForceProfile.Build(p);
        Assert.False(f.IsWall);
        // Up to 280 kN·m/m × 1,5 m, the pile takes |M|.
        Assert.InRange(f.Envelope.Max(e => e.MMax), 280 * 1.5 * 0.99, 280 * 1.5);
        p.Settings.StationStepM = 15;
        Assert.All(f.Stations(p).SelectMany(st => st.Rsu), r => Assert.True(r.Mx >= 0));
        // A 3D export needs the 3D scenario and the other way round.
        p.Settings.Scenario = ProfileScenario.Piles3D;
        Assert.Contains("2D", Assert.Throws<InvalidOperationException>(() => ForceProfile.Build(p)).Message);
    }

    [Fact]
    public void GivenSectionIsCheckedAlongTheElement()
    {
        var p = Wall();
        p.Settings.StationStepM = 5;
        p.Settings.Mode = ProfileMode.Check;
        var w = p.Section.Wall;
        w.PositiveFace.BarCount = 5; w.PositiveFace.BarDiameterMm = 12;
        w.NegativeFace.BarCount = 5; w.NegativeFace.BarDiameterMm = 12;
        var weak = RequiredReinforcement.Check(p);
        Assert.True(weak.IsCheck);
        Assert.Equal(Math.Round(5 * Math.PI * 36, 3), Math.Round(weak.Stations[0].AsRightMm2, 3));
        Assert.Contains(weak.Stations, st => st.Status == "exceeded" && st.K > 1);
        w.PositiveFace.BarDiameterMm = 32; w.NegativeFace.BarDiameterMm = 32; w.PositiveFace.BarCount = 10; w.NegativeFace.BarCount = 10;
        var strong = RequiredReinforcement.Check(p);
        Assert.All(strong.Stations.Where(st => st.K is not null), st => Assert.True(st.K <= 1, $"{st.Station.Level}: {st.K} {st.Governing}"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(RevitExport.Json(strong))!;
        Assert.Equal("check", (string)json["mode"]!);
        Assert.Equal("wall_2d", (string)json["scenario"]!);
    }

    [Fact]
    public void PileAreaIsBoundByTheRingNotByTheGivenBarsAndAswIsFound()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.Section.Pile.BarCount = 6;
        p.Section.Conditions.ShearCheck = true;
        p.Section.Conditions.ShearModelConfirmed = true;
        p.UseSource(WallExport("EmbeddedBeamRow", depth: 12));
        p.Settings.PileSpacingM = 4.5;
        p.Settings.StationStepM = 6;
        var r = RequiredReinforcement.Run(p);
        double sixBars = 6 * Math.PI * 40 * 40 / 4;
        output.WriteLine(string.Join("; ", r.Stations.Select(st => $"{st.Station.Level}: {st.AsRightMm2 / 100:0.0} {st.Status} Asw {st.AswCm2PerM} {st.Note}")));
        Assert.Contains(r.Stations, st => st.Status == "ok" && st.AsRightMm2 > sixBars);
        Assert.All(r.Stations.Where(st => st.Status is "ok" or "minimum"), st => Assert.NotNull(st.AswCm2PerM));
    }

    [Fact]
    public void RequiredAreaIsShownInStandardBars()
    {
        var pile = SectionProject.Example(SectionKind.Pile);
        var c = BarSuggestion.Choose(pile, 100 * 100, 0);
        Assert.True(c.Fits);
        Assert.True(c.Right.AreaMm2 >= 100 * 100);
        Assert.Contains(c.Right.DiameterMm, BarSuggestion.Diameters);
        Assert.Equal(c.Right.Count, c.Section.Pile.BarCount);
        // Of the lean layouts (≤ 5 % over the leanest) the fewest bars: not 27Ø22 but larger bars.
        Assert.True(c.Right.DiameterMm >= 28, c.Text);
        // Little area: the minimum count of the ring and the spacing limit govern.
        var small = BarSuggestion.Choose(pile, 1, 0);
        Assert.True(small.Right.Count >= 6, small.Text);

        var wall = SectionProject.Example(SectionKind.Wall);
        wall.Wall.WidthMm = 1000; wall.Wall.PositiveFace.Rows = 2;
        var w = BarSuggestion.Choose(wall, 40 * 100, 5 * 100);
        Assert.True(w.Fits);
        Assert.Equal(2, w.Right.Rows);
        Assert.True(w.Right.AreaMm2 >= 40 * 100 && w.Left!.AreaMm2 >= 5 * 100);
        Assert.Contains("«+»", w.Text);
    }

    [Fact]
    public void PilesDesignedOneByOneAndGatheredIntoTypes()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "examples", "profile"))) root = Path.GetDirectoryName(root)!;
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(PlaxisBridge.Parse(File.ReadAllText(Path.Combine(root, "examples", "profile", "pile-group-3d.plaxis.json"))));
        p.Settings.StationStepM = 3;
        var (gn, gm) = (PileTyping.GridN, PileTyping.GridM);
        PileTyping.GridN = 3; PileTyping.GridM = 5;
        try
        {
            var sw = Stopwatch.StartNew();
            var d = PileTyping.Demand(p);
            output.WriteLine($"demand: {sw.Elapsed.TotalSeconds:0} s, {d.TablePoints} points");
            // Geometric lengths differ, but the calculation conditions are shared.
            Assert.Equal(1, d.Classes);
            Assert.Equal(4, d.Piles.Count);
            Assert.All(d.Piles, x => Assert.All(x.As, a => Assert.True(a > 0)));
            // Pile 4 has the largest moments (×1,75 of pile 1).
            Assert.True(d.Piles[3].As.Max() > d.Piles[0].As.Max());

            // Types gather piles of any length and head (the envelope by the depth below the head).
            var two = PileTyping.Group(d, 2);
            Assert.Equal(2, two.Types.Count);
            Assert.Null(two.Note);
            var four = PileTyping.Group(d, 4);
            Assert.Equal(4, four.Types.Count);
            var three = PileTyping.Group(d, 3);
            Assert.Equal(3, three.Types.Count);
            Assert.Equal(4, three.Types.Sum(t => t.Members.Count));
            // One cage along the whole pile (the default): one zone, the first member the longest.
            Assert.All(three.Types, t => Assert.Single(t.Zones));
            Assert.All(three.Types, t => Assert.Equal(t.MaxLength, t.Members[0].Length, 6));
            Assert.All(three.Types, t => Assert.True(Math.Abs(t.Zones[0].Top - t.Head) < 1e-6 && Math.Abs(t.Zones[^1].Bottom - t.Tip) < 1e-6));
            // The cage covers the largest demand of every member; the types are numbered from the strongest.
            Assert.All(three.Types, t => Assert.True(t.Zones[0].Bars.AreaMm2 >= t.Members.Max(m => m.AsMax) - 1e-6));
            Assert.True(three.Types[0].Members.Max(m => m.AsMax) >= three.Types[^1].Members.Max(m => m.AsMax));
            Assert.True(three.SteelKg >= three.OwnSteelKg * 0.999);
            Assert.Equal(0, four.Overspend, 9);
            Assert.True(three.Overspend >= -1e-9);

            // The curve: every number of types, exact — no partition into k groups is cheaper.
            Assert.Equal(Enumerable.Range(1, 4).Reverse(), three.Curve.Select(c => c.Types));
            Assert.True(three.Curve[0].SteelKg <= three.Curve[^1].SteelKg + 1e-9);
            double Cost(IEnumerable<PileDemand> g) => g.Sum(m => m.Length) * g.Max(m => m.AsMax) * 1e-6 * 7850;
            for (int k = 1; k <= 4; k++)
            {
                double brute = double.PositiveInfinity;
                // Every assignment of 4 piles to k labels (all partitions appear among them).
                for (int code = 0; code < Math.Pow(k, 4); code++)
                {
                    var label = Enumerable.Range(0, 4).Select(i => code / (int)Math.Pow(k, i) % k).ToArray();
                    if (label.Distinct().Count() != k) continue;
                    brute = Math.Min(brute, Enumerable.Range(0, k).Sum(l => Cost(d.Piles.Where(x => label[x.Pile] == l))));
                }
                Assert.Equal(brute, three.Curve.Single(c => c.Types == k).SteelKg, 6);
            }

            // A locked group stays apart.
            var locked = PileTyping.Group(d, 2, [[0], [1]]);
            Assert.Equal(3, locked.Types.Count);
            Assert.Equal(2, locked.Types.Count(t => t.Locked));
            Assert.Contains("закреплённые", locked.Note);
            // A partition by hand, piles of different length in one type: the cage is drawn along the longest.
            var manual = PileTyping.Build(d, [[3, 0], [1], [2]]);
            var mixed = manual.Types.Single(t => t.Members.Count == 2);
            Assert.Equal(18, mixed.MaxLength, 1);
            Assert.Equal(16, mixed.MinLength, 1);

            // Zones along the envelope (option): still any length in a type.
            p.Settings.UniformCage = false;
            var zoned = PileTyping.Group(d, 2);
            Assert.Equal(2, zoned.Types.Count);
            p.Settings.UniformCage = true;

            sw.Restart();
            var checkedTypes = PileTyping.Verify(three);
            output.WriteLine($"verify: {sw.Elapsed.TotalSeconds:0} s; " + string.Join(" | ", checkedTypes.Types.Select(t =>
                $"T{t.Number} [{string.Join(", ", t.Members.Select(m => m.Info.Name))}] " + string.Join("; ", t.Zones.Select(z => $"{z.Top:0.0}…{z.Bottom:0.0} {z.Bars} K {z.K:0.000}")))));
            Assert.All(checkedTypes.Types.SelectMany(t => t.Zones), z =>
            {
                if (z.K is double k) Assert.InRange(k, 0, 1);
                else Assert.Contains("Требуется инженерная оценка: Ширина раскрытия трещин", z.Governing);
            });
            Assert.Contains(checkedTypes.Types, t => t.K is > 0 and <= 1);
        }
        finally { (PileTyping.GridN, PileTyping.GridM) = (gn, gm); }
    }

    [Fact]
    public void SuggestedTypeCountIsTheKneeOfTheCurve()
    {
        // 1 → 2 saves 30 %, 2 → 3 saves 10 %, 3 → 4 saves 2 %: three types.
        var curve = new List<(int, double)> { (4, 98), (3, 100), (2, 111), (1, 160) };
        Assert.Equal(3, PileTyping.Suggested(curve));
        Assert.Equal(1, PileTyping.Suggested([(1, 100), (2, 99)]));
    }

    [Fact]
    public void NewPhasesTakeTheirKindFromTheName()
    {
        var p = new ProfileProject();
        p.UseSource(new PlaxisExport
        {
            Info = new() { UnitForce = "kN", UnitLength = "m" },
            Phases = [new() { Id = 1, Name = "Phase_1", Title = "Нагрузки длительные" }, new() { Id = 2, Name = "Phase_2", Title = "Cейсмика +X" },
                new() { Id = 3, Name = "Phase_3", Title = "Аварийная нагрузка" }, new() { Id = 4, Name = "Phase_4", Title = "Кратковременная (кран)" }],
        });
        Assert.False(p.Phases[0].Seismic || p.Phases[0].Special || p.Phases[0].ShortTerm);
        Assert.True(p.Phases[1].Seismic);
        Assert.True(p.Phases[2].Special);
        Assert.True(p.Phases[3].ShortTerm);
    }

    [Fact]
    public void RowsOfOneNameAreCheckedTogether()
    {
        // Rows of several stations of a pile share the name of the envelope corner.
        var section = SectionProject.Example(SectionKind.Pile);
        var rows = new List<LoadRow>
        {
            new() { Name = "огибающая Phase_13: Mmax, Nmin", N = -1500, Mx = 300 },
            new() { Name = "огибающая Phase_13: Mmax, Nmin", N = -1200, Mx = 350 },
        };
        var (k, governing) = RequiredReinforcement.KFor(section, rows, default);
        Assert.NotNull(k);
        Assert.DoesNotContain("повторяются", governing ?? "");
    }

    [Fact]
    public void SceneWithMaterialDiagram()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "examples", "profile"))) root = Path.GetDirectoryName(root)!;
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(PlaxisBridge.Parse(File.ReadAllText(Path.Combine(root, "examples", "profile", "pile-group-3d.plaxis.json"))));
        p.Settings.StationStepM = 3;
        // Forces only: no types yet.
        var plain = SceneExport.Data(p, null, null);
        Assert.Equal(4, plain["piles"]!.AsArray().Count);
        Assert.Empty(plain["types"]!.AsArray());
        Assert.Contains("THREE", SceneExport.Html(plain)[..2000] + SceneExport.Html(plain));

        // Mult grows with the bars.
        var section = SectionProject.Example(SectionKind.Pile);
        section.Pile.BarCount = 12; section.Pile.BarDiameterMm = 20;
        double small = SceneExport.Mult(section, -1000);
        section.Pile.BarDiameterMm = 32;
        double large = SceneExport.Mult(section, -1000);
        output.WriteLine($"Mult 12Ø20 {small:0}, 12Ø32 {large:0} kN·m");
        Assert.True(small > 100 && large > small * 1.5);
        // Qult grows with the spiral; none without the Q check.
        Assert.Null(SceneExport.Qult(section, -1000));
        section.Conditions.ShearCheck = true; section.Conditions.ShearModelConfirmed = true;
        section.Pile.SpiralDiameterMm = 8;
        double q8 = SceneExport.Qult(section, -1000)!.Value;
        section.Pile.SpiralDiameterMm = 16;
        double q16 = SceneExport.Qult(section, -1000)!.Value;
        output.WriteLine($"Qult spiral Ø8 {q8:0}, Ø16 {q16:0} kN");
        Assert.True(q16 > q8 && q8 > 100);
        section.Conditions.ShearCheck = false;

        var (gn, gm) = (PileTyping.GridN, PileTyping.GridM);
        (PileTyping.GridN, PileTyping.GridM) = (3, 4);
        try
        {
            var typing = PileTyping.Verify(PileTyping.Group(PileTyping.Demand(p), 3));
            var caps = SceneExport.Capacities(typing);
            Assert.Equal(typing.Types.Sum(t => t.Zones.Count), caps.Count);
            var data = SceneExport.Data(p, typing, caps);
            var station = data["piles"]![0]!["stations"]![0]!;
            Assert.NotNull(station["as"]); Assert.NotNull(station["asp"]); Assert.NotNull(station["mult"]);
            Assert.NotNull(station["nultc"]); Assert.NotNull(station["nultt"]);
            // No Q check in the example section: no Qult.
            Assert.Null(station["qult"]);
            var cap = caps.Values.First();
            Assert.True(cap.NultCompression > 5000 && cap.NultTension > 500, $"{cap.NultCompression} {cap.NultTension}");
            Assert.NotNull(data["types"]![0]!["zones"]![0]!["mult"]);
            // Ordinary 3D design has no type partition, but still needs a required-area diagram.
            var untyped = SceneExport.Data(p, null, null, typing.Demands);
            var untypedStation = untyped["piles"]![0]!["stations"]![0]!;
            Assert.Equal(station["as"]!.GetValue<double>(), untypedStation["as"]!.GetValue<double>());
            Assert.NotNull(untypedStation["asp"]);
            Assert.NotEmpty(untyped["piles"]![0]!["steps"]!.AsArray());

            // Given cages keep their own areas while the independent required demand remains available.
            var checkProject = ProfileProject.Deserialize(p.Serialize());
            checkProject.Settings.Mode = ProfileMode.Check;
            var given = SavedPileType.Restore(PileTyping.ForCheck(checkProject), SavedPileType.Capture(typing), true);
            string before = checkProject.Serialize();
            var checkedScene = SceneExport.Data(checkProject, given, null, typing.Demands);
            var checkStation = checkedScene["piles"]![0]!["stations"]![0]!;
            Assert.Equal(station["as"]!.GetValue<double>(), checkStation["as"]!.GetValue<double>());
            Assert.Equal(station["asp"]!.GetValue<double>(), checkStation["asp"]!.GetValue<double>());
            Assert.Equal(before, checkProject.Serialize());
            Assert.Contains("As расчётная", SceneExport.Html(checkedScene));
            Assert.DoesNotContain("label: 'As принятая", SceneExport.Html(checkedScene));
            string html = SceneExport.Html(data);
            Assert.DoesNotContain("/*DATA*/", html);
            if (Environment.GetEnvironmentVariable("SECTION_APP_SCREENSHOTS") is { Length: > 0 } dir)
                File.WriteAllText(Path.Combine(dir, "piles-3d.html"), html);
        }
        finally { (PileTyping.GridN, PileTyping.GridM) = (gn, gm); }
    }

    [Fact]
    public void EnvelopeZeroNmaxOfAnInactivePhaseIsLeftOut()
    {
        // Pile 1: the envelope of its branch includes phases before the pile was made — Nmax = 0 along all of it.
        var e = GroupExport(envelope: true);
        foreach (var series in e.Data.Where(d => d.Object is 0 or 1))
            foreach (var n in series.Nodes) n[4] = 0;
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(e);
        var f = ForceProfile.Build(p);
        Assert.Contains(f.InactiveZeroN, x => x.StartsWith("EmbeddedBeam_1"));
        Assert.DoesNotContain(f.Samples, x => x.Pile == 0 && x.N == 0);
        // Switched off: the corner N = 0 with Mmax is kept.
        p.Settings.SkipInactiveZeroN = false;
        var g = ForceProfile.Build(p);
        Assert.Empty(g.InactiveZeroN);
        Assert.Contains(g.Samples, x => x.Pile == 0 && x.N == 0);
    }
    [Fact]
    public void FullVerificationKeepsNonExtremeSimultaneousStates()
    {
        var p = Wall();
        var f = ForceProfile.Build(p);
        var quick = f.Stations(p);
        p.Settings.ExhaustiveStates = true;
        var full = f.Stations(p, allStates: true);
        Assert.True(full.Sum(s => s.Rsu.Count) > quick.Sum(s => s.Rsu.Count));
        foreach (var sample in f.Samples)
            Assert.Contains(full.SelectMany(s => s.Rsu), r => Math.Abs(r.N - sample.N) < 1e-6
                && Math.Abs(r.Mx - sample.M) < 1e-6 && Math.Abs(r.Q - Math.Abs(sample.Q)) < 1e-6);
        // Reduced: fewer states, each one of the full set.
        p.Settings.ExhaustiveStates = false;
        var reduced = f.Stations(p, allStates: true);
        Assert.True(reduced.Sum(s => s.Rsu.Count) <= full.Sum(s => s.Rsu.Count));
        for (int i = 0; i < full.Count; i++)
            Assert.All(reduced[i].Rsu, r => Assert.Contains(full[i].Rsu, x => x.N == r.N && x.Mx == r.Mx && x.Q == r.Q));
    }

    [Fact]
    public void ReductionKeepsAStateOnEachSideOfEveryDroppedOne()
    {
        var random = new Random(7);
        var rows = Enumerable.Range(0, 3000).Select(i => new LoadRow
        {
            Name = $"r{i}", N = -Math.Round(random.NextDouble() * 40) * 50, Mx = Math.Round(random.NextDouble() * 300),
            Q = Math.Round(random.NextDouble() * 20) * 5, ShortTerm = i % 3 == 0, Seismic = i % 7 == 0,
        }).ToList();
        var kept = StateReduction.Reduce(rows, dominance: true);
        Assert.True(kept.Count < rows.Count / 5, $"kept {kept.Count}");
        static object Kind(LoadRow l) => (l.ShortTerm, l.Seismic, l.Special, l.LoadFactor, l.SustainedShare);
        foreach (var b in rows.Except(kept))
        {
            bool Covers(LoadRow a) => !ReferenceEquals(a, b) && Kind(a).Equals(Kind(b)) && Math.Abs(a.Mx) >= Math.Abs(b.Mx) && a.Q >= b.Q;
            bool same = kept.Any(a => a.N == b.N && a.Mx == b.Mx && a.Q == b.Q && Kind(a).Equals(Kind(b)));
            Assert.True(same || kept.Any(a => Covers(a) && a.N <= b.N) && kept.Any(a => Covers(a) && a.N >= b.N), b.Name);
        }
        // The scalar extrema of every kind stay.
        foreach (var g in rows.GroupBy(Kind))
        {
            Assert.Contains(kept, a => Kind(a).Equals(g.Key) && a.Mx == g.Max(x => x.Mx));
            Assert.Contains(kept, a => Kind(a).Equals(g.Key) && a.Q == g.Max(x => x.Q));
            Assert.Contains(kept, a => Kind(a).Equals(g.Key) && a.N == g.Min(x => x.N));
            Assert.Contains(kept, a => Kind(a).Equals(g.Key) && a.N == g.Max(x => x.N));
        }
        // An asymmetric wall is not reduced (only duplicates go).
        var wall = Wall();
        wall.Section.Wall.NegativeFace.BarDiameterMm += 4;
        Assert.False(StateReduction.Reducible(wall));
    }

    [Fact]
    public void CageZoneTakesOnlyTheStatesInsideItAndReductionKeepsK()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(GroupExport(envelope: false));
        p.Settings.Mode = ProfileMode.Check;
        p.Settings.StationStepM = 3;
        var d = PileTyping.ForCheck(p);
        var given = SavedPileType.Restore(d, [PileTyping.GivenType(d, [0]), PileTyping.GivenType(d, [1])], true);
        var type = given.Types[0];
        // The zone 2…4.5 m below the head: a station step of 3 m must not bring in the head peak.
        var zone = type.Zones[0] with { Top = type.Head - 2, Bottom = type.Head - 4.5 };
        var rows = PileTyping.ZoneRows(d, type, zone, reduce: false);
        Assert.NotEmpty(rows);
        static double Z(LoadRow r) => double.Parse(r.Name[(r.Name.LastIndexOf("z=") + 2)..].Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
        Assert.All(rows, r => Assert.InRange(Z(r), type.Head - 4.5 - 1e-6, type.Head - 2 + 1e-6));
        // Both boundaries are present (interpolated or nodes).
        Assert.Contains(rows, r => Math.Abs(Z(r) - (type.Head - 2)) < 1e-6);
        Assert.Contains(rows, r => Math.Abs(Z(r) - (type.Head - 4.5)) < 1e-6);

        var reduced = PileTyping.ZoneRows(d, type, zone, reduce: true);
        Assert.True(reduced.Count < rows.Count);
        var section = ProjectStore.Deserialize(ProjectStore.Serialize(p.Section));
        var full = RequiredReinforcement.KFor(section, rows, default);
        var fast = RequiredReinforcement.KFor(section, reduced, default);
        Assert.NotNull(full.K);
        Assert.Equal(full.K!.Value, fast.K!.Value, 9);
    }

    [Fact]
    public void SavedPartitionInDesignTakesTheCurrentCages()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(GroupExport(envelope: false));
        p.Settings.Mode = ProfileMode.Typing;
        p.Settings.StationStepM = 3;
        p.Settings.Confirmed = true;
        var d = PileTyping.Demand(p);
        var built = PileTyping.Build(d, [[0], [1]], [true, false]);
        var saved = SavedPileType.Capture(built);
        // Old cages of the saved file (a different demand, another cage kind) are not taken over by design.
        foreach (var t in saved) t.Zones = [t.Zones[0] with { Bottom = 1 }, t.Zones[0] with { Top = 1, Bars = new BarSet(1, 4, 12) }];
        var restored = SavedPileType.Restore(d, saved, check: false);
        Assert.Equal(built.Types.Select(t => t.Key), restored.Types.Select(t => t.Key));
        Assert.Equal(built.Types.SelectMany(t => t.Zones), restored.Types.SelectMany(t => t.Zones));
        Assert.True(restored.Types[0].Locked);
    }

    [Fact]
    public void IncompleteShearCannotPassTheProfile()
    {
        CheckRow Row(string id, string status, double? k) => new(id, id, "c", "c", status, k, "test", "", null);
        var assessment = RequiredReinforcement.Assess([Row("normal_strength", "passed", 0.5), Row("shear_inclined", "indeterminate", null)]);
        Assert.Equal("indeterminate", assessment.Status);
        Assert.Contains("shear_inclined", assessment.Note);
        Assert.Equal("indeterminate", RequiredReinforcement.Assess([]).Status);
        Assert.Equal("exceeded", RequiredReinforcement.Assess([Row("normal_strength", "failed", 1.5), Row("shear_inclined", "indeterminate", null)]).Status);
    }

    [Fact]
    public void GivenCagesRoundTripAndCheckWithoutChangingBars()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(GroupExport(envelope: false));
        p.Settings.Mode = ProfileMode.Check;
        p.Settings.StationStepM = 6;
        var d = PileTyping.ForCheck(p);
        Assert.Equal(0, d.TablePoints);
        p.PileTypes = [PileTyping.GivenType(d, [0]), PileTyping.GivenType(d, [1])];
        p.PileTypes[0].Locked = true;
        var weak = p.PileTypes[0].Zones[0] with { Bars = new BarSet(1, 6, 12), PitchMm = 150 };
        p.PileTypes[0].Zones = [weak with { Bottom = 4 }, weak with { Top = 4, PitchMm = 250 }];
        var reopened = ProfileProject.Deserialize(p.Serialize());
        var restored = SavedPileType.Restore(PileTyping.ForCheck(reopened), reopened.PileTypes, true);
        Assert.True(restored.Types[0].Locked);
        Assert.Equal(2, restored.Types[0].Zones.Count);
        Assert.All(restored.Types.SelectMany(t => t.Zones), z => Assert.Null(z.K));
        var checkedTypes = PileTyping.Verify(restored, redesign: false);
        Assert.Equal(restored.Types[0].Zones.Select(z => (z.Bars, z.PitchMm)), checkedTypes.Types[0].Zones.Select(z => (z.Bars, z.PitchMm)));
        Assert.All(checkedTypes.Types, t => Assert.True(t.Verified));
        // The given bars are checked as they are: the head zone governs (the moment decreases with depth).
        Assert.True(checkedTypes.Types[0].Zones[0].K is double top && top > checkedTypes.Types[0].Zones[1].K);
        Assert.Contains("z=0", checkedTypes.Types[0].Zones[0].Governing);
        // 3D view of the check: no required area, the given one is there for the reinforcement diagram.
        var scene = SceneExport.Data(reopened, checkedTypes, null);
        var stations = scene["piles"]!.AsArray().SelectMany(x => x!["stations"]!.AsArray()).ToList();
        Assert.All(stations, s => Assert.Null(s!["as"]));
        Assert.Contains(stations, s => s!["asp"] is not null && Math.Abs((double)s["asp"]! - 6 * Math.PI * 1.2 * 1.2 / 4) < 0.01);
        Assert.Contains("As расчётная", SceneExport.Html(scene));
        reopened.PileTypes[1].Piles = [reopened.PileTypes[0].Piles[0]];
        Assert.Throws<InvalidOperationException>(() => SavedPileType.Restore(d, reopened.PileTypes, true));
    }

    [Fact]
    public void CageZonesRejectGapsAndMissingPilesAreNotSilentlyDropped()
    {
        Assert.Throws<InvalidOperationException>(() => SavedPileType.ValidateZones([
            new TypeZone(0, -2, new BarSet(1, 12, 20), 10, null, null),
            new TypeZone(-3, -5, new BarSet(1, 12, 20), 10, null, null)], 0, -5));
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        var export = GroupExport(false);
        export.Data.RemoveAll(x => x.Object == 2);
        p.UseSource(export);
        Assert.Throws<InvalidOperationException>(() => ForceProfile.Build(p));
    }

}
