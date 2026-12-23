using System.Xml.Linq;

namespace PubSoft.Architecture.Tests;

/// <summary>Source-project graph parsed from the csproj files under src/, used by the architecture gates.</summary>
internal static class Workspace
{
    /// <summary>Repository root, located by walking up from the test output directory.</summary>
    public static string RepoRoot { get; } = LocateRepoRoot();

    /// <summary>All shipping source projects under src/, in path order.</summary>
    public static IReadOnlyList<SourceProject> SourceProjects { get; } = LoadSourceProjects();

    private static string LocateRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PubSoft.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new InvalidOperationException("The repository root containing PubSoft.sln was not found above the test output directory.");
    }

    private static IReadOnlyList<SourceProject> LoadSourceProjects()
    {
        var sourceRoot = Path.Combine(RepoRoot, "src");
        var projects = new List<SourceProject>();
        foreach (var path in Directory.EnumerateFiles(sourceRoot, "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            var layer = Path.GetRelativePath(sourceRoot, path).Split(Path.DirectorySeparatorChar)[0];
            var document = XDocument.Load(path);
            var projectReferences = new List<string>();
            var packageReferences = new List<PackageReferenceShape>();
            var frameworkReferences = new List<string>();
            foreach (var element in document.Descendants())
            {
                var include = element.Attribute("Include")?.Value;
                if (include is null)
                    continue;

                switch (element.Name.LocalName)
                {
                    case "ProjectReference":
                        projectReferences.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, include.Replace('\\', Path.DirectorySeparatorChar))));
                        break;
                    case "PackageReference":
                        packageReferences.Add(new PackageReferenceShape(include, element.Attribute("PrivateAssets")?.Value is { } assets && assets.Contains("all", StringComparison.OrdinalIgnoreCase)));
                        break;
                    case "FrameworkReference":
                        frameworkReferences.Add(include);
                        break;
                }
            }

            projects.Add(new SourceProject(path, layer, Path.GetFileNameWithoutExtension(path), projectReferences, packageReferences, frameworkReferences));
        }

        return projects;
    }

    /// <summary>Layer directory under src/ (core, platform, host, data, messaging, security, testing).</summary>
    public static string LayerOf(string projectPath)
    {
        var relative = Path.GetRelativePath(Path.Combine(RepoRoot, "src"), projectPath);
        return relative.Split(Path.DirectorySeparatorChar)[0];
    }

    internal sealed record PackageReferenceShape(string Id, bool IsPrivate);

    internal sealed record SourceProject(
        string Path,
        string Layer,
        string PackageId,
        IReadOnlyList<string> ProjectReferences,
        IReadOnlyList<PackageReferenceShape> PackageReferences,
        IReadOnlyList<string> FrameworkReferences);
}
