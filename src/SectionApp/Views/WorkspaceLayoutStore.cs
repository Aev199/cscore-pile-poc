using System.Text.Json;

namespace SectionApp.Views;

internal sealed record WorkspaceLayout(double Left, double Center, double Right)
{
    public static WorkspaceLayout Default { get; } = new(344, 746, 330);
    public WorkspaceLayout Sanitized() => new(
        Clamp(Left, 280, 480, Default.Left),
        Clamp(Center, 380, 3000, Default.Center),
        Clamp(Right, 270, 460, Default.Right));
    static double Clamp(double x, double min, double max, double fallback) =>
        double.IsFinite(x) && x > 0 ? Math.Clamp(x, min, max) : fallback;
}

internal sealed class WorkspaceLayoutStore(string directory)
{
    internal static WorkspaceLayoutStore Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sverka"));
    string FilePath => Path.Combine(directory, "workspace.v1.json");
    internal WorkspaceLayout Read()
    {
        try { return (JsonSerializer.Deserialize<WorkspaceLayout>(File.ReadAllText(FilePath)) ?? WorkspaceLayout.Default).Sanitized(); }
        catch { return WorkspaceLayout.Default; }
    }
    internal void Write(WorkspaceLayout layout)
    {
        if (layout.Left <= 0 || layout.Center <= 0 || layout.Right <= 0) return;
        try { Directory.CreateDirectory(directory); File.WriteAllText(FilePath, JsonSerializer.Serialize(layout.Sanitized())); }
        catch { /* local UI preference must not interfere with engineering data */ }
    }
}
