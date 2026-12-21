// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;

namespace RepoShelf.Core.Releases;

/// <summary>
/// A version number read from a release tag or a file version: up to four numeric parts and an optional
/// pre-release label (<c>v1.2.3-beta.2</c>). Windows apps have no common version code, so this is the comparison
/// used for "is it newer?" – together with the release identity (see <see cref="UpdateDecision"/>).
/// </summary>
public sealed partial record ReleaseVersion(int[] Parts, string? PreRelease) : IComparable<ReleaseVersion>
{
    [GeneratedRegex(@"(?<![0-9.])(\d{1,9}(?:\.\d{1,9}){0,3})(?![0-9])(?:[-+_ ]?((?:alpha|beta|rc|pre|preview|dev|nightly|a|b)[.\-]?\d{0,9})(?![a-z]))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionRegex();

    public static ReleaseVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 200)
        {
            return null;
        }
        // The first dotted number wins ("app-win64-v1.2" → 1.2); a bare number only if there is no dotted one.
        var matches = VersionRegex().Matches(text);
        var m = matches.FirstOrDefault(x => x.Groups[1].Value.Contains('.', StringComparison.Ordinal)) ?? matches.FirstOrDefault();
        if (m is null)
        {
            return null;
        }
        var parts = m.Groups[1].Value.Split('.').Select(p => int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        var pre = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value.ToLowerInvariant() : null;
        return new ReleaseVersion(parts, pre);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        for (var i = 0; i < 4; i++)
        {
            var a = i < Parts.Length ? Parts[i] : 0;
            var b = i < other.Parts.Length ? other.Parts[i] : 0;
            if (a != b)
            {
                return a.CompareTo(b);
            }
        }
        // 1.0 > 1.0-beta; between two pre-releases, natural order of the label.
        if (PreRelease is null || other.PreRelease is null)
        {
            return (PreRelease is null ? 1 : 0) - (other.PreRelease is null ? 1 : 0);
        }
        return NaturalCompare(PreRelease, other.PreRelease);
    }

    private static int NaturalCompare(string a, string b)
    {
        var ma = TrailingNumber().Match(a);
        var mb = TrailingNumber().Match(b);
        var pa = ma.Success ? a[..ma.Index] : a;
        var pb = mb.Success ? b[..mb.Index] : b;
        var c = string.CompareOrdinal(pa.TrimEnd('.', '-'), pb.TrimEnd('.', '-'));
        if (c != 0)
        {
            return c;
        }
        var na = ma.Success ? long.Parse(ma.Value, CultureInfo.InvariantCulture) : 0;
        var nb = mb.Success ? long.Parse(mb.Value, CultureInfo.InvariantCulture) : 0;
        return na.CompareTo(nb);
    }

    [GeneratedRegex(@"\d+$")]
    private static partial Regex TrailingNumber();

    public override string ToString() =>
        string.Join('.', Parts.Select(p => p.ToString(CultureInfo.InvariantCulture))) + (PreRelease is null ? string.Empty : "-" + PreRelease);

    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
}
