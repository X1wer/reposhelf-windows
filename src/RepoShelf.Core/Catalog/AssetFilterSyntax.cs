// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace RepoShelf.Core.Catalog;

/// <summary>
/// The allowed regular-expression subset of the catalog's <c>assetFilter</c> field (docs/SCHEMA.md in the catalog
/// repository). The filter runs against file names chosen by the repository owner; in a backtracking engine a harmless
/// looking pattern and a crafted file name could take exponential time (ReDoS). Only patterns with a predictably
/// bounded number of paths are accepted, and matching additionally runs with a timeout.
/// The same rule is applied by the catalog validator (<c>tools/build_catalog.py</c>) and by the Android client.
/// </summary>
public static class AssetFilterSyntax
{
    public const int MaxLength = 200;
    private const int MaxCost = 22;
    private const string ClassEscapes = "dws";
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>The reason the pattern is not allowed, or <c>null</c> if it is allowed.</summary>
    public static string? Violation(string pattern)
    {
        if (pattern.Length == 0 || pattern.Length > MaxLength)
        {
            return $"length must be 1–{MaxLength} characters";
        }
        if (pattern.Any(c => c < ' ' || c > '~'))
        {
            return "only printable ASCII characters are allowed";
        }
        var n = pattern.Length;
        int i = 0, depth = 0, stars = 0, choices = 0;
        var topLevelAlternation = false;
        var quantifiable = false;
        char? At(int index) => index < n ? pattern[index] : null;
        while (i < n)
        {
            var c = pattern[i];
            switch (c)
            {
                case '\\':
                {
                    var v = EscapeViolation(At(i + 1));
                    if (v is not null)
                    {
                        return v;
                    }
                    i += 2;
                    quantifiable = true;
                    break;
                }
                case '[':
                {
                    var j = i + 1;
                    if (j < n && pattern[j] == '^')
                    {
                        j++;
                    }
                    if (j < n && pattern[j] == ']')
                    {
                        j++;
                    }
                    while (j < n && pattern[j] != ']')
                    {
                        switch (pattern[j])
                        {
                            case '\\':
                                var v = EscapeViolation(At(j + 1));
                                if (v is not null)
                                {
                                    return v;
                                }
                                j += 2;
                                break;
                            case '[':
                                return "nested character classes are not allowed";
                            case '&':
                                if (At(j + 1) == '&')
                                {
                                    return "character class intersection is not allowed";
                                }
                                j++;
                                break;
                            case '-':
                                // .NET class subtraction: [a-z-[aeiou]].
                                if (At(j + 1) == '[')
                                {
                                    return "nested character classes are not allowed";
                                }
                                j++;
                                break;
                            default:
                                j++;
                                break;
                        }
                    }
                    if (j >= n)
                    {
                        return "unterminated character class";
                    }
                    i = j + 1;
                    quantifiable = true;
                    break;
                }
                case '(':
                    if (At(i + 1) == '?')
                    {
                        var kind = At(i + 2);
                        if (kind is not (':' or '=' or '!'))
                        {
                            return "only (?:…), (?=…) and (?!…) groups are allowed";
                        }
                        i += 3;
                    }
                    else
                    {
                        i++;
                    }
                    depth++;
                    quantifiable = false;
                    break;
                case ')':
                    if (--depth < 0)
                    {
                        return "unbalanced parenthesis";
                    }
                    i++;
                    quantifiable = false;
                    break;
                case '|':
                    choices++;
                    if (depth == 0)
                    {
                        topLevelAlternation = true;
                    }
                    i++;
                    quantifiable = false;
                    break;
                case '*' or '+' or '?':
                {
                    if (!quantifiable)
                    {
                        return "repetition is only allowed on a single character or character class";
                    }
                    if (c == '?')
                    {
                        choices++;
                    }
                    else
                    {
                        stars++;
                    }
                    var next = At(i + 1);
                    if (next is '?' or '+' or '*' or '{')
                    {
                        return "lazy, possessive or stacked repetition is not allowed";
                    }
                    i++;
                    quantifiable = false;
                    break;
                }
                case '{' or '}':
                    return "counted repetition is not allowed";
                case '^' or '$':
                    i++;
                    quantifiable = false;
                    break;
                default:
                    i++;
                    quantifiable = true;
                    break;
            }
        }
        if (depth != 0)
        {
            return "unterminated group";
        }
        var anchored = pattern.StartsWith('^') && !topLevelAlternation;
        var cost = (8 * stars) + choices + (anchored ? 0 : 8);
        return cost > MaxCost ? "too many repetitions or alternatives: the running time cannot be bounded" : null;
    }

    private static string? EscapeViolation(char? next)
    {
        if (next is null)
        {
            return "truncated escape";
        }
        if (char.IsAsciiLetterOrDigit(next.Value) && !ClassEscapes.Contains(next.Value))
        {
            return $"unsupported escape: \\{next}";
        }
        return null;
    }

    /// <summary>The compiled pattern (whole-name match, with a timeout), or <c>null</c> if it is not allowed.</summary>
    public static Regex? CompileOrNull(string pattern)
    {
        if (Violation(pattern) is not null)
        {
            return null;
        }
        try
        {
            return new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>True if the file name matches; a timeout counts as no match.</summary>
    public static bool Matches(Regex filter, string fileName)
    {
        if (fileName.Length > 255)
        {
            return false;
        }
        try
        {
            return filter.IsMatch(fileName);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
