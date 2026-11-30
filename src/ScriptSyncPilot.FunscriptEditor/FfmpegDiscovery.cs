namespace ScriptSyncPilot.FunscriptEditor;

internal static class FfmpegDiscovery
{
    public static bool TryResolve(string configuredPath, out string resolvedPath)
    {
        resolvedPath = "";
        if (string.IsNullOrWhiteSpace(configuredPath)) return false;

        if (Path.IsPathFullyQualified(configuredPath))
        {
            if (!File.Exists(configuredPath)) return false;
            resolvedPath = Path.GetFullPath(configuredPath);
            return true;
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, configuredPath);
            if (OperatingSystem.IsWindows() && Path.GetExtension(candidate).Length == 0)
                candidate += ".exe";
            if (!File.Exists(candidate)) continue;
            resolvedPath = Path.GetFullPath(candidate);
            return true;
        }

        return false;
    }
}
