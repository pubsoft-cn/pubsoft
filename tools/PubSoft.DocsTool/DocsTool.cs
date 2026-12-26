using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PubSoft.DocsTool;

/// <summary>
/// README documentation-drift gate, backed by the real compiled public surface —
/// reflection over the built PubSoft.* assemblies plus Roslyn parsing of C# fences,
/// not regex over implementation source text.
/// --check: validate machine-owned api-surface blocks, documented symbols, strict contract
/// blocks, named snippets and public API ledgers; exit 1 on drift.
/// --sync: rewrite the machine-owned pubsoft:api-surface block in every package README.
/// </summary>
internal static class DocsTool
{
    private const string Start = "<!-- pubsoft:api-surface:start -->";
    private const string End = "<!-- pubsoft:api-surface:end -->";
    private static readonly string RepoRoot = LocateRepo();

    private static string LocateRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PubSoft.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private sealed record Pkg(string Name, string Dir, string Readme, List<string> Exts, List<string> Props, List<string> Types, IReadOnlyDictionary<string, Type> TypesByName);

    public static int Run(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "--check";
        if (mode is not ("--sync" or "--check" or "--coverage"))
            throw new ArgumentException($"unknown mode {mode}");

        var snippets = LoadSnippets();
        var pkgs = LoadPackages();
        return mode switch
        {
            "--sync" => Sync(pkgs) | SyncSnippets(snippets) | PublicApi(verifyOnly: false),
            "--check" => Check(pkgs) | CheckSnippets(snippets) | PublicApi(verifyOnly: true),
            "--coverage" => Coverage(pkgs),
            _ => throw new ArgumentException($"unknown mode {mode}")
        };
    }

