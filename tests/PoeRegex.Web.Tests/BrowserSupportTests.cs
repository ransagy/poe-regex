using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeRegex.Web.Tests;

/// <summary>
/// Guards the browser floor against .NET runtime upgrades. The boot gate,
/// fallback panel, docs, and browser-check harness must track the required
/// WebAssembly features and minimum browser versions in browser-support.json.
/// </summary>
public class BrowserSupportTests
{
    private static readonly Regex RuntimePreconditionRegex = new(
        @"This (?:browser/engine|browser|engine) doesn't support (.+?)\. Please",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record BrowserSupport(
        string Runtime,
        IReadOnlyList<FeatureSupport> RequiredFeatures,
        IReadOnlyList<string> OptionalRuntimeProbes,
        IReadOnlyList<string> RuntimePreconditions,
        IReadOnlyList<BrowserMinimum> Browsers,
        IReadOnlyList<string> Documentation);

    private sealed record FeatureSupport(
        string Id,
        string RuntimeProbe,
        string RuntimeOption,
        string ProbeMethod,
        string BootProbe,
        string BootLabel);

    private sealed record BrowserMinimum(
        string Id,
        string Name,
        string Version,
        string Platforms);

    private static string Root()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        File.Exists(Path.Combine(root, "PoeRegex.slnx")).Should().BeTrue(
            $"repository root was not found from {AppContext.BaseDirectory}");
        return root;
    }

