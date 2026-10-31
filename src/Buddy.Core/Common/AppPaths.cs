namespace Buddy.Core.Common;

/// <summary>Per-user data locations. BUDDY_DATA_DIR overrides the root (used by tests and demos).</summary>
public sealed class AppPaths
{
    public AppPaths(string root)
    {
        Root = root;
        Directory.CreateDirectory(root);
    }

    public string Root { get; }
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string DatabaseFile => Path.Combine(Root, "memory.db");
    public string LogDirectory => Path.Combine(Root, "logs");

    public static AppPaths Default()
    {
        var overrideDir = Environment.GetEnvironmentVariable("BUDDY_DATA_DIR");
        var root = string.IsNullOrWhiteSpace(overrideDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BuddyBot")
            : overrideDir;
        return new AppPaths(root);
    }
}
