namespace SelectionAssistant.UiTests;

internal static class TestApplication
{
    public static string ResolveExecutable()
    {
        var repositoryRoot = FindRepositoryRoot();
        if (repositoryRoot is not null)
        {
            var configuration = AppContext.BaseDirectory
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Contains("Release", StringComparer.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";
            var applicationOutput = Path.Combine(
                repositoryRoot,
                "src",
                "SelectionAssistant.App",
                "bin",
                configuration,
                "net10.0-windows");
            var projectCandidates = new[]
            {
                Path.Combine(applicationOutput, "win-x64", "SelectionAssistant.exe"),
                Path.Combine(applicationOutput, "SelectionAssistant.App.exe"),
                Path.Combine(applicationOutput, "SelectionAssistant.exe"),
            };
            foreach (var candidate in projectCandidates)
            {
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        foreach (var executableName in new[] { "SelectionAssistant.App.exe", "SelectionAssistant.exe" })
        {
            var candidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, executableName));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "SelectionAssistant.exe"));
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SelectionAssistant.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
