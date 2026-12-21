// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Tests;

public class TextSafetyTests
{
    [Theory]
    [InlineData("Notepad++", true)]
    [InlineData("Szövegszerkesztő 🎉", true)]
    [InlineData(" lead", false)]
    [InlineData("trail ", false)]
    [InlineData("a\u200Bb", false)]
    [InlineData("a\u202Eb", false)]
    [InlineData("a\u00ADb", false)]
    [InlineData("a\u2028b", false)]
    [InlineData("a\u0007b", false)]
    [InlineData("a\uE000b", false)]
    [InlineData("", false)]
    public void DisplaySafety(string text, bool safe) => Assert.Equal(safe, TextSafety.IsDisplaySafe(text));

    [Fact]
    public void LoneSurrogateIsUnsafe() =>
        // Not an InlineData: attribute strings are stored as UTF-8, which cannot hold a lone surrogate.
        Assert.False(TextSafety.IsDisplaySafe("a" + (char)0xD800 + "b"));

    [Fact]
    public void FoldingIgnoresAccentsCaseAndPunctuation()
    {
        Assert.Equal("szovegszerkeszto", TextSafety.FoldForSearch("Szövegszerkesztő"));
        Assert.Equal("notepad", TextSafety.FoldForSearch("Notepad++"));
        Assert.Equal("arvizturo tukorfurogep", TextSafety.FoldForSearch("ÁRVÍZTŰRŐ  tükörfúrógép!"));
    }

    [Fact]
    public void SanitizeDropsInvisibleCharacters() =>
        Assert.Equal("ab\ncd", TextSafety.Sanitize("a\u202Eb\r\nc\u200Bd"));
}

public class AssetFilterSyntaxTests
{
    [Theory]
    [InlineData(@"^app-[0-9.]+-release\.zip$")]
    [InlineData(@"^(?!.*debug).*\.zip$")]
    [InlineData(@"^app-(x64|arm64)\.msi$")]
    [InlineData(@"^npp\.[0-9.]+\.portable\.(?:x64|arm64)\.zip$")]
    public void Allowed(string pattern) => Assert.Null(AssetFilterSyntax.Violation(pattern));

    [Theory]
    [InlineData(@"^app-\d+\.\d+\.\d+-release\.zip$")]
    [InlineData(@"^(app-?)+release\.zip$")]
    [InlineData(@"^a{2,5}$")]
    [InlineData(@"^a*?$")]
    [InlineData(@"(?<=x)a")]
    [InlineData(@"^(?<name>a)$")]
    [InlineData(@"^\1$")]
    [InlineData(@"(?i)^a$")]
    [InlineData(@"^[a-z-[aeiou]]$")]
    [InlineData("^ä$")]
    [InlineData("")]
    public void Rejected(string pattern) => Assert.NotNull(AssetFilterSyntax.Violation(pattern));

    [Fact]
    public void UnanchoredCostsMore()
    {
        Assert.Null(AssetFilterSyntax.Violation(@"^a*b*c$"));
        Assert.NotNull(AssetFilterSyntax.Violation(@"a*b*c"));
    }
}

public class CatalogParserTests
{
    private static CatalogParseResult.Parsed Parsed(byte[] bytes) => Assert.IsType<CatalogParseResult.Parsed>(CatalogParser.Parse(bytes));

    [Fact]
    public void ParsesAFullEntry()
    {
        var catalog = Parsed(CatalogJson.Simple(5, CatalogJson.NotepadEntry)).Catalog;
        var app = Assert.Single(catalog.Apps);
        Assert.Equal(5, catalog.Serial);
        Assert.Equal("notepad-plus-plus", app.Id);
        Assert.Equal(33014811, app.RepositoryId);
        Assert.Equal(InstallType.Portable, app.InstallType);
        Assert.Equal("notepad++.exe", app.Executable);
        Assert.Equal(new CatalogSigner("NOTEPAD++", "NOTEPAD++"), Assert.Single(app.Signers));
        Assert.Equal("Gyors szerkesztő.", app.SummaryFor("hu"));
        Assert.Equal("A fast editor.", app.SummaryFor("de"));
        Assert.Equal("A fast editor.", app.SummaryFor("en-US"));
    }

