using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PoeRegex.Core.Data;

namespace PoeRegex.Data.Build;

/// <summary>
/// Compares the committed RePoE/PoB inventory with what the public export
/// currently serves. The point is to notice a newly added table before a
/// feature depends on data that we never fetched.
/// </summary>
public static class DataAudit
{
    private const string DefaultManifest = "data/repoe.manifest.json";

    public static int Run(string[] args) =>
        RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        var opts = ParseOptions(args);
        var source = GetValue(opts, "--source", "repoe").Trim().ToLowerInvariant();
        if (source == "exiledata")
            return await RunExileDataAsync(opts);
        if (source != "repoe")
        {
            Console.Error.WriteLine($"unknown audit source '{source}' (expected repoe or exiledata)");
            return 2;
        }
        var manifestPath = GetValue(opts, "--manifest", DefaultManifest);
        var outPath = GetValue(opts, "--out", "");
        var check = !opts.ContainsKey("--no-check");

        if (!File.Exists(manifestPath))
        {
            Console.Error.WriteLine($"manifest not found: {manifestPath}");
            return 1;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var lines = new List<string>
        {
            $"# RePoE data audit — {DateTime.UtcNow:yyyy-MM-dd}",
            "",
            $"Manifest: `{manifestPath}`",
            "",
        };
        var failed = false;

        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PoeRegex.Data.Build/0.1");

        foreach (var export in doc.RootElement.GetProperty("exports").EnumerateArray())
        {
            var id = export.GetProperty("id").GetString() ?? "?";
            var baseUrl = export.GetProperty("baseUrl").GetString() ?? "";
            // Some exports (PoE1) publish a generated README index instead of a
            // browsable directory; point the audit at the real listing.
            var indexUrl = export.TryGetProperty("indexUrl", out var iu)
                ? iu.GetString() ?? baseUrl + "/"
                : baseUrl + "/";
            var entries = export.GetProperty("entries").EnumerateArray().ToList();
            var mapped = entries
                .Select(e => e.GetProperty("path").GetString() ?? "")
                .Where(p => p.Length > 0)
                .ToHashSet(StringComparer.Ordinal);

            lines.Add($"## {id}");
            lines.Add("");
            lines.Add($"Source: {baseUrl}");

            var rootHtml = await Fetch(http, indexUrl);
            var remoteRoot = ParseIndex(rootHtml, isMainExport: id == "poe2")
                .Where(p => !p.StartsWith("stat_translations/", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            var mappedRoot = mapped
                .Where(p => !p.StartsWith("stat_translations/", StringComparison.Ordinal))
                .Where(p => p.TrimEnd('/').IndexOf('/') < 0)
                .ToHashSet(StringComparer.Ordinal);

            var rootUnmapped = remoteRoot.Except(mappedRoot, StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            var rootMissing = mappedRoot.Except(remoteRoot, StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();

            lines.Add($"Root entries: {mappedRoot.Count} mapped, {remoteRoot.Count} remote");
            AddList(lines, "Unmapped root entries", rootUnmapped);
            AddList(lines, "Mapped root entries no longer served", rootMissing);
            if (rootUnmapped.Count > 0) failed = true;

            if (id == "poe2")
            {
                var transUrl = baseUrl.TrimEnd('/') + "/stat_translations/";
                var transHtml = await Fetch(http, transUrl);
                // The directory index lists paths relative to stat_translations/;
                // normalize them back to export-root paths for comparison.
                var remoteTrans = ParseIndex(transHtml, isMainExport: true)
                    .Select(p => "stat_translations/" + p)
                    .ToHashSet(StringComparer.Ordinal);
                var mappedTrans = mapped
                    .Where(p => p.StartsWith("stat_translations/", StringComparison.Ordinal))
                    .Where(p => p.Length > "stat_translations/".Length)
                    .ToHashSet(StringComparer.Ordinal);
                var transUnmapped = remoteTrans.Except(mappedTrans, StringComparer.Ordinal)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
                var transMissing = mappedTrans.Except(remoteTrans, StringComparer.Ordinal)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
                lines.Add(
                    $"Stat-translation files: {mappedTrans.Count} mapped, {remoteTrans.Count} remote");
                AddList(lines, "Unmapped stat-translation files", transUnmapped);
                AddList(lines, "Mapped stat-translation files no longer served", transMissing);
                if (transUnmapped.Count > 0) failed = true;
            }

            lines.Add("");
        }

        lines.Add(failed ? "**RESULT: FAIL — new or unmapped export entries.**" : "**RESULT: PASS**");
        var report = string.Join('\n', lines) + "\n";
        Console.Write(report);
        if (outPath.Length > 0)
        {
            WriteReport(outPath, report);
            Console.WriteLine($"wrote {outPath}");
        }

        return check && failed ? 1 : 0;
    }

    internal static IReadOnlyList<string> ExileDataFiles(string game) =>
        game == "poe1"
            ? [
                "base_items.min.json",
                "mods.min.json",
                "mods_by_base.min.json",
                "item_classes.min.json",
            ]
            : [
                "augments.min.json",
                "base_items.min.json",
                "item_classes.min.json",
                "mods.min.json",
                "mods_by_base.min.json",
                "stat_translations/advanced_mod_stat_descriptions.min.json",
                "stat_translations/stat_descriptions.min.json",
                "stat_value_handlers.min.json",
                "stats_by_file.min.json",
            ];

    /// <summary>
    /// Manifest-based audit for the ExileData source. It verifies the
    /// required min files and the fetched snapshot, classifies the export
    /// by kind/folder, and surfaces gated classes that the raw export marks
    /// released so a maintainer can confirm them.
    /// </summary>
    private static async Task<int> RunExileDataAsync(
        IReadOnlyDictionary<string, string> opts)
    {
        var game = GetValue(opts, "--game", "poe2").Trim().ToLowerInvariant();
        if (game is not ("poe1" or "poe2"))
        {
            Console.Error.WriteLine($"unknown audit game '{game}' (expected poe1 or poe2)");
            return 2;
        }
        var version = GetValue(opts, "--version", "latest");
        var outPath = GetValue(opts, "--out", "");
        var check = !opts.ContainsKey("--no-check");
        var snapshotPath = GetValue(opts, "--snapshot",
            game == "poe1" ? "data/poe1.snapshot.json" : "data/repoe.snapshot.json");
        var manifestUrl = $"https://data.exiledata.dev/{game}/{version}/manifest.json";

        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PoeRegex.Data.Build/0.1");
        JsonDocument manifest;
        try
        {
            manifest = JsonDocument.Parse(
                await http.GetStringAsync(manifestUrl));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"manifest fetch failed: {manifestUrl}: {ex.Message}");
            return 1;
        }

        using (manifest)
        {
            var root = manifest.RootElement;
            var gameVersion = root.GetProperty("gameVersion").GetString() ?? version;
            var generatedAt = root.GetProperty("generatedAt").GetString() ?? "";
            var files = root.GetProperty("files").EnumerateArray().ToList();
            var minFiles = new Dictionary<string, (long Bytes, string Sha256)>(
                StringComparer.Ordinal);
            foreach (var file in files)
            {
                if (!file.TryGetProperty("min", out var min) ||
                    min.ValueKind != JsonValueKind.Object)
                    continue;
                var path = min.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrEmpty(path)) continue;
                var bytes = min.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0;
                var sha = min.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                if (!string.IsNullOrEmpty(sha)) minFiles[path] = (bytes, sha);
            }

            var required = ExileDataFiles(game);
            var missing = required.Where(f => !minFiles.ContainsKey(f))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
            var failed = missing.Count > 0;
            var lines = new List<string>
            {
                $"# ExileData data audit — {DateTime.UtcNow:yyyy-MM-dd}",
                "",
                $"Manifest: `{manifestUrl}`",
                $"Game: `{game}`",
                $"Version: `{gameVersion}` (generated {generatedAt})",
                $"Required files: {required.Count}",
            };
            AddList(lines, "Missing required files", missing);

            var kinds = files
                .GroupBy(f => f.GetProperty("kind").GetString() ?? "?")
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key}: {g.Count()}");
            lines.Add("");
            lines.Add($"Manifest files by kind: {string.Join(", ", kinds)}");
            var folders = files
                .GroupBy(f => f.TryGetProperty("folder", out var folder) &&
                              folder.ValueKind == JsonValueKind.String
                    ? folder.GetString() ?? "root"
                    : "root")
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => $"{g.Key}: {g.Count()}");
            lines.Add($"Manifest files by folder: {string.Join(", ", folders)}");

            if (File.Exists(snapshotPath))
            {
                using var snap = JsonDocument.Parse(File.ReadAllText(snapshotPath));
                var snapRoot = snap.RootElement;
                var snapVersion = snapRoot.TryGetProperty("dataVersion", out var sv)
                    ? sv.GetString()
                    : null;
                var snapKind = snapRoot.TryGetProperty("sourceKind", out var sk)
                    ? sk.GetString()
                    : null;
                var snapFiles = new Dictionary<string, (long Bytes, string Sha256)>(
                    StringComparer.Ordinal);
                if (snapRoot.TryGetProperty("files", out var sf) &&
                    sf.ValueKind == JsonValueKind.Array)
                {
                    foreach (var f in sf.EnumerateArray())
                    {
                        var path = f.TryGetProperty("path", out var p) ? p.GetString() : null;
                        if (string.IsNullOrEmpty(path)) continue;
                        snapFiles[path] = (
                            f.TryGetProperty("bytes", out var b) ? b.GetInt64() : 0,
                            f.TryGetProperty("sha256", out var s) ? s.GetString() ?? "" : "");
                    }
                }
                var mismatches = new List<string>();
                if (!string.Equals(snapVersion, gameVersion, StringComparison.Ordinal))
                    mismatches.Add($"dataVersion '{snapVersion}' != manifest '{gameVersion}'");
                if (!string.Equals(snapKind, "exiledata", StringComparison.OrdinalIgnoreCase))
                    mismatches.Add($"sourceKind '{snapKind}' is not exiledata");
                foreach (var file in required)
                {
                    if (!minFiles.TryGetValue(file, out var expected)) continue;
                    if (!snapFiles.TryGetValue(file, out var actual))
                    {
                        mismatches.Add($"{file}: missing from snapshot");
                        continue;
                    }
                    if (actual.Bytes != expected.Bytes ||
                        !string.Equals(actual.Sha256, expected.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                        mismatches.Add($"{file}: snapshot hash/size differs from manifest");
                }
                lines.Add("");
                lines.Add($"Snapshot: `{snapshotPath}`");
                AddList(lines, "Snapshot mismatches", mismatches);
                if (mismatches.Count > 0) failed = true;
            }
            else
            {
                lines.Add("");
                lines.Add($"Snapshot: `{snapshotPath}` not found");
                if (check) failed = true;
            }

            var rawBaseItems = Path.Combine("data", "raw", game, "base_items.min.json");
            if (File.Exists(rawBaseItems))
            {
                var counts = ReleasedBaseCounts(rawBaseItems);
                var gated = GameItemClasses.NotInGame
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .Select(c => (Class: c, Count: counts.GetValueOrDefault(c)))
                    .Where(x => x.Count > 0)
                    .Select(x => $"{x.Class}: {x.Count}")
                    .ToList();
                AddList(lines,
                    "Gated classes with released raw bases (review; confirm with maintainer)",
                    gated);
                var interested = new[]
                {
                    "TowerShield", "CrestShield", "Targe",
                    "Dagger", "One Hand Sword", "Two Hand Sword", "TrapTool",
                };
                lines.Add("");
                lines.Add("1.0 class base counts: " + string.Join(", ",
                    interested.Select(c => $"{c}: {counts.GetValueOrDefault(c)}")));
            }

            lines.Add("");
            lines.Add(failed
                ? "**RESULT: FAIL — required files, snapshot, or classification mismatch.**"
                : "**RESULT: PASS**");
            var report = string.Join('\n', lines) + "\n";
            Console.Write(report);
            if (outPath.Length > 0)
            {
                WriteReport(outPath, report);
                Console.WriteLine($"wrote {outPath}");
            }
            return check && failed ? 1 : 0;
        }
    }

    private static Dictionary<string, int> ReleasedBaseCounts(string path)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var item = prop.Value;
            if (item.TryGetProperty("release_state", out var rs) &&
                !string.Equals(rs.GetString(), "released", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!item.TryGetProperty("item_class", out var ic)) continue;
            var cls = ic.GetString();
            if (string.IsNullOrEmpty(cls)) continue;
            counts[cls] = counts.GetValueOrDefault(cls) + 1;
        }
        return counts;
    }

    /// <summary>
    /// Write the audit report. A bare filename (for example the scheduled
    /// workflow's `--out data-audit.md`) has no directory component, so do
    /// not try to create an empty directory.
    /// </summary>
    internal static void WriteReport(string outPath, string report)
    {
        var directory = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(outPath, report);
    }

    /// <summary>
    /// Pulls the hrefs out of the hosted directory index and normalizes them
    /// into paths relative to the export root. The tree generator prefixes
    /// hrefs with `.data/` and `./`; normalize both.
    /// </summary>
    internal static IReadOnlyList<string> ParseIndex(string html, bool isMainExport)
    {
        var result = new List<string>();
        foreach (Match match in Regex.Matches(
                     html,
                     "href=\"([^\"]+)\"[^>]*>(.*?)</a>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var href = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value);
            if (href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            if (href is "../" or "./" or "." or "..") continue;
            if (href.StartsWith("../", StringComparison.Ordinal)) continue;

            var path = href;
            if (isMainExport)
            {
                if (path.StartsWith(".data/", StringComparison.Ordinal))
                    path = path[".data/".Length..];
                else if (path.StartsWith("./", StringComparison.Ordinal))
                    path = path[2..];
            }
            else if (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }

            path = path.Trim('/');
            if (path.Length == 0 || path is "." or "data") continue;
            result.Add(path + (href.EndsWith('/') ? "/" : ""));
        }
        return result.Distinct(StringComparer.Ordinal).ToList();
    }

    private static async Task<string> Fetch(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    private static void AddList(List<string> lines, string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0) return;
        lines.Add("");
        lines.Add($"{title} ({items.Count}):");
        foreach (var item in items) lines.Add($"- `{item}`");
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                result[args[i]] = args[++i];
            }
            else
            {
                result[args[i]] = "";
            }
        }
        return result;
    }

    private static string GetValue(
        IReadOnlyDictionary<string, string> opts, string key, string fallback) =>
        opts.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;
}
