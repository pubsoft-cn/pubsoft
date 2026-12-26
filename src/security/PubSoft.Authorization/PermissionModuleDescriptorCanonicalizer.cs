using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PubSoft.Authorization;


/// <summary>
/// Canonical serialization and content hashing for permission module descriptor entries. Producer
/// and consumer must use the same canonicalizer, otherwise hashes never match - this type is the
/// single implementation both sides share. Canonical rules: modules are ordered by
/// (clientCode, moduleKey) ordinally; customPermissions and apiPaths are each ordered ordinally;
/// key names and key order are pinned with no insignificant whitespace, UTF-8 without BOM; null and
/// empty collections are canonically equivalent (both serialize as <c>[]</c>); the description key is
/// always present even when null. The canonical byte shape is itself a compatibility contract -
/// exporters and importers written against earlier versions of these rules produce identical hashes.
/// </summary>
public static class PermissionModuleDescriptorCanonicalizer
{
    /// <summary>Prefix of the formatted content hash.</summary>
    public const string HashPrefix = "sha256:";

    /// <summary>Serializes the entries into their canonical form.</summary>
    public static string Canonicalize(IEnumerable<PermissionModuleDescriptorEntry> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var ordered = modules
            .OrderBy(m => m.ClientCode, StringComparer.Ordinal)
            .ThenBy(m => m.ModuleKey, StringComparer.Ordinal)
            .Select(m => new CanonicalModuleEntry
            {
                ModuleKey = m.ModuleKey,
                ClientCode = m.ClientCode,
                DisplayName = m.DisplayName,
                Description = m.Description,
                AvailableFlags = m.AvailableFlags,
                CustomPermissions = (m.CustomPermissions ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                SortOrder = m.SortOrder,
                ApiPaths = (m.ApiPaths ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            })
            .ToList();
        return JsonSerializer.Serialize(ordered, PermissionModuleCanonicalJsonContext.Default.ListCanonicalModuleEntry);
    }

    /// <summary>Computes the formatted hash (<c>sha256:&lt;lowercase hex&gt;</c>) of a canonical serialization.</summary>
    public static string ComputeHash(string canonical)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return HashPrefix + Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Canonicalizes the entries and computes their content hash in one step.</summary>
    public static string ComputeModulesHash(IEnumerable<PermissionModuleDescriptorEntry> modules)
        => ComputeHash(Canonicalize(modules));

    /// <summary>
    /// Hash integrity verification - recomputes the canonical hash over the document's modules and
    /// compares it against the declared <see cref="PermissionModuleDescriptorDocument.ContentHash"/>.
    /// A mismatch is the explicit signal of a corrupted or spliced document.
    /// </summary>
    public static bool VerifyContentHash(PermissionModuleDescriptorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.ContentHash is null || !document.ContentHash.StartsWith(HashPrefix, StringComparison.Ordinal))
            return false;
        return string.Equals(ComputeModulesHash(document.Modules), document.ContentHash, StringComparison.Ordinal);
    }
}
