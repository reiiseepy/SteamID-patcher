using System.Globalization;
using System.Text;
using Microsoft.Win32;

namespace SteamIdPatcher.Core;

/// <summary>
/// A Steam account known to the local Steam install (persona name + SteamID),
/// discovered from <c>config/loginusers.vdf</c> (SPEC FR-2).
/// </summary>
/// <param name="PersonaName">The account's persona (display) name.</param>
/// <param name="SteamId">The account's SteamID, parsed from its SteamID64 key.</param>
public sealed record LocalAccount(string PersonaName, SteamId SteamId);

/// <summary>
/// Local-only Steam discovery (SPEC FR-2, FR-10-adjacent): reads the Steam
/// install path from the registry and lists accounts from
/// <c>config/loginusers.vdf</c> plus account IDs from <c>userdata/</c>
/// folder names. No registry writes, no network access, no credential
/// handling. Every failure mode degrades gracefully to an empty result so
/// the caller can fall back to manual entry; discovery never throws.
/// </summary>
public static class SteamLocal
{
    /// <summary>
    /// Discovers local Steam accounts.
    /// </summary>
    /// <param name="steamInstallPath">
    /// Steam install directory. When <c>null</c>, it is read from the registry
    /// (<c>HKCU\SOFTWARE\Valve\Steam</c>, <c>SteamPath</c>) via
    /// <see cref="FindSteamInstallPath"/>; if that fails (Steam not installed,
    /// registry unavailable, non-Windows) an empty list is returned.
    /// </param>
    /// <returns>
    /// Accounts parsed from <c>config/loginusers.vdf</c> under the install
    /// path; empty when the path or file is missing or unreadable.
    /// </returns>
    public static IReadOnlyList<LocalAccount> DiscoverAccounts(string? steamInstallPath = null)
    {
        string? root = steamInstallPath ?? FindSteamInstallPath();
        if (string.IsNullOrWhiteSpace(root))
        {
            return Array.Empty<LocalAccount>();
        }

        return ParseLoginUsersVdf(Path.Combine(root, "config", "loginusers.vdf"));
    }

