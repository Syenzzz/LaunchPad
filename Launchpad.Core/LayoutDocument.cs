namespace Launchpad.Core;

public sealed class LayoutDocument
{
    public int Version { get; set; } = 2;

    public string Hotkey { get; set; } = "Alt+Space";

    public string ThemeMode { get; set; } = "System";

    public string GridDensity { get; set; } = "Default";

    public string? SkippedUpdateVersion { get; set; }

    public List<LayoutItem> Items { get; set; } = [];

    public List<LaunchableApp> ManualApps { get; set; } = [];
}
