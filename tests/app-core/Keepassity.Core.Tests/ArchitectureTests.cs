// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using System.Text.RegularExpressions;

namespace Keepassity.CoreTests;

/// <summary>
/// Architecture assertions for ADR-0035 section 9: the dependency direction
/// between the C# layers and the purity of the Rust core. The real-tree checks
/// prove the tree is clean today; the self-proof section runs the same
/// detectors against synthetic violations and must see every one of them red.
/// </summary>
internal static class ArchitectureTests
{
    public static void Run(TestCheck check, string writableRoot)
    {
        string? root = FindRepoRoot();
        if (root is null)
        {
            check("architecture: repository root found", false,
                "walked up from " + AppContext.BaseDirectory +
                " without finding a directory that contains Cargo.toml and apps");
            return;
        }

        CheckLayerDirections(check, root);
        CheckViewModelSources(check, root);
        CheckProjectGraphAcyclic(check, root);
        CheckCorePurity(check, root);
        CheckFfiPurity(check, root);
        SelfProof(check, writableRoot);
    }

    private static string? FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Cargo.toml")) &&
                Directory.Exists(Path.Combine(dir.FullName, "apps")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static void CheckLayerDirections(TestCheck check, string root)
    {
        string core = File.ReadAllText(
            Path.Combine(root, "apps", "windows", "Keepassity.Core", "Keepassity.Core.csproj"));
        check("architecture: Core does not reference ViewModels or App",
            !core.Contains("Keepassity.ViewModels") && !core.Contains("Keepassity.App"));

        string viewModels = File.ReadAllText(
            Path.Combine(root, "apps", "windows", "Keepassity.ViewModels", "Keepassity.ViewModels.csproj"));
        string[] forbiddenPackages = ["WindowsAppSDK", "Microsoft.WinUI", "WinRT", "H.NotifyIcon"];
        string? leaked = forbiddenPackages.FirstOrDefault(viewModels.Contains);
        check("architecture: ViewModels project has no WinUI/WinRT package",
            leaked is null, leaked is null ? "" : leaked);
    }

    private static void CheckViewModelSources(TestCheck check, string root)
    {
        string dir = Path.Combine(root, "apps", "windows", "Keepassity.ViewModels");
        string[] forbidden = ["using Microsoft.UI", "using Windows.", "using WinRT", "using Microsoft.Windows"];
        List<string> hits = new();
        foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            foreach (string line in File.ReadLines(file))
            {
                string trimmed = line.TrimStart();
                if (forbidden.Any(trimmed.StartsWith))
                {
                    hits.Add(Path.GetFileName(file) + ": " + trimmed);
                }
            }
        }
        check("architecture: ViewModels sources import no WinUI/WinRT namespace",
            hits.Count == 0, string.Join("; ", hits.Take(3)));
    }

    private static void CheckProjectGraphAcyclic(TestCheck check, string root)
    {
        string apps = Path.Combine(root, "apps", "windows");
        if (!Directory.Exists(apps))
        {
            check("architecture: project reference graph has no cycle", false,
                "missing " + apps);
            return;
        }
        var projects = Directory.EnumerateFiles(apps, "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetFullPath(p), StringComparer.OrdinalIgnoreCase);
        var edges = projects.ToDictionary(
            p => p.Key, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (project, _) in projects)
        {
            string text = File.ReadAllText(project);
            foreach (Match m in Regex.Matches(text, "ProjectReference\\s+Include=\"([^\"]+)\""))
            {
                string resolved = Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(project)!, m.Groups[1].Value));
                if (projects.ContainsKey(resolved))
                {
                    edges[project].Add(resolved);
                }
            }
        }