    /// <summary>
    /// Parses a Steam <c>loginusers.vdf</c> file and returns one
    /// <see cref="LocalAccount"/> per entry keyed by a 17-digit SteamID64
    /// that contains a <c>"PersonaName"</c> value.
    /// </summary>
    /// <remarks>
    /// Minimal hand-written parser (no NuGet): the file is tokenised into
    /// quoted strings and braces, then each top-level SteamID64-keyed block
    /// is scanned for its <c>"PersonaName"</c> pair. Entries without a
    /// persona name, keys that do not parse as a valid SteamID
    /// (<see cref="SteamId.TryParse(string?, out SteamId, out string?)"/>),
    /// and duplicate SteamIDs (first wins) are skipped. Other fields such as
    /// <c>RememberPassword</c>/<c>MostRecent</c> are ignored — persona + ID
    /// is sufficient for account picking (FR-2). A missing file yields an
    /// empty list; a malformed file yields whatever accounts were fully
    /// parsed before the damage (possibly none). This method never throws
    /// for missing/malformed/unreadable input.
    /// </remarks>
    public static IReadOnlyList<LocalAccount> ParseLoginUsersVdf(string vdfPath)
    {
        var accounts = new List<LocalAccount>();
        if (string.IsNullOrWhiteSpace(vdfPath))
        {
            return accounts;
        }

        string text;
        try
        {
            if (!File.Exists(vdfPath))
            {
                return accounts;
            }

            text = File.ReadAllText(vdfPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return accounts;
        }

        try
        {
            List<string> tokens = TokenizeVdf(text);
            var seen = new HashSet<ulong>();

            int i = 0;
            while (i < tokens.Count)
            {
                if (!IsSteamId64Key(tokens[i]) || i + 1 >= tokens.Count || tokens[i + 1] != "{")
                {
                    i++;
                    continue;
                }

                string idText = tokens[i];
                string? persona = null;
                int depth = 1;
                i += 2;

                while (i < tokens.Count && depth > 0)
                {
                    string token = tokens[i];
                    if (token == "{")
                    {
                        depth++;
                        i++;
                    }
                    else if (token == "}")
                    {
                        depth--;
                        i++;
                    }
                    else if (depth == 1 && i + 1 < tokens.Count && tokens[i + 1] != "{" && tokens[i + 1] != "}")
                    {
                        // A flat "key" "value" pair inside the account block.
                        if (token == "PersonaName")
                        {
                            persona = tokens[i + 1];
                        }

                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }

                if (persona is not null
                    && SteamId.TryParse(idText, out SteamId steamId, out _)
                    && seen.Add(steamId.Value64))
                {
                    accounts.Add(new LocalAccount(persona, steamId));
                }
            }
        }
        catch (Exception)
        {
            // Malformed input must never break discovery (FR-2 fallback is
            // manual entry): return whatever was parsed before the failure.
        }

        return accounts;
    }

    /// <summary>
    /// Lists the account IDs under <c>&lt;steamInstallPath&gt;/userdata/</c>:
    /// every immediate subdirectory whose name parses as a <c>uint</c>,
    /// sorted ascending. Non-numeric folder names and files are ignored.
    /// Returns an empty list when the path or <c>userdata/</c> folder is
    /// missing; never throws for missing/unreadable input.
    /// </summary>
    public static IReadOnlyList<uint> ListUserdataAccountIds(string steamInstallPath)
    {
        var ids = new List<uint>();
        if (string.IsNullOrWhiteSpace(steamInstallPath))
        {
            return ids;
        }

        try
        {
            string userdataPath = Path.Combine(steamInstallPath, "userdata");
            if (!Directory.Exists(userdataPath))
            {
                return ids;
            }

            foreach (string dir in Directory.GetDirectories(userdataPath))
            {
                string name = Path.GetFileName(dir);
                if (uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id))
                {
                    ids.Add(id);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Return whatever was collected before the failure.
        }

        ids.Sort();
        return ids;
    }

    /// <summary>
    /// Finds the Steam install path from the registry
    /// (<c>HKCU\SOFTWARE\Valve\Steam</c>, value <c>SteamPath</c>, falling back
    /// to <c>InstallPath</c>). Returns <c>null</c> off-Windows or when the key
    /// or value is missing; never throws.
    /// </summary>
    public static string? FindSteamInstallPath()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
        {
            return null;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath && !string.IsNullOrWhiteSpace(steamPath))
            {
                return steamPath;
            }

            if (key?.GetValue("InstallPath") is string installPath && !string.IsNullOrWhiteSpace(installPath))
            {
                return installPath;
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>True for a 17-character all-digits token (a SteamID64 key).</summary>
    private static bool IsSteamId64Key(string token)
    {
        if (token.Length != 17)
        {
            return false;
        }

        foreach (char c in token)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Tokenises VDF text into quoted strings (quotes removed, <c>\"</c> and
    /// <c>\\</c> escapes resolved) and the bare tokens <c>{</c> / <c>}</c>.
    /// An unterminated quote simply ends tokenisation with the tokens
    /// collected so far.
    /// </summary>
    private static List<string> TokenizeVdf(string text)
    {
        var tokens = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                bool closed = false;
                while (i < text.Length)
                {
                    char ch = text[i];
                    if (ch == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                    {
                        sb.Append(text[i + 1]);
                        i += 2;
                        continue;
                    }

                    if (ch == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }

                    sb.Append(ch);
                    i++;
                }

                tokens.Add(sb.ToString());
                if (!closed)
                {
                    break;
                }

                continue;
            }

            if (c == '{' || c == '}')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }

            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}' && text[i] != '"')
            {
                i++;
            }

            tokens.Add(text[start..i]);
        }

        return tokens;
    }
}
