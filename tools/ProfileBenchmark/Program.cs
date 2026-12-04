using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SectionCalc.Profile;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: ProfileBenchmark project.profile.json [--verify]");
    return 1;
}
var p = ProfileProject.Deserialize(File.ReadAllText(args[0]));
ForceProfile.Build(p);
ForceProfile.PhaseExtremes(p);
var watch = Stopwatch.StartNew();
ForceProfile forces = null!;
for (int i = 0; i < 5; i++) forces = ForceProfile.Build(p);
double buildMs = watch.Elapsed.TotalMilliseconds / 5;
watch.Restart();
object extremes = null!;
for (int i = 0; i < 5; i++) extremes = ForceProfile.PhaseExtremes(p);
double phasesMs = watch.Elapsed.TotalMilliseconds / 5;
string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
    new { forces.Samples, forces.Envelope, forces.OriginalEnvelope, Extremes = extremes }, new JsonSerializerOptions { IncludeFields = true }))));
Console.WriteLine(JsonSerializer.Serialize(new
{
    BuildMs = buildMs, PhaseExtremesMs = phasesMs, Hash = hash,
    SourceNodes = p.Source!.Data.Sum(d => d.Nodes.Count), Samples = forces.Samples.Count, Levels = forces.Envelope.Count,
    IncludedPhases = p.Phases.Count(ph => ph.Include),
}));
if (args.Contains("--verify"))
{
    watch.Restart();
    var demands = PileTyping.ForCheck(p);
    var result = PileTyping.Verify(SavedPileType.Restore(demands, p.PileTypes, check: true), redesign: false);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        CheckMs = watch.Elapsed.TotalMilliseconds, Types = result.Types.Count, Kmax = result.Types.Max(t => t.K),
        Lengths = result.Types.Select(t => t.MaxLength), GivenLength = p.Section.Conditions.ElementLengthM,
    }));
}
return 0;
