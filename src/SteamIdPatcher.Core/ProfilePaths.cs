using System.Globalization;
using System.Text;

namespace SteamIdPatcher.Core;

/// <summary>
/// Expands the path templates used in profile <c>saveLocations</c> (and any
/// other template string) into concrete paths (SPEC sections 7 and Phase 9).
/// </summary>
/// <remarks>
/// <para>
/// Expansion happens in two steps: environment variables are expanded first
/// via <see cref="Environment.ExpandEnvironmentVariables(string)"/> (so
/// templates such as <c>%APPDATA%/DarkSoulsII/...</c> work), then the
/// <c>{...}</c> tokens below are replaced (case-insensitively):
/// </para>
/// <list type="bullet">
/// <item><c>{steam}</c> — the Steam install path (<paramref name="steamInstallPath"/>).</item>
/// <item><c>{source_steamid64}</c> / <c>{target_steamid64}</c> — SteamID64 decimal.</item>
/// <item><c>{source_accountid}</c> / <c>{target_accountid}</c> — account ID decimal.</item>
/// <item><c>{source_steamid64_hex}</c> / <c>{target_steamid64_hex}</c> — 16-character lowercase hex of the SteamID64.</item>
/// </list>
/// <para>
/// The bare tokens <c>{steamid64}</c>, <c>{accountid}</c> and
/// <c>{steamid64_hex}</c> mean the <b>source</b> (existing) identity. That is
/// the right meaning for discovering where a save currently lives; use the
/// explicit <c>{target_...}</c> tokens for destination paths.
/// </para>
/// <para>
/// Unknown tokens fail loud: an unrecognised <c>{...}</c> token throws
/// <see cref="InvalidOperationException"/> naming the token instead of being
/// silently left in the path. Likewise, a <c>{steam}</c> token with no Steam
/// install path available throws <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public static class ProfilePaths
{
    /// <summary>
    /// Expands environment variables in <paramref name="template"/> and then
    /// replaces all <c>{...}</c> identity/Steam tokens (see class remarks).
    /// Substitution is purely textual (no path normalisation or combining),
    /// so a trailing separator on <paramref name="steamInstallPath"/> is
    /// preserved exactly as given.
    /// </summary>
    /// <param name="template">The path template, e.g. <c>{steam}/userdata/{accountid}/883710/remote/</c>.</param>
    /// <param name="source">The existing (source) Steam identity.</param>
    /// <param name="target">The destination (target) Steam identity.</param>
    /// <param name="steamInstallPath">
    /// Steam install directory for the <c>{steam}</c> token; may be
    /// <c>null</c>/empty only when the template does not use that token.
    /// </param>
    /// <returns>The expanded path.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="template"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="template"/> is empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">
    /// The template uses <c>{steam}</c> but no Steam install path was given,
    /// an unknown <c>{...}</c> token is present, or a <c>{</c> is never closed.
    /// </exception>
    public static string Expand(string template, SteamId source, SteamId target, string? steamInstallPath)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (string.IsNullOrWhiteSpace(template))
        {
            throw new ArgumentException("Path template must not be empty.", nameof(template));
        }

        string expanded = Environment.ExpandEnvironmentVariables(template);

        var result = new StringBuilder(expanded.Length);
        int i = 0;
        while (i < expanded.Length)
        {
            int open = expanded.IndexOf('{', i);
            if (open < 0)
            {
                result.Append(expanded, i, expanded.Length - i);
                break;
            }

            result.Append(expanded, i, open - i);

            int close = expanded.IndexOf('}', open + 1);
            if (close < 0)
            {
                throw new InvalidOperationException(
                    $"Malformed token in path template '{expanded}': '{{' at position {open} is never closed. " +
                    "Available tokens: {steam}, {steamid64}, {accountid}, {steamid64_hex}, " +
                    "{source_steamid64}, {source_accountid}, {source_steamid64_hex}, " +
                    "{target_steamid64}, {target_accountid}, {target_steamid64_hex}.");
            }

            string token = expanded[(open + 1)..close];
            result.Append(ResolveToken(token, expanded, source, target, steamInstallPath));
            i = close + 1;
        }

        return result.ToString();
    }

    private static string ResolveToken(string token, string expandedTemplate, SteamId source, SteamId target, string? steamInstallPath)
    {
        string key = token.Trim();

        if (Is(key, "steam"))
        {
            if (string.IsNullOrWhiteSpace(steamInstallPath))
            {
                throw new InvalidOperationException(
                    $"Path template '{expandedTemplate}' uses the {{steam}} token, but no Steam install path was provided " +
                    "(steamInstallPath is null or empty). Pass the local Steam install path, or use a template without {steam}.");
            }

            return steamInstallPath;
        }

        if (Is(key, "source_steamid64") || Is(key, "steamid64"))
        {
            return source.Value64.ToString(CultureInfo.InvariantCulture);
        }

        if (Is(key, "target_steamid64"))
        {
            return target.Value64.ToString(CultureInfo.InvariantCulture);
        }

        if (Is(key, "source_accountid") || Is(key, "accountid"))
        {
            return source.AccountId.ToString(CultureInfo.InvariantCulture);
        }

        if (Is(key, "target_accountid"))
        {
            return target.AccountId.ToString(CultureInfo.InvariantCulture);
        }

        if (Is(key, "source_steamid64_hex") || Is(key, "steamid64_hex"))
        {
            return source.Value64.ToString("x16", CultureInfo.InvariantCulture);
        }

        if (Is(key, "target_steamid64_hex"))
        {
            return target.Value64.ToString("x16", CultureInfo.InvariantCulture);
        }

        throw new InvalidOperationException(
            $"Unknown token '{{{token}}}' in path template '{expandedTemplate}'. " +
            "Available tokens: {steam}, {steamid64}, {accountid}, {steamid64_hex}, " +
            "{source_steamid64}, {source_accountid}, {source_steamid64_hex}, " +
            "{target_steamid64}, {target_accountid}, {target_steamid64_hex}.");
    }

    private static bool Is(string token, string name) =>
        string.Equals(token, name, StringComparison.OrdinalIgnoreCase);
}