    [Fact]
    public void RejectsWrongPlatformAndVersion()
    {
        var android = Encoding.UTF8.GetBytes("""{"schemaVersion":1,"catalogSerial":1,"generatedAt":"2026-12-01T00:00:00Z","expiresAt":"2027-01-01T00:00:00Z","apps":[]}""");
        Assert.Equal(CatalogInvalidReason.WrongPlatform, Assert.IsType<CatalogParseResult.Invalid>(CatalogParser.Parse(android)).Reason);
        var v2 = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(CatalogJson.Simple()).Replace("\"schemaVersion\":1", "\"schemaVersion\":2", StringComparison.Ordinal));
        Assert.Equal(CatalogInvalidReason.UnsupportedSchemaVersion, Assert.IsType<CatalogParseResult.Invalid>(CatalogParser.Parse(v2)).Reason);
    }

    [Theory]
    [InlineData("2026-12-01T00:00:00Z", "2026-12-01T00:00:00Z")]
    [InlineData("2026-12-01T00:00:00Z", "2028-12-01T00:00:00Z")]
    [InlineData("2026-12-01 00:00:00", "2027-01-01T00:00:00Z")]
    public void RejectsBadTimes(string generated, string expires) =>
        Assert.IsType<CatalogParseResult.Invalid>(CatalogParser.Parse(CatalogJson.Catalog(1, generated, expires, CatalogJson.Entry("aa"))));

    [Fact]
    public void RejectsEmptyCatalog() =>
        Assert.Equal(CatalogInvalidReason.Empty, Assert.IsType<CatalogParseResult.Invalid>(CatalogParser.Parse(CatalogJson.Catalog(1, "2026-12-01T00:00:00Z", "2027-01-01T00:00:00Z"))).Reason);

    [Theory]
    [InlineData("con")]
    [InlineData("nul.app")]
    [InlineData("ab.")]
    [InlineData("A-upper")]
    [InlineData("x")]
    public void InvalidIdsAreSkipped(string id)
    {
        var entries = Enumerable.Range(0, 9).Select(i => CatalogJson.Entry($"ok{i}", $"o/r{i}")).Append(CatalogJson.Entry(id, "o/bad")).ToArray();
        var parsed = Parsed(CatalogJson.Simple(1, entries));
        Assert.Equal(9, parsed.Catalog.Apps.Count);
        Assert.Single(parsed.Rejected);
    }

    [Theory]
    [InlineData(""","executable":"../evil.exe" """)]
    [InlineData(""","executable":"app.bat" """)]
    [InlineData(""","executable":"a:b.exe" """)]
    [InlineData(""","installType":"msi","executable":"a.exe" """)]
    [InlineData(""","installType":"zip" """)]
    [InlineData(""","signers":[] """)]
    [InlineData(""","signers":[{"cn":"A"},{"cn":"A"}] """)]
    [InlineData(""","signingCertSha256":["ABC"] """)]
    [InlineData(""","summary":{"english":"x"} """)]
    [InlineData(""","summary":{"en":"\u202Ex"} """)]
    [InlineData(""","keywords":["a","A"] """)]
    [InlineData(""","assetFilter":"(a+)+" """)]
    [InlineData(""","source":{"provider":"github","repository":"o/r2"} """)]
    public void InvalidFieldsRejectTheEntry(string extra)
    {
        var entries = Enumerable.Range(0, 9).Select(i => CatalogJson.Entry($"ok{i}", $"o/r{i}")).Append(CatalogJson.Entry("bad", "o/bad", extra.TrimEnd())).ToArray();
        var parsed = Parsed(CatalogJson.Simple(1, entries));
        Assert.DoesNotContain(parsed.Catalog.Apps, a => a.Id == "bad");
    }

    [Fact]
    public void TooManyInvalidEntriesRejectTheCatalog()
    {
        var entries = Enumerable.Range(0, 4).Select(i => CatalogJson.Entry($"ok{i}", $"o/r{i}")).Append(CatalogJson.Entry("con", "o/x")).Append(CatalogJson.Entry("nul", "o/y")).ToArray();
        Assert.Equal(CatalogInvalidReason.TooManyInvalidEntries, Assert.IsType<CatalogParseResult.Invalid>(CatalogParser.Parse(CatalogJson.Simple(1, entries))).Reason);
    }

    [Fact]
    public void UnknownProviderIsSkippedNotCounted()
    {
        var gitlab = """{"id":"gl","name":"GL","source":{"provider":"gitlab","repository":"o/gl"},"category":"other"}""";
        var parsed = Parsed(CatalogJson.Simple(1, CatalogJson.Entry("aa"), gitlab));
        Assert.Single(parsed.Catalog.Apps);
        Assert.Empty(parsed.Rejected);
    }

    [Fact]
    public void DuplicateIdsAndRepositoriesAreRejected()
    {
        var entries = Enumerable.Range(0, 8).Select(i => CatalogJson.Entry($"ok{i}", $"o/r{i}"))
            .Append(CatalogJson.Entry("ok1", "o/other")).Append(CatalogJson.Entry("dup", "O/R2")).ToArray();
        var parsed = Parsed(CatalogJson.Simple(1, entries));
        Assert.Equal(8, parsed.Catalog.Apps.Count);
        Assert.Equal(2, parsed.Rejected.Count);
    }

    [Fact]
    public void BadIconDigestOnlyDropsTheIcon()
    {
        var parsed = Parsed(CatalogJson.Simple(1, CatalogJson.Entry("aa", "o/r", ""","iconSha256":"ZZ" """.TrimEnd())));
        Assert.Null(Assert.Single(parsed.Catalog.Apps).IconSha256);
    }

    [Fact]
    public void UnknownCategoryBecomesOther() =>
        Assert.Equal("other", Assert.Single(Parsed(CatalogJson.Simple(1, """{"id":"aa","name":"A","source":{"provider":"github","repository":"o/r"},"category":"future"}""")).Catalog.Apps).Category);

    [Theory]
    [InlineData("owner/name", true)]
    [InlineData("a-b/c.d_e", true)]
    [InlineData("-a/b", false)]
    [InlineData("a--b/c", false)]
    [InlineData("a/..", false)]
    [InlineData("a/b/c", false)]
    [InlineData("https://github.com/a/b", false)]
    public void RepositoryNames(string repo, bool valid) => Assert.Equal(valid, CatalogParser.SplitRepository(repo).Owner is not null);
}

