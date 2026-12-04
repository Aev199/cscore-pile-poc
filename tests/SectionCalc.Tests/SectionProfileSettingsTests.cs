using System.Text.Json;
using SectionCalc;
using SectionCalc.Profile;
using Xunit;

public class SectionProfileSettingsTests
{
    [Theory]
    [InlineData(SectionKind.Wall)]
    [InlineData(SectionKind.Pile)]
    public void SearchPreparationKeepsAllEnteredCalculationConditions(SectionKind kind)
    {
        var p = new ProfileProject { Section = SectionProject.Example(kind) };
        var c = p.Section.Conditions;
        c.ElementLengthM = 3.25; c.MuX = 0.4; c.MuY = 0.7;
        c.EaXMm = 8; c.EaYMm = 13; c.StaticallyDeterminate = true;
        c.OnePlane = kind == SectionKind.Pile; // Opposite of the former implicit override.
        c.SlendernessLimit = 90; c.ReliabilityUls = 1.1; c.ReliabilitySls = 1.05;
        c.CrackLimitLongMm = 0.2; c.CrackLimitShortMm = 0.3;
        string before = p.Serialize();
        var prepared = RequiredReinforcement.Prepare(p);
        Assert.Equal(JsonSerializer.Serialize(c), JsonSerializer.Serialize(prepared.Section.Conditions));
        Assert.Equal(before, p.Serialize());
    }

    [Fact]
    public void PhysicalPileLengthDoesNotReplaceSectionConditionsInVerification()
    {
        var p = new ProfileProject { Section = SectionProject.Example(SectionKind.Pile) };
        p.UseSource(ProfileTests.GroupExport(false));
        p.Section.Conditions.ElementLengthM = 3.25;
        p.Section.Conditions.MuX = 0.4; p.Section.Conditions.MuY = 0.7;
        p.Section.Conditions.SlendernessLimit = 20;
        p.Settings.StationStepM = 20;
        string before = p.Serialize();
        var d = PileTyping.ForCheck(p);
        var input = SavedPileType.Restore(d, [PileTyping.GivenType(d, [0, 1])], check: true);
        var verified = PileTyping.Verify(input, redesign: false);
        var type = Assert.Single(verified.Types);
        Assert.Equal(12, type.MaxLength);
        var zone = Assert.Single(type.Zones);
        var section = ProjectStore.Deserialize(ProjectStore.Serialize(p.Section));
        section.Pile.BarCount = zone.Bars.Count; section.Pile.BarDiameterMm = zone.Bars.DiameterMm;
        var rows = PileTyping.ZoneRows(d, type, zone, reduce: StateReduction.Reducible(p));
        var direct = RequiredReinforcement.KFor(section, rows, default);
        Assert.NotNull(direct.K);
        Assert.Equal(direct.K, zone.K);
        Assert.Equal(before, p.Serialize());
        var profile = RequiredReinforcement.Check(p);
        foreach (var station in profile.Stations)
            Assert.Equal(RequiredReinforcement.KFor(section, station.Station.Rsu, default).K, station.K);
    }
}
