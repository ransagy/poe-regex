using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace PoeRegex.Web.Core;

/// <summary>A named set of picks (modes, classes, picks; never test items).</summary>
public sealed record SavedPick(string Name, DateTimeOffset SavedAt, WorkbenchSnapshot Snapshot, string Game = "poe2")
{
    public int PickCount =>
        Snapshot.Global.Included.Count + Snapshot.Global.Excluded.Count +
        (Snapshot.Global.AlsoMatchQuality ? 1 : 0) +
        (Snapshot.Global.ClassScope?.Included.Count ?? 0) +
        (Snapshot.Global.ClassScope?.Excluded.Count ?? 0) +
        (Snapshot.ExternalIncludes?.Count ?? 0) +
        (Snapshot.SlotVariants is { Count: > 0 } variants
            ? variants.Values.SelectMany(v => v).Sum(c =>
                c.Included.Count + c.Excluded.Count + (c.AlsoMatchQuality ? 1 : 0))
            : Snapshot.Slots.Values.Sum(c =>
                c.Included.Count + c.Excluded.Count + (c.AlsoMatchQuality ? 1 : 0)));
}

/// <summary>Captures picks as a detached copy and packs them into a share-link fragment.</summary>
public static class SnapshotCodec
{
    public const string FragmentPrefix = "r=";
    private const int MaxJsonBytes = 64 * 1024;
    // Deflate adds only a few bytes per block, so no token within the JSON cap is longer.
    public const int MaxTokenLength = (MaxJsonBytes + 1024) * 4 / 3;

    /// <summary>A deep copy: Capture hands out the live criteria objects.</summary>
    public static WorkbenchSnapshot CaptureCriteria(WorkbenchState state, string game = "poe2")
    {
        var json = JsonSerializer.Serialize(
            WorkbenchSnapshot.Capture(state, game) with { TestItems = [] }, WebJsonContext.Default.WorkbenchSnapshot);
        return JsonSerializer.Deserialize(json, WebJsonContext.Default.WorkbenchSnapshot)!;
    }

    public static string Encode(WorkbenchSnapshot snap)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(snap with { TestItems = [] }, WebJsonContext.Default.WorkbenchSnapshot);
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(json);
        return Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// Content identity for dedup checks. Ignores the schema version and the
    /// single-variant fields that v8 adds over v7, so a v7 share token and the
    /// equivalent v8 workbench compare equal. Extra variants are significant.
    /// </summary>
    public static string CanonicalEncode(WorkbenchSnapshot snap)
    {
        var extraVariants = snap.SlotVariants is { } variants &&
                            variants.Values.Any(list => list.Count > 1);
        var normalized = snap with
        {
            Version = 0,
            SlotVariants = extraVariants ? snap.SlotVariants : null,
            ActiveVariants = extraVariants ? snap.ActiveVariants : null,
        };
        return Encode(normalized);
    }

    /// <summary>Null for anything that is not a well-formed saved pick; shared links are untrusted input.</summary>
    public static WorkbenchSnapshot? Decode(string token)
    {
        if (token.Length > MaxTokenLength) return null;
        try
        {
            var b64 = token.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            using var inflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(b64)), CompressionMode.Decompress);
            using var json = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = inflate.Read(buffer)) > 0)
            {
                if (json.Length + read > MaxJsonBytes) return null;
                json.Write(buffer, 0, read);
            }
            var snap = JsonSerializer.Deserialize(json.ToArray(), WebJsonContext.Default.WorkbenchSnapshot);
            return SnapshotValidator.IsValid(snap) ? snap with { TestItems = [] } : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Reads "r=…" from a URL fragment (with or without the leading '#').</summary>
    public static string? TokenFromFragment(string? fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return null;
        var f = fragment.TrimStart('#');
        return f.StartsWith(FragmentPrefix, StringComparison.Ordinal) && f.Length > FragmentPrefix.Length
            ? f[FragmentPrefix.Length..]
            : null;
    }
}