public class SignatureAndStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ValidSignatureIsAccepted()
    {
        using var key = new TestKey();
        var data = CatalogJson.Simple();
        Assert.Equal("test-key", DetachedSignature.Verify(data, key.SignatureFile(data), [key.Trusted]));
    }

    [Fact]
    public void ModifiedDataOrUnknownKeyOrAlgorithmIsRejected()
    {
        using var key = new TestKey();
        using var other = new TestKey("other");
        var data = CatalogJson.Simple();
        var sig = key.SignatureFile(data);
        var modified = (byte[])data.Clone();
        modified[^3] ^= 1;
        Assert.Null(DetachedSignature.Verify(modified, sig, [key.Trusted]));
        Assert.Null(DetachedSignature.Verify(data, sig, [other.Trusted]));
        Assert.Null(DetachedSignature.Verify(data, key.SignatureFile(data, algorithm: "rsa"), [key.Trusted]));
        Assert.Null(DetachedSignature.Verify(data, "garbage"u8.ToArray(), [key.Trusted]));
    }

    [Fact]
    public void StoreKeepsSerialMonotonicAndRejectsExpiredAndFutureCatalogs()
    {
        using var dir = new TempDir();
        using var key = new TestKey();
        byte[] Sign(byte[] d) => key.SignatureFile(d);
        var v1 = CatalogJson.Simple(1);
        var store = new CatalogStore(dir.Path, [key.Trusted], () => Now, v1, Sign(v1));
        store.Load();
        Assert.True(store.CurrentIsBundled);
        Assert.Equal(1, store.Current!.Serial);

        var v3 = CatalogJson.Simple(3, CatalogJson.Entry("bb"));
        Assert.Equal(CatalogRefreshOutcome.Updated, store.Accept(v3, Sign(v3)).Outcome);
        var v2 = CatalogJson.Simple(2, CatalogJson.Entry("cc"));
        Assert.Equal(CatalogRefreshOutcome.Rollback, store.Accept(v2, Sign(v2)).Outcome);
        var v3b = CatalogJson.Simple(3, CatalogJson.Entry("dd"));
        Assert.Equal(CatalogRefreshOutcome.Rollback, store.Accept(v3b, Sign(v3b)).Outcome);
        Assert.Equal(CatalogRefreshOutcome.AlreadyCurrent, store.Accept(v3, Sign(v3)).Outcome);
        var expired = CatalogJson.Catalog(4, "2026-01-01T00:00:00Z", "2026-03-01T00:00:00Z", CatalogJson.Entry("ee"));
        Assert.Equal(CatalogRefreshOutcome.Expired, store.Accept(expired, Sign(expired)).Outcome);
        var future = CatalogJson.Catalog(4, "2026-12-25T00:00:00Z", "2027-03-01T00:00:00Z", CatalogJson.Entry("ee"));
        Assert.Equal(CatalogRefreshOutcome.FromTheFuture, store.Accept(future, Sign(future)).Outcome);
        Assert.Equal(CatalogRefreshOutcome.BadSignature, store.Accept(v3, Sign(v2)).Outcome);

        // After a restart the stored catalog (serial 3) wins over the built-in one (serial 1).
        var again = new CatalogStore(dir.Path, [key.Trusted], () => Now, v1, Sign(v1));
        again.Load();
        Assert.False(again.CurrentIsBundled);
        Assert.Equal(3, again.Current!.Serial);
    }

    [Fact]
    public void StoredCatalogSignedByAnUntrustedKeyIsDropped()
    {
        using var dir = new TempDir();
        using var oldKey = new TestKey("old");
        using var newKey = new TestKey("new");
        var v1 = CatalogJson.Simple(1);
        var v5 = CatalogJson.Simple(5, CatalogJson.Entry("bb"));
        var store = new CatalogStore(dir.Path, [oldKey.Trusted], () => Now, v1, oldKey.SignatureFile(v1));
        store.Load();
        Assert.Equal(CatalogRefreshOutcome.Updated, store.Accept(v5, oldKey.SignatureFile(v5)).Outcome);
        var v2 = CatalogJson.Simple(2);
        var afterRotation = new CatalogStore(dir.Path, [newKey.Trusted], () => Now, v2, newKey.SignatureFile(v2));
        afterRotation.Load();
        Assert.True(afterRotation.CurrentIsBundled);
        Assert.Equal(2, afterRotation.Current!.Serial);
    }

    [Fact]
    public void BuiltInCatalogIsSignedByTheBuiltInKeyAndFullyValid()
    {
        var bytes = EmbeddedResources.ReadBytes("catalog/catalog.json");
        var sig = EmbeddedResources.ReadBytes("catalog/catalog.json.sig");
        Assert.NotNull(bytes);
        Assert.NotNull(sig);
        Assert.Equal("catalog-win-2026a", DetachedSignature.Verify(bytes!, sig!, BuiltInKeys.CatalogKeys));
        var parsed = Assert.IsType<CatalogParseResult.Parsed>(CatalogParser.Parse(bytes!));
        Assert.Empty(parsed.Rejected);
        foreach (var app in parsed.Catalog.Apps.Where(a => a.IconSha256 is not null))
        {
            var icon = EmbeddedResources.ReadBytes($"catalog/icons/{app.Id}.png");
            Assert.Equal(app.IconSha256, Hashing.Sha256Hex(icon!));
        }
        // When the catalog repository is checked out next to the app, the copy must be byte-identical.
        var dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "catalog", "dist", "v1", "catalog.json"));
        if (File.Exists(dist))
        {
            Assert.Equal(File.ReadAllBytes(dist), bytes);
        }
    }

    [Fact]
    public void ReleaseKeyIsBuiltIn() => Assert.Equal("release-win-2026a", Assert.Single(BuiltInKeys.ReleaseKeys).KeyId);
}
