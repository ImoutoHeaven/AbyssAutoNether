#nullable enable

using System;
using System.IO;
using System.Linq;

namespace AutoNether.Tests;

internal static class AutoNetherSourceLocator
{
    private static readonly string[] LayerDirectories =
    {
        "Domain",
        "Semantics",
        "Safety",
        "Strategy",
        "Orchestration",
        "Interop",
        "Core",
        "Patches",
    };

    public static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutoNether.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate AutoNether.sln from " + AppContext.BaseDirectory);
    }

    public static string ResolveFilePath(params string[] path)
    {
        string root = FindRepositoryRoot();
        string direct = Path.Combine(new[] { root }.Concat(path).ToArray());
        if (File.Exists(direct))
            return direct;

        string fileName = path[^1];
        foreach (string layer in LayerDirectories)
        {
            string candidate = Path.Combine(root, "AutoNether", layer, fileName);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException(
            $"Could not resolve AutoNether source file '{string.Join("/", path)}' across canonical layer directories.",
            direct
        );
    }

    public static string ReadSource(params string[] path)
    {
        string fileName = path[^1];
        if (string.Equals(fileName, "NetherRuntimeBridge.cs", StringComparison.Ordinal))
        {
            string interopDir = Path.Combine(FindRepositoryRoot(), "AutoNether", "Interop");
            string[] partialPaths = Directory
                .GetFiles(interopDir, "NetherRuntimeBridge*.cs", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToArray();
            if (partialPaths.Length == 0)
                throw new FileNotFoundException("Could not locate NetherRuntimeBridge*.cs in " + interopDir);
            return string.Join("\n\n", partialPaths.Select(File.ReadAllText));
        }

        return File.ReadAllText(ResolveFilePath(path));
    }

    public static string InteropDirectory =>
        Path.Combine(FindRepositoryRoot(), "AutoNether", "Interop");

    public static string[] EnumeratePluginSourceFiles()
    {
        string autoNetherDir = Path.Combine(FindRepositoryRoot(), "AutoNether");
        return Directory
            .EnumerateFiles(autoNetherDir, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                string rel = Path.GetRelativePath(autoNetherDir, path).Replace('\\', '/');
                return !rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)
                    && !rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                    && !rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                    && !rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }
}