        var state = new Dictionary<string, int>(); // 0 unvisited, 1 open, 2 done
        bool cycle = false;
        foreach (string node in projects.Keys)
        {
            if (Visit(node))
            {
                cycle = true;
                break;
            }
        }
        bool Visit(string node)
        {
            switch (state.GetValueOrDefault(node))
            {
                case 1: return true; // back edge
                case 2: return false;
            }
            state[node] = 1;
            foreach (string next in edges[node])
            {
                if (Visit(next)) return true;
            }
            state[node] = 2;
            return false;
        }
        check("architecture: project reference graph has no cycle", !cycle);
    }

    private static void CheckCorePurity(TestCheck check, string root)
    {
        string core = Path.Combine(root, "crates", "core", "src");
        if (!Directory.Exists(core))
        {
            check("architecture: crates/core stays free of IO, network and environment",
                false, "missing " + core);
            return;
        }
        string[] forbidden = ["std::fs", "std::net", "std::env", "std::process",
            "reqwest", "tokio", "ureq"];
        List<string> hits = new();
        foreach (string file in Directory.EnumerateFiles(core, "*.rs", SearchOption.AllDirectories))
        {
            string[] lines = File.ReadAllLines(file);
            bool[] inTest = TestModuleMask(lines);
            for (int i = 0; i < lines.Length; i++)
            {
                if (inTest[i]) continue;
                string code = StripRustNoise(lines[i]);
                string? hit = forbidden.FirstOrDefault(code.Contains);
                if (hit is not null)
                {
                    hits.Add(Path.GetRelativePath(root, file) + ":" + (i + 1) + " " + hit);
                }
            }
        }
        check("architecture: crates/core stays free of IO, network and environment",
            hits.Count == 0, string.Join("; ", hits.Take(3)));
    }

    private static void CheckFfiPurity(TestCheck check, string root)
    {
        string ffi = Path.Combine(root, "crates", "ffi", "src");
        if (!Directory.Exists(ffi))
        {
            check("architecture: crates/ffi does no network or environment access",
                false, "missing " + ffi);
            return;
        }
        List<string> hard = new();
        int fsLines = 0;
        foreach (string file in Directory.EnumerateFiles(ffi, "*.rs", SearchOption.AllDirectories))
        {
            string[] lines = File.ReadAllLines(file);
            bool[] inTest = TestModuleMask(lines);
            for (int i = 0; i < lines.Length; i++)
            {
                if (inTest[i]) continue;
                string code = StripRustNoise(lines[i]);
                if (code.Contains("std::net") || code.Contains("std::env"))
                {
                    hard.Add(Path.GetRelativePath(root, file) + ":" + (i + 1));
                }
                if (code.Contains("std::fs"))
                {
                    fsLines++;
                }
            }
        }
        check("architecture: crates/ffi does no network or environment access",
            hard.Count == 0, string.Join("; ", hard.Take(3)));
        // std::fs is tolerated only for the CSPRNG entropy fallback in lib.rs
        // (reading /dev/urandom on unix); more uses must go through the core.
        check("architecture: crates/ffi std::fs stays within the entropy fallback",
            fsLines <= 3, "std::fs lines=" + fsLines + " cap=3");
    }

    /// <summary>
    /// Runs every detector against a synthetic tree that violates each rule and
    /// verifies the detector reports it red. Proves the real-tree green above is
    /// a passing assertion, not a detector that silently cannot fail.
    /// </summary>
    private static void SelfProof(TestCheck check, string writableRoot)
    {
        string tmp = Path.Combine(writableRoot, "arch-selfproof-" + Guid.NewGuid().ToString("N"));
        var log = new List<(string Name, bool Ok)>();
        void Capture(string name, bool ok, string detail = "") => log.Add((name, ok));
        bool Red(string prefix) =>
            log.Any(e => e.Name.StartsWith(prefix, StringComparison.Ordinal) && !e.Ok);

        try
        {
            string apps = Path.Combine(tmp, "apps", "windows");
            Directory.CreateDirectory(Path.Combine(apps, "Keepassity.Core"));
            Directory.CreateDirectory(Path.Combine(apps, "Keepassity.ViewModels"));
            File.WriteAllText(Path.Combine(apps, "Keepassity.Core", "Keepassity.Core.csproj"),
                "<Project><ItemGroup><ProjectReference Include=\"..\\Keepassity.ViewModels\\Keepassity.ViewModels.csproj\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(apps, "Keepassity.ViewModels", "Keepassity.ViewModels.csproj"),
                "<Project />");
            CheckLayerDirections(Capture, tmp);
            check("architecture self-proof: csproj reference direction detected",
                Red("architecture: Core does not reference"));

            Directory.CreateDirectory(apps);
            File.WriteAllText(Path.Combine(apps, "Keepassity.ViewModels", "Keepassity.ViewModels.csproj"),
                "<Project />");
            File.WriteAllText(Path.Combine(apps, "Keepassity.ViewModels", "Bad.cs"),
                "using Microsoft.UI.Xaml;\n");
            CheckViewModelSources(Capture, tmp);
            check("architecture self-proof: ViewModels WinUI import detected",
                Red("architecture: ViewModels sources import"));

            string appDir = Path.Combine(apps, "Keepassity.App");
            Directory.CreateDirectory(appDir);
            File.WriteAllText(Path.Combine(appDir, "Keepassity.App.csproj"),
                "<Project><ItemGroup><ProjectReference Include=\"..\\Keepassity.ViewModels\\Keepassity.ViewModels.csproj\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(apps, "Keepassity.Core", "Keepassity.Core.csproj"),
                "<Project><ItemGroup><ProjectReference Include=\"..\\Keepassity.ViewModels\\Keepassity.ViewModels.csproj\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(apps, "Keepassity.ViewModels", "Keepassity.ViewModels.csproj"),
                "<Project><ItemGroup><ProjectReference Include=\"..\\Keepassity.Core\\Keepassity.Core.csproj\" /></ItemGroup></Project>");
            CheckProjectGraphAcyclic(Capture, tmp);
            check("architecture self-proof: reference cycle detected",
                Red("architecture: project reference graph"));

            string coreSrc = Path.Combine(tmp, "crates", "core", "src");
            Directory.CreateDirectory(coreSrc);
            File.WriteAllText(Path.Combine(coreSrc, "lib.rs"),
                "#[cfg(test)]\nmod tests {\n    use std::fs;\n}\nuse std::env;\n");
            CheckCorePurity(Capture, tmp);
            check("architecture self-proof: core IO outside test module detected",
                Red("architecture: crates/core stays free of"));

            string ffiSrc = Path.Combine(tmp, "crates", "ffi", "src");
            Directory.CreateDirectory(ffiSrc);
            File.WriteAllText(Path.Combine(ffiSrc, "lib.rs"),
                "use std::net;\nuse std::fs;\nuse std::fs;\nuse std::fs;\nuse std::fs;\n");
            CheckFfiPurity(Capture, tmp);
            check("architecture self-proof: ffi network access detected",
                Red("architecture: crates/ffi does no network"));
            check("architecture self-proof: ffi std::fs overrun detected",
                Red("architecture: crates/ffi std::fs stays"));
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { }
        }
    }

    /// <summary>Marks lines that sit inside a `#[cfg(test)]` module.</summary>
    private static bool[] TestModuleMask(string[] lines)
    {
        var mask = new bool[lines.Length];
        var testDepths = new Stack<int>();
        bool pending = false;
        int depth = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Contains("#[cfg(test)]")) pending = true;
            mask[i] = pending || testDepths.Count > 0;
            string code = StripRustNoise(line);
            foreach (char ch in code)
            {
                if (ch == '{')
                {
                    if (pending)
                    {
                        testDepths.Push(depth);
                        pending = false;
                    }
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (testDepths.Count > 0 && depth == testDepths.Peek())
                    {
                        testDepths.Pop();
                    }
                }
            }
        }
        return mask;
    }

    /// <summary>Removes string literals and comments so brace counting and
    /// token scans do not trip over prose.</summary>
    private static string StripRustNoise(string line)
    {
        string noBlock = Regex.Replace(line, "/\\*.*?\\*/", " ");
        int comment = noBlock.IndexOf("//", StringComparison.Ordinal);
        if (comment >= 0) noBlock = noBlock[..comment];
        return Regex.Replace(noBlock, "\"(\\\\.|[^\"\\\\])*\"", "\"\"");
    }
}