    private static BrowserSupport LoadSupport()
    {
        var json = File.ReadAllText(Path.Combine(Root(), "web", "browser-support.json"));
        var support = JsonSerializer.Deserialize<BrowserSupport>(
            json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        support.Should().NotBeNull();
        support!.RequiredFeatures.Should().NotBeEmpty();
        support.Browsers.Should().NotBeEmpty();
        support.Documentation.Should().NotBeEmpty();
        return support;
    }

    private static string RuntimeScript(string fileName)
    {
        var baseDir = new DirectoryInfo(
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var tfm = baseDir.Name;
        var configuration = baseDir.Parent?.Name
            ?? throw new InvalidOperationException($"No configuration directory above {AppContext.BaseDirectory}");
        var path = Path.Combine(Root(), "web", "bin", configuration, tfm, fileName);
        File.Exists(path).Should().BeTrue(
            $"Shipped runtime script not found at {path}. Build web/web.csproj for {configuration}/{tfm} before running this test.");
        return File.ReadAllText(path);
    }

    private static byte[] ParseBytes(string list)
    {
        var bytes = list
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => byte.Parse(value))
            .ToArray();
        bytes.Should().NotBeEmpty();
        return bytes;
    }

    private static (string Method, byte[] Bytes) ExtractRuntimeProbe(string script, string probeName)
    {
        var mappings = Regex.Matches(
            script,
            $@"\b{Regex.Escape(probeName)}\s*:\s*([A-Za-z_$][\w$]*)");
        foreach (Match mapping in mappings)
        {
            var id = mapping.Groups[1].Value;
            var validate = Regex.Match(
                script,
                $@"(?:^|[,;]|\bconst\s+){Regex.Escape(id)}\s*=\s*async\s*\(\)\s*=>\s*WebAssembly\.validate\s*\(\s*new Uint8Array\s*\(\s*\[([0-9,\s]+)\]\s*\)\s*\)");
            if (validate.Success)
                return ("validate", ParseBytes(validate.Groups[1].Value));

            var module = Regex.Match(
                script,
                $@"(?:^|[,;]|\bconst\s+){Regex.Escape(id)}\s*=\s*\(\)\s*=>\s*\(async\s*\(\)\s*=>\s*\{{\s*try\s*\{{\s*return new WebAssembly\.Module\s*\(\s*Uint8Array\.from\s*\(\s*atob\s*\(\s*""([A-Za-z0-9+/=]+)""\s*\)");
            if (module.Success)
                return ("module", Convert.FromBase64String(module.Groups[1].Value));
        }

        throw new InvalidOperationException(
            $"Could not extract runtime feature probe '{probeName}' from the shipped dotnet.js. " +
            "A .NET runtime upgrade may have changed its requirement probes: update boot.js, " +
            "web/browser-support.json, BrowserSupportTests, and the browser-support checks.");
    }

    private static byte[] ExtractBootProbe(string bootJs, string variableName)
    {
        var match = Regex.Match(
            bootJs,
            $@"var\s+{Regex.Escape(variableName)}\s*=\s*new Uint8Array\s*\(\s*\[([0-9,\s]+)\]\s*\)");
        if (!match.Success)
        {
            throw new InvalidOperationException(
                $"boot.js is missing probe variable '{variableName}'. " +
                "Update boot.js and web/browser-support.json together.");
        }
        return ParseBytes(match.Groups[1].Value);
    }

    private static string VisibleText(string html)
    {
        var withoutTags = Regex.Replace(html, "<[^>]+>", " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }

    [Fact]
    public void RuntimeRequiredOptions_MatchSupportManifest()
    {
        var support = LoadSupport();
        var runtimeJs = RuntimeScript("dotnet.runtime.js");

        var assertions = Regex.Matches(
            runtimeJs,
            @"emscriptenBuildOptions\.(wasmEnable[A-Za-z0-9_]+)\s*&&\s*\([^|]*\|\|\s*dt\(!1,""This browser/engine doesn't support ([^""]+)""");
        assertions.Should().NotBeEmpty(
            "the runtime's unsupported-browser assertions were not found; update BrowserSupportTests for the new runtime layout");

        var options = assertions
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var expected = support.RequiredFeatures
            .Select(feature => feature.RuntimeOption)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();

        options.Should().Equal(
            expected,
            "a .NET runtime upgrade changed the required WebAssembly options; update boot.js, " +
            "web/browser-support.json, fallback text/docs, and BrowserSupportTests");
    }

    [Fact]
    public void RuntimeBrowserPreconditions_MatchSupportManifest()
    {
        var support = LoadSupport();
        var scripts = new[] { RuntimeScript("dotnet.js"), RuntimeScript("dotnet.runtime.js") };
        var found = scripts
            .SelectMany(script => RuntimePreconditionRegex.Matches(script).Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var expected = support.RuntimePreconditions
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();

        found.Should().Equal(
            expected,
            "a .NET runtime upgrade changed its browser API preconditions; review whether the " +
            "supported browser floor, boot gate, docs, or secure-context requirement changed, " +
            "then update web/browser-support.json");
    }

    [Fact]
    public void BootGate_ProbesMatchShippedRuntime()
    {
        var support = LoadSupport();
        var dotnetJs = RuntimeScript("dotnet.js");
        var bootJs = File.ReadAllText(Path.Combine(Root(), "web", "wwwroot", "js", "boot.js"));

        foreach (var feature in support.RequiredFeatures)
        {
            var runtimeProbe = ExtractRuntimeProbe(dotnetJs, feature.RuntimeProbe);
            runtimeProbe.Method.Should().Be(
                feature.ProbeMethod,
                $"runtime probe '{feature.RuntimeProbe}' changed method; update boot.js and browser-support.json");

            var bootBytes = ExtractBootProbe(bootJs, feature.BootProbe);
            bootBytes.Should().Equal(
                runtimeProbe.Bytes,
                $"boot.js probe '{feature.BootProbe}' must match the shipped .NET runtime's '{feature.RuntimeProbe}' probe");
            bootJs.Should().Contain(feature.BootLabel);

            var bootCheck = feature.ProbeMethod == "validate"
                ? $@"WebAssembly\.validate\s*\(\s*{Regex.Escape(feature.BootProbe)}\s*\)"
                : $@"new WebAssembly\.Module\s*\(\s*{Regex.Escape(feature.BootProbe)}\s*\)";
            Regex.IsMatch(bootJs, bootCheck).Should().BeTrue(
                $"boot.js must check '{feature.BootProbe}' with {feature.ProbeMethod}");
        }
    }

    [Fact]
    public void FallbackPanel_ListsSupportManifestBrowsers()
    {
        var support = LoadSupport();
        var visibleText = VisibleText(
            File.ReadAllText(Path.Combine(Root(), "web", "wwwroot", "index.html")));

        foreach (var browser in support.Browsers)
        {
            visibleText.Should().Contain(
                $"{browser.Name} {browser.Version} or newer ({browser.Platforms})",
                "the fallback browser list must stay in sync with web/browser-support.json");
        }
    }

    [Fact]
    public void Docs_ListCurrentBrowserMinimums()
    {
        var support = LoadSupport();
        var minimums = string.Join(", ", support.Browsers.Select(browser => $"{browser.Name} {browser.Version}+"));

        foreach (var document in support.Documentation)
        {
            var path = Path.Combine(Root(), document);
            File.Exists(path).Should().BeTrue($"document listed in browser-support.json is missing: {document}");
            File.ReadAllText(path).Should().Contain(
                minimums,
                $"update {document} with the current browser minimums: {minimums}");
        }
    }
}
