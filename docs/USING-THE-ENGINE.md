# Using the Engine in Your Own Project

`PoeRegex.Core` is a self-contained .NET class library for PoE2 and PoE1. Give
it a game catalog and its exact fragment table, describe the search you want,
and it returns a short, in-game-safe quoted regex query.

There are two ways to consume it:

| Approach | Audience | What you get |
|---|---|---|
| **Library** (`PoeRegex.Core`) | .NET apps | In-process compile and data access |
| **CLI subprocess** (`poe-regex ... --json`) | Any language | Same PoE2 compiler over stdin/stdout; the web workbench is the multi-game surface |

## What the engine does

- Resolves modifier requirements (catalog mod ids or free text) to exact
  precomputed fragments.
- Applies value floors (`--min`) as digit-range patterns.
- ANDs quoted blocks, merges included mods into one `|` alternation, factors
  common prefixes, and emits the exclusion shape `"!..."` for both games.
- Enforces the 250-character limit shared by both games.
- Targets the advanced item-search text: ranged stats show `roll(min-max)`;
  normal display is presentation only. The shipped table declares
  `targetModel: advanced-ranges-v1`.
- Never searches for fragments at runtime. If the table is missing or stale,
  the affected modifier is reported as unresolved instead of falling back to a
  heuristic.

## 1. Reference it

```xml
<ItemGroup>
  <ProjectReference Include="..\PoeRegex.Core\PoeRegex.Core.csproj" />
</ItemGroup>
```

The library targets `net11.0`, has only BCL dependencies, and is
`IsAotCompatible`.

## 2. The pipeline

```csharp
using PoeRegex.Core;
using PoeRegex.Core.Compilation;
using PoeRegex.Core.Data;

// 1. Load the embedded PoE2 catalog and exact table.
var corpus = new EngineCorpus(new EmbeddedCatalogSource().Load());

// 2. Build the compiler once.
var compiler = new PoeRegexCompiler(corpus);

// 3. Describe what you want.
var spec = new QuerySpecification
{
    ItemClass = "Ring",
    IncludedModifiers = [new ModifierRequirement("IncreasedLife6", 80)],
    ExcludedModifiers = [new ModifierRequirement("reflect")],
    Keywords = ["ilvl:60"],
};

// 4. Compile.
var result = compiler.Compile(spec);
Console.WriteLine(result.Query);
```

Output is deterministic for the same input and catalog.

For PoE1, load the catalog, table, and vendor corpus explicitly:

```csharp
var catalog = new FileCatalogSource("data/catalogs/poe1.catalog.json").Load();
var table = JsonSerializer.Deserialize(
    File.ReadAllText("data/catalogs/poe1.fragments.json"),
    CatalogJsonContext.Default.FragmentTable);
var vendor = JsonSerializer.Deserialize(
    File.ReadAllText("data/catalogs/poe1.vendor-corpus.json"),
    CatalogJsonContext.Default.VendorCorpusFile);
var corpus = new EngineCorpus(catalog, table, vendor);
```

`EngineCorpus.Syntax` then selects the PoE1 dialect. The web app wraps this in
`GameData` and `GameDataLoader` so the data is fetched lazily and cached per
game.

## 3. `QuerySpecification`

```csharp
public sealed record QuerySpecification
{
    public string? ItemClass { get; init; }
    public IReadOnlyList<ModifierRequirement> IncludedModifiers { get; init; }
    public IReadOnlyList<IReadOnlyList<ModifierRequirement>> RequiredGroups { get; init; }
    public IReadOnlyList<ModifierRequirement> ExcludedModifiers { get; init; }
    public IReadOnlyList<string> Keywords { get; init; }
    public bool AllowOverflow { get; init; }
}
```

`ModifierRequirement(Value, MinValue?, IsRegex?, MaxValue?, RangeModIds?)`
accepts a catalog mod id or free text.

- **Mod id** — resolves to the exact precomputed fragment. With `MinValue`,
  the fragment becomes a digit-range pattern that matches every roll at or
  above the value. With `MaxValue`, it becomes a bounded range (a floor alone
  keeps the "this or higher" behavior).
- **Tier range** — `RangeModIds` lists every covered tier variant. The engine
  builds one combined family+range fragment and proves it against the catalog
  by pattern and first-roll value. The range stays in the same quoted block as
  the family text.
- **Free text** — validated, escaped, and emitted as a literal quoted block.

`IncludedModifiers` compile to one `|` alternation: an item needs any one of
them. Each `RequiredGroups` entry compiles to its own quoted block, so an item
needs every group (any member of a group). `PasteSlotCriterion` takes the same
groups; two slots of one item class cannot both require all of their own
mods, so that case falls back to any-of with a `paste-merge-any` warning.

`ItemClass` anchors the query to an item class. Unknown classes produce an
`unresolved-class` warning and are skipped.

`Keywords` are custom search prefixes such as `ilvl:60`, `str:20`, `dex:20`,
and `int:20`.

`AllowOverflow = true` returns a best-effort result instead of throwing when
the query exceeds 250 characters.

## 4. `CompileResult`

```csharp
result.Query          // ready for the in-game search box
result.Length         // query.Length
result.Limit          // 250
result.Exceeded       // Length > Limit (only with AllowOverflow)
result.Diagnostics    // warnings and unresolved diagnostics
```

Diagnostics use `CompilerDiagnostic(Level, Code, Message)` with levels
`Info | Warning | Error`. Stable codes include:

- `unresolved-modifier`
- `unresolved-class`
- `word-boundary`
- `query-shape`

Fatal overflow throws `RegexLengthOverflowException(RequestedLength, Limit)`
unless `AllowOverflow` is true.

## 5. Catalog sources

