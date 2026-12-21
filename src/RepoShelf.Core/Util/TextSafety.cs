// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace RepoShelf.Core.Util;

/// <summary>Text rules shared by the catalog parser and the user interface.</summary>
public static class TextSafety
{
    /// <summary>
    /// True if the text has no control, invisible or bidirectional-override characters and no leading or trailing
    /// white space (docs/SCHEMA.md, "Safe text"). Such characters could make two names look the same or reorder text.
    /// </summary>
    public static bool IsDisplaySafe(string text)
    {
        if (text.Length == 0 || char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]))
        {
            return false;
        }
        // Per code point (Unicode categories Cc, Cf, Cs, Co, Cn, Zl, Zp), like the Android client and the validator.
        foreach (var rune in EnumerateRunesStrict(text))
        {
            if (rune is null)
            {
                return false;
            }
            var category = Rune.GetUnicodeCategory(rune.Value);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The code points of the text; <c>null</c> for an unpaired surrogate.</summary>
    private static IEnumerable<Rune?> EnumerateRunesStrict(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                yield return null;
                yield break;
            }
            yield return rune;
            i += consumed;
        }
    }

    internal static bool IsForbidden(char c) =>
        c <= 0x1F
        || (c >= 0x7F && c <= 0x9F)
        || (c >= 0x200B && c <= 0x200F)
        || (c >= 0x2060 && c <= 0x2064)
        || c == 0xFEFF
        || c == 0x00AD
        || (c >= 0x202A && c <= 0x202E)
        || (c >= 0x2066 && c <= 0x2069)
        || c == 0x2028
        || c == 0x2029;

    /// <summary>
    /// Removes characters that must never reach the screen from text that comes from the network (repository
    /// descriptions, release notes): control characters except line breaks and tabs, invisible and bidirectional
    /// controls.
    /// </summary>
    public static string Sanitize(string? text, int maxLength = 20_000)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var c in text)
        {
            if (sb.Length >= maxLength)
            {
                break;
            }
            if (c == '\n' || c == '\t')
            {
                sb.Append(c);
            }
            else if (c == '\r')
            {
                continue;
            }
            else if (!IsForbidden(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Folds text for searching: lower case, accents removed (á → a, ő → o), any run of non-letters and non-digits
    /// becomes one space.
    /// </summary>
    public static string FoldForSearch(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ')
        {
            sb.Length--;
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