    private static List<Pkg> LoadPackages()
    {
        var list = new List<Pkg>();
        foreach (var dir in Directory.EnumerateDirectories(Path.Combine(RepoRoot, "src"), "*", SearchOption.AllDirectories)
                     .Where(d => File.Exists(Path.Combine(d, "README.md")) && Directory.GetFiles(d, "*.csproj").Length > 0))
        {
            var name = Path.GetFileName(dir);
            var dll = Directory.EnumerateFiles(dir, name + ".dll", SearchOption.AllDirectories)
                .FirstOrDefault(f => f.Contains(Path.Combine("bin", "Release")));
            if (dll is null)
                throw new InvalidOperationException($"Compiled Release assembly not found for {name}. Run `dotnet build PubSoft.sln -c Release` before DocsTool so checks use the real public surface.");
            var exts = new List<string>(); var props = new List<string>(); var types = new List<string>();
            var typesByName = new Dictionary<string, Type>(StringComparer.Ordinal);
            if (dll is not null)
            {
                Assembly asm;
                try { asm = Assembly.LoadFrom(dll); }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException)
                {
                    Console.Error.WriteLine($"warning: unable to load {dll}: {ex.Message}");
                    continue;
                }
                foreach (var t in SafeTypes(asm))
                {
                    var simpleName = t.Name.Split('`')[0];
                    types.Add(simpleName);
                    if (!typesByName.TryGetValue(simpleName, out var existing) || (!existing.IsInterface && t.IsInterface))
                        typesByName[simpleName] = t;
                    if (t.IsAbstract && t.IsSealed) // static class
                        exts.AddRange(t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                            .Where(m => m.Name.Contains("PubSoft"))
                            .Select(m => m.Name));
                    props.AddRange(t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                        .Where(p => p.CanWrite).Select(p => p.Name));
                }
            }
            list.Add(new Pkg(name, dir, Path.Combine(dir, "README.md"), exts.Distinct().OrderBy(x => x).ToList(), props.Distinct().OrderBy(x => x).ToList(), types, typesByName));
        }
        return list;
    }

    private static IEnumerable<Type> SafeTypes(Assembly asm)
    {
        try { return asm.GetExportedTypes(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t is not null)!; }
    }

    private static int Sync(List<Pkg> pkgs)
    {
        var changed = 0;
        foreach (var p in pkgs)
        {
            var rm = File.ReadAllText(p.Readme);
            var block = RenderBlock(p);
            string next;
            if (rm.Contains(Start) && rm.Contains(End))
                next = Regex.Replace(rm, Regex.Escape(Start) + ".*?" + Regex.Escape(End), block, RegexOptions.Singleline);
            else
            {
                var m = Regex.Match(rm, @"(?im)^## [^\n]*surface[^\n]*$");
                if (m.Success)
                {
                    var nxt = Regex.Match(rm[(m.Index + m.Length)..], @"(?m)^## ");
                    var pos = nxt.Success ? m.Index + m.Length + nxt.Index : rm.Length;
                    next = rm[..pos].TrimEnd() + "\n\n" + block + "\n\n" + rm[pos..];
                }
                else
                    next = rm.TrimEnd() + "\n\n## API surface\n\n" + block + "\n";
            }
            if (next != rm) { File.WriteAllText(p.Readme, next); changed++; }
        }
        Console.WriteLine($"updated {changed} READMEs");
        return 0;
    }

    private static string RenderBlock(Pkg p)
    {
        var sb = new StringBuilder(Start).Append('\n')
            .Append("\nMachine-maintained public surface (regenerate: `dotnet run --project tools/PubSoft.DocsTool -c Release -- --sync`).\n\n");
        if (p.Exts.Count > 0)
        {
            sb.Append("**Registration**\n\n| Method |\n|---|---|\n");
            foreach (var m in p.Exts) sb.Append("| `").Append(m).Append("` |\n");
            sb.Append('\n');
        }
        if (p.Props.Count > 0)
            sb.Append("**(options & records)**\n\n`").Append(string.Join("`, `", p.Props.Where(n => n.Length > 4))).Append("`\n\n");
        return sb.Append(End).ToString();
    }

    // ---- type-level test coverage: public types referenced in the layer's test sources ----
    private static readonly Dictionary<string, string?> LayerMap = new()
    {
        ["core"] = "PubSoft.Core.Tests",
        ["platform"] = "PubSoft.Platform.Tests",
        ["host"] = "PubSoft.Host.Tests",
        ["data"] = "PubSoft.Data.Tests",
        ["messaging"] = "PubSoft.Platform.Tests",
        ["security"] = "PubSoft.Security.Tests",
        ["testing"] = null,
        ["analyzers"] = null,
    };

    private static int Coverage(List<Pkg> pkgs)
    {
        var testsDir = Path.Combine(RepoRoot, "tests");
        var testSrc = Directory.EnumerateDirectories(testsDir).ToDictionary(
            d => Path.GetFileName(d)!, d => string.Join("\n", Directory.EnumerateFiles(d, "*.cs").Select(f => File.ReadAllText(f))));
        var allSrc = string.Join("\n", testSrc.Values);
        var total = 0; var covered = 0; var gaps = new Dictionary<string, List<string>>(); var misplaced = new Dictionary<string, int>();
        foreach (var p in pkgs)
        {
            var layer = new DirectoryInfo(p.Dir).Parent!.Name;
            if (!LayerMap.TryGetValue(layer, out var tname) || tname is null) continue;
            var layerSrc = testSrc.GetValueOrDefault(tname, "");
            foreach (var t in p.Types)
            {
                var simple = t.Split('.').Last();
                total++;
                if (allSrc.Contains(simple))
                {
                    covered++;
                    if (!layerSrc.Contains(simple))
                        misplaced[p.Name] = misplaced.GetValueOrDefault(p.Name) + 1;
                }
                else
                    (gaps.TryGetValue(p.Name, out var g) ? g : gaps[p.Name] = []).Add(simple);
            }
        }
        Console.WriteLine($"type-level coverage (global): {covered}/{total} = {covered * 100 / Math.Max(total, 1)}%");
        foreach (var (k, miss) in gaps)
        {
            Console.WriteLine($"\n## {k} ({miss.Count} uncovered)");
            foreach (var t in miss.Take(30)) Console.WriteLine($"   {t}");
            if (miss.Count > 30) Console.WriteLine($"   ... +{miss.Count - 30} more");
        }
        if (misplaced.Count > 0)
        {
            Console.WriteLine("\n## covered-but-wrong-layer");
            foreach (var (k, n) in misplaced) Console.WriteLine($"   {k}: {n}");
        }
        return 0; // informational — not a hard gate
    }

    // ---- PublicAPI.*.txt baselines via the RS0016/RS0017 analyzer codefix ----
    private static int PublicApi(bool verifyOnly)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet",
            $"format analyzers PubSoft.sln {(verifyOnly ? "--verify-no-changes " : "")}--diagnostics RS0016 RS0017 --severity warn")
        { WorkingDirectory = RepoRoot, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
        {
            Console.Write(stdout.GetAwaiter().GetResult());
            Console.Error.Write(stderr.GetAwaiter().GetResult());
        }
        return proc.ExitCode == 0 ? 0 : 1;
    }

    // ---- named snippets: README fenced blocks <= #region snippet_Name ----
    private static readonly Regex SnippetRe = new(@"<!-- pubsoft:snippet:(\w+) -->\s*
?
```(csharp|cs)
(.*?)```", RegexOptions.Singleline);

    private static Dictionary<string, string> LoadSnippets()
    {
        var map = new Dictionary<string, string>();
        var dir = Path.Combine(RepoRoot, "tests", "PubSoft.DocsSnippets");
        foreach (var f in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(text, @"(?m)^[ 	]*#region snippet_(\w+)
?
(.*?)^[ 	]*#endregion", RegexOptions.Singleline))
            {
                // strip common leading indentation so the block pastes flush-left
                var body = m.Groups[2].Value.TrimEnd('\n');
                var lines = body.Split('\n');
                var indent = lines.Where(l => l.Trim().Length > 0)
                    .Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
                map[m.Groups[1].Value] = string.Join('\n', lines.Select(l => l.Length >= indent ? l[indent..] : l)).Trim('\n');
            }
        }
        return map;
    }

    private static int SyncSnippets(Dictionary<string, string> snippets)
    {
        var changed = 0;
        foreach (var rmd in Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "README.md", SearchOption.AllDirectories))
        {
            var rm = File.ReadAllText(rmd);
            var next = SnippetRe.Replace(rm, m => snippets.TryGetValue(m.Groups[1].Value, out var code)
                ? $"<!-- pubsoft:snippet:{m.Groups[1].Value} -->\n```csharp\n{code}\n```"
                : m.Value);
            if (next != rm) { File.WriteAllText(rmd, next); changed++; }
        }
        return changed > 0 ? 0 : 0; // sync never fails; count is informational
    }

    private static int CheckSnippets(Dictionary<string, string> snippets)
    {
        var rows = 0;
        foreach (var rmd in Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "README.md", SearchOption.AllDirectories))
        {
            var rm = File.ReadAllText(rmd);
            foreach (Match m in SnippetRe.Matches(rm))
            {
                var name = m.Groups[1].Value;
                if (!snippets.TryGetValue(name, out var code))
                { Console.WriteLine($"== {Path.GetFileName(Path.GetDirectoryName(rmd))}\n   STALE(snippet-missing-region): {name}"); rows++; }
                else if (m.Groups[3].Value.TrimEnd() != code.TrimEnd())
                { Console.WriteLine($"== {Path.GetFileName(Path.GetDirectoryName(rmd))}\n   STALE(snippet-drift): {name}"); rows++; }
            }
        }
        return rows;
    }

    private static readonly Regex FenceStartRe = new(@"^```(?:csharp|cs)\s*$", RegexOptions.IgnoreCase);
    // PubSoft-branded API names are enforced everywhere. Comments never enter this scan:
    // the text is reconstructed from Roslyn tokens rather than raw markdown text.
    private static readonly Regex ApiNameRe = new(@"\b(\w*PubSoft\w+)\b");
    private static readonly Regex ClaimRe = new(@"`(AddPubSoft\w+|UsePubSoft\w+|[A-Z]\w*Options\b|\w*Provider\b|\w*Extensions\b)\(?`?");

    private static readonly HashSet<string> BclNames = new(StringComparer.Ordinal)
    {
        "BuildServiceProvider", "ServiceProvider", "IServiceProvider", "ServiceCollection", "IServiceCollection",
        "TimeProvider", "ForwardedHeadersOptions", "JwtBearerOptions", "JsonSerializerOptions", "IConnectionMultiplexer",
        "IHealthChecksBuilder", "DbContextOptions", "AddDbContext", "GetRequiredService", "IReadOnlyList", "DbContext",
        "ILoggerFactory", "HttpClient", "IConfiguration", "Task", "ValueTask", "CancellationToken", "IEnumerable",
        "IReadOnlyCollection", "IReadOnlyDictionary", "IQueryable", "ICollection", "IDictionary", "IList", "List",
        "Dictionary", "HashSet", "DateTime", "DateTimeOffset", "TimeSpan", "Guid", "Uri", "Type", "Stream",
        "Memory", "ReadOnlyMemory", "Array", "Object", "String", "Boolean", "Byte", "SByte", "Int16", "UInt16",
        "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "Decimal", "Char", "Exception", "IDisposable",
        "IAsyncDisposable", "Nullable", "System"
    };

    private static readonly IReadOnlyDictionary<string, string> PrimitiveAliases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["string"] = "String",
        ["bool"] = "Boolean",
        ["byte"] = "Byte",
        ["sbyte"] = "SByte",
        ["short"] = "Int16",
        ["ushort"] = "UInt16",
        ["int"] = "Int32",
        ["uint"] = "UInt32",
        ["long"] = "Int64",
        ["ulong"] = "UInt64",
        ["float"] = "Single",
        ["double"] = "Double",
        ["decimal"] = "Decimal",
        ["char"] = "Char",
        ["object"] = "Object",
        ["void"] = "Void",
    };

    private sealed record CSharpFence(string Code, bool StrictContract);

    private static int Check(List<Pkg> pkgs)
    {
        var allSymbols = pkgs.SelectMany(p => p.Types.Concat(p.Exts).Concat(p.Props)).ToHashSet(StringComparer.Ordinal);
        var allTypes = pkgs.SelectMany(p => p.Types).ToHashSet(StringComparer.Ordinal);
        var rows = 0;
        foreach (var p in pkgs)
        {
            foreach (var readme in Readmes(p))
            {
                var rm = File.ReadAllText(readme);
                var isPrimaryReadme = string.Equals(readme, p.Readme, StringComparison.OrdinalIgnoreCase);
                var claimed = ClaimRe.Matches(rm).Select(m => m.Groups[1].Value).Where(c => c.Length > 6 && !BclNames.Contains(c)).ToHashSet(StringComparer.Ordinal);
                var stale = claimed.Where(c => !allSymbols.Contains(c)).OrderBy(x => x).ToList();
                var missing = isPrimaryReadme
                    ? p.Exts.Concat(p.Props.Where(n => n.Length > 4)).Where(x => !rm.Contains(x)).OrderBy(x => x).ToList()
                    : new List<string>();

                var fences = EnumerateCSharpFences(rm).ToArray();
                var blockStale = fences
                    .SelectMany(f =>
                    {
                        var tree = CSharpSyntaxTree.ParseText(f.Code);
                        var codeTokens = string.Join(' ', tree.GetRoot().DescendantTokens().Select(token => token.Text));
                        return ApiNameRe.Matches(codeTokens).Select(m => m.Groups[1].Value);
                    })
                    .Where(n => !allSymbols.Contains(n) && !BclNames.Contains(n))
                    .Distinct().OrderBy(x => x).ToList();

                var contractFindings = fences.Where(f => f.StrictContract)
                    .SelectMany(f => ValidateContractFence(p, f.Code, allTypes))
                    .Distinct().OrderBy(x => x).ToList();
                var surfaceSymbolFindings = ValidateSurfaceTypeClaims(p, rm).ToList();

                var surfaceFindings = new List<string>();
                var actualSurface = Regex.Match(rm, Regex.Escape(Start) + ".*?" + Regex.Escape(End), RegexOptions.Singleline);
                if (isPrimaryReadme)
                {
                    var expectedSurface = RenderBlock(p);
                    if (!actualSurface.Success)
                        surfaceFindings.Add("machine-maintained api-surface block is missing");
                    else if (!string.Equals(NormalizeNewlines(actualSurface.Value), expectedSurface, StringComparison.Ordinal))
                        surfaceFindings.Add("machine-maintained api-surface block differs from the compiled surface");
                }
                else if (actualSurface.Success)
                {
                    surfaceFindings.Add("machine-maintained api-surface block belongs only in the canonical README");
                }

                if (stale.Count == 0 && missing.Count == 0 && blockStale.Count == 0 && contractFindings.Count == 0 && surfaceSymbolFindings.Count == 0 && surfaceFindings.Count == 0) continue;
                rows++;
                Console.WriteLine($"== {p.Name} ({Path.GetFileName(readme)})");
                foreach (var x in stale) Console.WriteLine($"   STALE(doc-only): {x}");
                foreach (var x in missing) Console.WriteLine($"   MISSING(in-code): {x}");
                foreach (var x in blockStale) Console.WriteLine($"   STALE(block-symbol): {x}");
                foreach (var x in contractFindings) Console.WriteLine($"   STALE(contract): {x}");
                foreach (var x in surfaceSymbolFindings) Console.WriteLine($"   STALE(surface-symbol): {x}");
                foreach (var x in surfaceFindings) Console.WriteLine($"   STALE(api-surface): {x}");
            }
        }
        return rows > 0 ? 1 : 0;
    }

    private static string NormalizeNewlines(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static IEnumerable<string> Readmes(Pkg pkg)
    {
        yield return pkg.Readme;
        foreach (var localized in Directory.EnumerateFiles(pkg.Dir, "README.*.md").OrderBy(x => x, StringComparer.Ordinal))
            yield return localized;
    }

    private static IEnumerable<string> ValidateSurfaceTypeClaims(Pkg pkg, string markdown)
    {
        // Hand-written namespace/type rows immediately precede the machine block in the API
        // surface section. Validate those symbols against this package's compiled types and
        // registration methods; unlike the curated prose, they explicitly claim to be API surface.
        var section = Regex.Match(markdown,
            "(?im)^##\\s+(?:Public API surface|API surface|公共 API 面|公开 API 面).*?\\n(.*?)(?=^##\\s|\\z)",
            RegexOptions.Singleline | RegexOptions.Multiline);
        if (!section.Success)
            yield break;

        var withoutMachineBlock = Regex.Replace(section.Groups[1].Value,
            Regex.Escape(Start) + ".*?" + Regex.Escape(End), string.Empty, RegexOptions.Singleline);
        var packageSymbols = pkg.Types.Concat(pkg.Exts).ToHashSet(StringComparer.Ordinal);
        var documented = Regex.Matches(withoutMachineBlock, "`([^`]+)`")
            .Select(match => match.Groups[1].Value.Trim())
            .Where(token => token.Length > 0 && char.IsUpper(token[0])
                && !token.Contains('.', StringComparison.Ordinal)
                && !token.Contains(' ', StringComparison.Ordinal)
                && !token.Contains('(', StringComparison.Ordinal))
            .Select(token => token.Split('<')[0])
            .Where(token => token.Length > 0 && !BclNames.Contains(token))
            .Distinct(StringComparer.Ordinal);
        foreach (var token in documented.Where(token => !packageSymbols.Contains(token)).OrderBy(x => x, StringComparer.Ordinal))
            yield return token;
    }

    private static IEnumerable<CSharpFence> EnumerateCSharpFences(string markdown)
    {
        var inFence = false;
        var strictContract = false;
        var currentHeading = string.Empty;
        var body = new StringBuilder();
        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (!inFence)
            {
                var heading = Regex.Match(line, @"^#{2,6}\s+(.+?)\s*#*\s*$");
                if (heading.Success)
                    currentHeading = heading.Groups[1].Value.Trim().ToLowerInvariant();

                if (FenceStartRe.IsMatch(line.Trim()))
                {
                    inFence = true;
                    strictContract = IsStrictContractHeading(currentHeading);
                    body.Clear();
                }
                continue;
            }

            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                yield return new CSharpFence(body.ToString(), strictContract);
                inFence = false;
                strictContract = false;
                continue;
            }
            body.AppendLine(line);
        }
    }

    private static bool IsStrictContractHeading(string heading)
        => string.Equals(heading, "contract", StringComparison.Ordinal)
            || string.Equals(heading, "契约", StringComparison.Ordinal);

    private static IEnumerable<string> ValidateContractFence(Pkg pkg, string code, HashSet<string> allTypes)
    {
        var findings = new SortedSet<string>(StringComparer.Ordinal);
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        var typeParameters = root.DescendantNodes().OfType<TypeParameterSyntax>()
            .Select(parameter => parameter.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var unknownTypes = root.DescendantNodes().OfType<TypeSyntax>()
            .SelectMany(SimpleTypeNames)
            .Where(name => name.Length > 0 && char.IsUpper(name[0])
                && !typeParameters.Contains(name)
                && !BclNames.Contains(name)
                && !allTypes.Contains(name))
            .Distinct(StringComparer.Ordinal);
        foreach (var typeName in unknownTypes)
            findings.Add($"type '{typeName}' is not in the compiled public surface");

        foreach (var iface in root.DescendantNodes().OfType<InterfaceDeclarationSyntax>())
        {
            var interfaceName = iface.Identifier.ValueText;
            if (!pkg.TypesByName.TryGetValue(interfaceName, out var actual) || !actual.IsInterface)
            {
                if (!allTypes.Contains(interfaceName) && !typeParameters.Contains(interfaceName))
                    findings.Add($"interface '{interfaceName}' is not in the compiled public surface");
                continue;
            }

            var documentedMethods = iface.Members.OfType<MethodDeclarationSyntax>().ToArray();
            var documentedProperties = iface.Members.OfType<PropertyDeclarationSyntax>().ToArray();
            var actualMethods = actual.GetMethods().Where(method => !method.IsSpecialName).ToArray();
            var actualProperties = actual.GetProperties();

            foreach (var methodName in actualMethods.Select(method => method.Name).Except(documentedMethods.Select(method => method.Identifier.ValueText)).Distinct())
                findings.Add($"{interfaceName}.{methodName} is missing from the documented contract");
            foreach (var methodName in documentedMethods.Select(method => method.Identifier.ValueText).Except(actualMethods.Select(method => method.Name)).Distinct())
                findings.Add($"{interfaceName}.{methodName} is not a member of the compiled contract");
            foreach (var propertyName in actualProperties.Select(property => property.Name).Except(documentedProperties.Select(property => property.Identifier.ValueText)).Distinct())
                findings.Add($"{interfaceName}.{propertyName} is missing from the documented contract");
            foreach (var propertyName in documentedProperties.Select(property => property.Identifier.ValueText).Except(actualProperties.Select(property => property.Name)).Distinct())
                findings.Add($"{interfaceName}.{propertyName} is not a member of the compiled contract");

            foreach (var documentedMethod in documentedMethods)
            {
                var candidates = actualMethods.Where(method => method.Name == documentedMethod.Identifier.ValueText).ToArray();
                if (candidates.Length == 0)
                    continue;
                var documentedTypes = documentedMethod.ParameterList.Parameters
                    .Select(parameter => parameter.Type is null ? string.Empty : NormalizeContractTypeName(ContractTypeName(parameter.Type)))
                    .ToArray();
                var documentedReturn = NormalizeContractTypeName(ContractTypeName(documentedMethod.ReturnType));
                var shapeMatchingCandidates = candidates.Where(candidate =>
                {
                    var actualTypes = candidate.GetParameters()
                        .Select(parameter => ReflectionTypeName(parameter.ParameterType))
                        .ToArray();
                    return actualTypes.SequenceEqual(documentedTypes, StringComparer.Ordinal);
                }).ToArray();
                if (shapeMatchingCandidates.Length == 0)
                {
                    findings.Add($"{interfaceName}.{documentedMethod.Identifier.ValueText} parameter shape differs from the compiled contract");
                }
                else if (!shapeMatchingCandidates.Any(candidate => string.Equals(
                    ReflectionTypeName(candidate.ReturnType), documentedReturn, StringComparison.Ordinal)))
                {
                    findings.Add($"{interfaceName}.{documentedMethod.Identifier.ValueText} return type differs from the compiled contract");
                }
            }

            foreach (var documentedProperty in documentedProperties)
            {
                var actualProperty = actualProperties.FirstOrDefault(property => property.Name == documentedProperty.Identifier.ValueText);
                if (actualProperty is null)
                    continue;
                var documentedType = NormalizeContractTypeName(ContractTypeName(documentedProperty.Type));
                var actualType = ReflectionTypeName(actualProperty.PropertyType);
                if (!string.Equals(documentedType, actualType, StringComparison.Ordinal))
                    findings.Add($"{interfaceName}.{documentedProperty.Identifier.ValueText} type differs from the compiled contract");
            }
        }
        return findings;
    }

    private static IEnumerable<string> SimpleTypeNames(TypeSyntax syntax)
    {
        switch (syntax)
        {
            case PredefinedTypeSyntax:
                yield break;
            case IdentifierNameSyntax identifier:
                yield return identifier.Identifier.ValueText;
                yield break;
            case GenericNameSyntax generic:
                yield return generic.Identifier.ValueText;
                foreach (var argument in generic.TypeArgumentList.Arguments)
                    foreach (var name in SimpleTypeNames(argument))
                        yield return name;
                yield break;
            case QualifiedNameSyntax qualified:
                foreach (var name in SimpleTypeNames(qualified.Right))
                    yield return name;
                yield break;
            case AliasQualifiedNameSyntax aliasQualified:
                foreach (var name in SimpleTypeNames(aliasQualified.Name))
                    yield return name;
                yield break;
            case NullableTypeSyntax nullable:
                foreach (var name in SimpleTypeNames(nullable.ElementType))
                    yield return name;
                yield break;
            case ArrayTypeSyntax array:
                foreach (var name in SimpleTypeNames(array.ElementType))
                    yield return name;
                yield break;
            case PointerTypeSyntax pointer:
                foreach (var name in SimpleTypeNames(pointer.ElementType))
                    yield return name;
                yield break;
            case RefTypeSyntax refType:
                foreach (var name in SimpleTypeNames(refType.Type))
                    yield return name;
                yield break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                    foreach (var name in SimpleTypeNames(element.Type))
                        yield return name;
                yield break;
            default:
                foreach (var name in syntax.DescendantNodes().OfType<SimpleNameSyntax>().Select(simple => simple.Identifier.ValueText))
                    yield return name;
                yield break;
        }
    }

    private static string ContractTypeName(TypeSyntax syntax)
        => syntax switch
        {
            PredefinedTypeSyntax predefined => NormalizeContractTypeName(predefined.Keyword.ValueText),
            IdentifierNameSyntax identifier => NormalizeContractTypeName(identifier.Identifier.ValueText),
            GenericNameSyntax generic => NormalizeContractTypeName(generic.Identifier.ValueText)
                + "<" + string.Join(",", generic.TypeArgumentList.Arguments.Select(ContractTypeName)) + ">",
            QualifiedNameSyntax qualified => ContractTypeName(qualified.Right),
            AliasQualifiedNameSyntax aliasQualified => ContractTypeName(aliasQualified.Name),
            // Reflection metadata cannot reliably distinguish reference nullability; compare the
            // runtime shape and let prose/XML carry nullability semantics.
            NullableTypeSyntax nullable => ContractTypeName(nullable.ElementType),
            ArrayTypeSyntax array => ContractTypeName(array.ElementType) + "[]",
            PointerTypeSyntax pointer => ContractTypeName(pointer.ElementType) + "*",
            RefTypeSyntax refType => ContractTypeName(refType.Type),
            _ => syntax.ToString().TrimEnd('?', ' ', '\t'),
        };

    private static string ReflectionTypeName(Type type)
    {
        // Documentation strips reference/value nullability because reflection cannot recover
        // reference nullability reliably; normalize Nullable<T> to the same runtime shape.
        if (Nullable.GetUnderlyingType(type) is { } nullableUnderlying)
            return ReflectionTypeName(nullableUnderlying);
        if (type.IsByRef && type.GetElementType() is { } element)
            return ReflectionTypeName(element);
        if (type.IsArray && type.GetElementType() is { } arrayElement)
            return ReflectionTypeName(arrayElement) + "[]";
        if (type.IsPointer && type.GetElementType() is { } pointerElement)
            return ReflectionTypeName(pointerElement) + "*";
        var simpleName = NormalizeContractTypeName(type.Name.Split('`')[0]);
        if (!type.IsGenericType)
            return simpleName;
        return simpleName + "<" + string.Join(",", type.GetGenericArguments().Select(ReflectionTypeName)) + ">";
    }

    private static string NormalizeContractTypeName(string name)
        => PrimitiveAliases.TryGetValue(name, out var aliased) ? aliased : name;
}