```csharp
public interface ICatalogSource
{
    Catalog Load();
}
```

- `EmbeddedCatalogSource` — the shipped PoE2 catalog, recommended for PoE2.
- `FileCatalogSource(path)` — reads a catalog JSON file; use it for PoE1 or custom catalogs.
- Custom sources can load from a database, API, or another format. `Catalog`
  is a plain POCO and source-generated JSON is available through
  `CatalogJsonContext`.

The PoE2 exact table is embedded separately; PoE1 supplies its own table and
vendor corpus through `EngineCorpus`. A catalog with a different `DataVersion`
disables a mismatched embedded table; the engine then reports unresolved
modifiers rather than guessing.

## 6. Discovering ids and classes

```csharp
corpus.Catalog.ItemClasses
corpus.Mods
corpus.FindItemClass("Ring")
corpus.FindMod("IncreasedLife6")
corpus.ClassesForMod("IncreasedLife6")
corpus.ClassNamePrefix("Ring")
```

Table access:

```csharp
corpus.HasPrecomputedFragments
corpus.PrecomputedDataVersion
corpus.PrecomputedGlobal
corpus.PrecomputedForClass("Ring")
corpus.TryPrecomputedFragment(pattern, "Ring", out var fragment)
corpus.PrecomputedFragments()
```

`PrecomputedFragments()` is the reverse index used by the web importer.

## 7. Threshold and range patterns

A `MinValue` expands to every family member whose span intersects the filter,
then builds a proven range from the floor to the pattern’s catalog maximum:

```csharp
new ModifierRequirement("IncreasedLife6", 80)
```

The resulting term matches every roll at or above 80, including better tiers
and the advanced `roll(min-max)` display shape, without matching a longer
line such as “25% increased Movement Speed while Sprinting”.

A `MaxValue` (with or without a floor) produces a bounded range:

```csharp
new ModifierRequirement("IncreasedLife8", 110, MaxValue: 119)
```

A tier range covers several variants with one fragment:

```csharp
new ModifierRequirement(
    "IncreasedLife8", 100, MaxValue: 214,
    RangeModIds: ["IncreasedLife8", "IncreasedLife9", "IncreasedLife10"])
```

The range candidate uses character classes/ranges/alternations when shorter;
consecutive digits collapse into ranges (`1[2-7]\d`), and a pure
concatenation is not wrapped in parentheses.
Every matched catalog line must have an allowed pattern and its first roll
must sit inside the requested intervals; a range endpoint in
`roll(low-high)` cannot satisfy the roll. Integer stats use whole numbers;
decimal stats keep the displayed precision and accept extra fractional digits
(such as `2.03` in a `1.5–2.5` stat).

`CompactionEngine.PlanMany` is the single entry point: it canonicalizes the
requirements into `StatConstraint`s, merges exact tiers/“or better”/family
picks into one interval set, and plans each family once. For integer stats it
also synthesizes an exact candidate from the catalog rolls in the intervals;
a fixed-tier range such as 15–35 becomes `15|[23][05]`, and the catalog proof
still rejects any candidate that matches an out-of-range roll. Full-family coverage
uses the exact table fragment; a multi-value subset prefers the proven range;
a single-value family keeps the shortest form. The result is independent of
requirement order.

## 8. Paste composition

`PasteComposer` builds a multi-slot stash/vendor paste:

```csharp
var composer = new PasteComposer(corpus);
var paste = composer.Compose(
[
    new PasteSlotCriterion("Ring", [new ModifierRequirement("IncreasedLife6")], "ring"),
    new PasteSlotCriterion("Amulet", [], "amulet"),
], []);
```

The anchor lists every selected class; modded criteria become exclusion
groups. `validateRecall` is on by default and reports `paste-recall` /
`paste-anchor` diagnostics.

## 9. Explain

```csharp
var explainer = new Explainer(corpus);
var explanation = explainer.Explain(result.Query, "Ring");
```

`ExplainResult` reports token kinds, matching lines, candidate mods, and
per-token class sets. Explain is the one intentionally expensive operation;
the web app caches it and warms it after idle.

## 10. AOT

The library is `IsAotCompatible`, uses source-generated JSON, and has no
reflection-based serialization. Native AOT consumers work without extra
configuration.

## 11. CLI

```sh
poe-regex generate --class Ring --include "to maximum Life" \
  --min "increased rarity:30" --exclude reflect --ilvl 60 --clipboard
poe-regex list-classes
poe-regex list-mods --class Ring --search life
poe-regex validate --query '"to maximum Life"'
poe-regex explain --class Ring --query '"life" "I"'
```

Every command supports `--json`. The CLI emits exactly one JSON document on
stdout; diagnostics and errors go to stderr.

Example:

```sh
poe-regex generate --class Ring --include "to maximum Life" --json
```

```json
{
  "query": "\u0022: Ri\u0022 \u0022to maximum Life\u0022",
  "length": 24,
  "limit": 250,
  "exceeded": false,
  "diagnostics": []
}
```

## 12. Data rebuilds

```sh
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- fetch
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- build
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- corpus
dotnet run --project tools/PoeRegex.Data.Build --configuration Release -- matrix-solve --from-scratch
```

`matrix-solve` writes the exact table, matrix, proof, and status and fails if
a shorter legal form exists. The heavy matrix commands reject Debug builds;
use `--configuration Release` or `tools/data-build.sh` so they run at release
speed.

## 13. PoE1

PoE1 is not part of the current product. It is scoped as a separate profile
with its own catalog, target model, corpus, table, proof, and query composer;
see [`POE1-SCOPE.md`](POE1-SCOPE.md). The fragment solver is game-agnostic;
the old heuristic selector is gone.
