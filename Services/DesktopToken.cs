using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cbubble.Services;

/// <summary>
/// Reads the claude.ai OAuth token that the Claude Desktop app keeps for its bundled Claude Code,
/// so the usage figures show without a terminal `claude` session ever running on this PC.
///
/// The desktop app is an Electron app and stores its token the way Chromium's OSCrypt does:
/// an AES-256-GCM key sits DPAPI-wrapped in "Local State", and each encrypted value is
/// "v10" || nonce(12) || ciphertext || tag(16). Everything here is read-only, runs as the
/// signed-in user, and gives null whenever the layout isn't what we expect. The token is used
/// exactly like the CLI's: only to read usage from api.anthropic.com, never written or sent elsewhere.
/// </summary>
internal static class DesktopToken
{
    private static readonly string[] CacheKeys = { "oauth:tokenCacheV2", "oauth:tokenCache" };
    private const string InferenceScope = "user:inference";
    private const string ProfileScope = "user:profile";

    public readonly record struct Result(string Token, string Plan, DateTimeOffset? ExpiresAt);

    public static Result? Read()
    {
        foreach (var dir in DataDirectories())
        {
            try
            {
                var configPath = Path.Combine(dir, "config.json");
                var statePath = Path.Combine(dir, "Local State");
                if (!File.Exists(configPath) || !File.Exists(statePath)) continue;

                var key = OsCryptKey(statePath);
                if (key is null) continue;

                using var config = JsonDocument.Parse(File.ReadAllText(configPath));
                foreach (var cacheKey in CacheKeys)
                {
                    if (!config.RootElement.TryGetProperty(cacheKey, out var v) || v.ValueKind != JsonValueKind.String) continue;
                    var plain = Decrypt(v.GetString()!, key);
                    if (plain is null) continue;
                    var token = SelectToken(plain);
                    if (token is not null) return token;
                }
            }
            catch
            {
                // Try the next candidate directory.
            }
        }
        return null;
    }

    /// <summary>The desktop app's data folders, newest layout first.</summary>
    private static IEnumerable<string> DataDirectories()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // %LOCALAPPDATA%\Claude-Data\claude_<publisher>
        var claudeData = Path.Combine(local, "Claude-Data");
        if (Directory.Exists(claudeData))
            foreach (var d in Directory.EnumerateDirectories(claudeData, "claude_*"))
                yield return d;

        // %APPDATA%\Claude
        yield return Path.Combine(roaming, "Claude");

        // Store (MSIX) install: %LOCALAPPDATA%\Packages\Claude_<publisher>\LocalCache\Roaming\Claude
        var packages = Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
            foreach (var d in Directory.EnumerateDirectories(packages, "Claude_*"))
                yield return Path.Combine(d, "LocalCache", "Roaming", "Claude");
    }

    private static byte[]? OsCryptKey(string statePath)
    {
        using var state = JsonDocument.Parse(File.ReadAllText(statePath));
        if (!state.RootElement.TryGetProperty("os_crypt", out var osc)
            || !osc.TryGetProperty("encrypted_key", out var ek) || ek.ValueKind != JsonValueKind.String)
            return null;
        var wrapped = Convert.FromBase64String(ek.GetString()!);
        if (wrapped.Length < 5 || Encoding.ASCII.GetString(wrapped, 0, 5) != "DPAPI") return null;
        return ProtectedData.Unprotect(wrapped[5..], null, DataProtectionScope.CurrentUser);
    }

    private static string? Decrypt(string value, byte[] key)
    {
        var blob = Convert.FromBase64String(value);
        if (blob.Length < 3 + 12 + 16 || Encoding.ASCII.GetString(blob, 0, 3) != "v10") return null;
        var nonce = blob[3..15];
        var tag = blob[^16..];
        var cipher = blob[15..^16];
        var plain = new byte[cipher.Length];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(nonce, cipher, tag, plain);
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>
    /// The plaintext is a map keyed "&lt;install&gt;:&lt;user&gt;:&lt;baseUrl&gt;:&lt;scopes&gt;". Prefer an entry with
    /// both the inference and profile scopes (what the usage endpoint needs), then the latest expiry.
    /// </summary>
    private static Result? SelectToken(string plain)
    {
        using var doc = JsonDocument.Parse(plain);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

        Result? best = null;
        (bool, bool, long) bestRank = (false, false, long.MinValue);
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            var token = entry.Value.Str("token");
            if (token.Length == 0) continue;
            var scopes = Scopes(entry.Name);
            var inference = scopes.Contains(InferenceScope);
            DateTimeOffset? expires = entry.Value.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64()) : null;
            var rank = (inference && scopes.Contains(ProfileScope), inference, expires?.ToUnixTimeMilliseconds() ?? long.MinValue);
            if (best is not null && Compare(bestRank, rank) >= 0) continue;
            var plan = entry.Value.Str("subscriptionType");
            best = new Result(token, plan.Length > 0 ? char.ToUpperInvariant(plan[0]) + plan[1..] : "", expires);
            bestRank = rank;
        }
        return best;
    }

    private static int Compare((bool, bool, long) a, (bool, bool, long) b)
    {
        if (a.Item1 != b.Item1) return a.Item1 ? 1 : -1;
        if (a.Item2 != b.Item2) return a.Item2 ? 1 : -1;
        return a.Item3.CompareTo(b.Item3);
    }

    /// <summary>The scopes embedded in an entry's key (after the two ids and the base URL).</summary>
    private static List<string> Scopes(string key)
    {
        var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var scopes = new List<string>();
        if (words.Length > 0)
        {
            var colons = words[0].Split(':');
            if (colons.Length > 3) scopes.Add(colons[^1]); // the first scope trails the ids and URL
        }
        for (var i = 1; i < words.Length; i++) scopes.Add(words[i]);
        return scopes;
    }
}
