// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using RepoShelf.Core.Apps;
using RepoShelf.Core.Catalog;
using RepoShelf.Core.GitHub;
using RepoShelf.Core.Releases;

namespace RepoShelf.Core.Tests;

public class ReleaseVersionTests
{
    [Theory]
    [InlineData("v8.9.9.1", "8.9.9.1")]
    [InlineData("v0.3.1", "0.3.1")]
    [InlineData("release-2.0", "2.0")]
    [InlineData("app-win64-v1.2", "1.2")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.2")]
    [InlineData("v2.1rc1", "2.1-rc1")]
    [InlineData("2024", "2024")]
    public void Parses(string text, string expected) => Assert.Equal(expected, ReleaseVersion.TryParse(text)!.ToString());

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    [InlineData(null)]
    public void UnreadableIsNull(string? text) => Assert.Null(ReleaseVersion.TryParse(text));

    [Theory]
    [InlineData("1.10", "1.9")]
    [InlineData("8.9.9.1", "8.9.9")]
    [InlineData("1.0", "1.0-beta")]
    [InlineData("1.0-rc2", "1.0-rc1")]
    [InlineData("1.0-rc1", "1.0-beta3")]
    [InlineData("1.0-beta10", "1.0-beta9")]
    public void Ordering(string newer, string older) =>
        Assert.True(ReleaseVersion.TryParse(newer)!.CompareTo(ReleaseVersion.TryParse(older)) > 0);

    [Fact]
    public void TrailingZerosAreEqual() => Assert.Equal(0, ReleaseVersion.TryParse("1.2")!.CompareTo(ReleaseVersion.TryParse("1.2.0.0")));
}

public class AssetSelectionTests
{
    private static GitHubAsset A(string name, long size = 1000) => new(name.GetHashCode(StringComparison.Ordinal), name, size, null, new Uri("https://github.com/o/r/releases/download/v1/" + name), null, null);

    private static GitHubRelease R(params string[] names) => new(1, "v8.9.9.1", null, null, false, false, DateTimeOffset.UtcNow, "", names.Select(n => A(n)).ToList());

    private static readonly string[] Npp =
    [
        "npp.8.9.9.1.checksums.sha256", "npp.8.9.9.1.checksums.sha256.sig", "npp.8.9.9.1.Installer.arm64.exe", "npp.8.9.9.1.Installer.exe",
        "npp.8.9.9.1.Installer.x64.exe", "npp.8.9.9.1.Installer.x64.exe.sig", "npp.8.9.9.1.Installer.x64.msi", "npp.8.9.9.1.portable.7z",
        "npp.8.9.9.1.portable.arm64.zip", "npp.8.9.9.1.portable.x64.7z", "npp.8.9.9.1.portable.x64.zip", "npp.8.9.9.1.portable.zip",
    ];

    [Fact]
    public void ClassifiesNotepadPlusPlusFiles()
    {
        var c = Npp.Select(n => AssetClassifier.Classify(A(n))).ToList();
        Assert.Null(c[0]);
        Assert.Null(c[1]);
        Assert.Equal((InstallType.Exe, CpuArch.Arm64), (c[2]!.Type, c[2]!.Arch));
        Assert.Equal((InstallType.Exe, CpuArch.Neutral), (c[3]!.Type, c[3]!.Arch));
        Assert.Equal((InstallType.Msi, CpuArch.X64), (c[6]!.Type, c[6]!.Arch));
        Assert.Null(c[7]);
        Assert.Equal((InstallType.Portable, CpuArch.X64), (c[10]!.Type, c[10]!.Arch));
    }

    [Fact]
    public void WithoutCatalogRulesPrefersNativeArchitectureThenFewestPrompts()
    {
        Assert.Equal("npp.8.9.9.1.portable.x64.zip", AssetSelector.Best(R(Npp), null, CpuArch.X64)!.Asset.Name);
        Assert.Equal("npp.8.9.9.1.portable.arm64.zip", AssetSelector.Best(R(Npp), null, CpuArch.Arm64)!.Asset.Name);
    }

    [Fact]
    public void CatalogFilterAndTypeAreApplied()
    {
        var entry = Assert.IsType<CatalogParseResult.Parsed>(CatalogParser.Parse(CatalogJson.Simple(1, CatalogJson.NotepadEntry))).Catalog.Apps[0];
        var candidates = AssetSelector.Candidates(R(Npp), entry, CpuArch.X64);
        Assert.Equal(["npp.8.9.9.1.portable.x64.zip"], candidates.Select(c => c.Asset.Name));
        // On ARM64 both match the filter; the native one comes first, x64 (emulated) second.
        Assert.Equal(["npp.8.9.9.1.portable.arm64.zip", "npp.8.9.9.1.portable.x64.zip"], AssetSelector.Candidates(R(Npp), entry, CpuArch.Arm64).Select(c => c.Asset.Name));
    }

    [Theory]
    [InlineData("app-linux-x64.zip")]
    [InlineData("app-macos.zip")]
    [InlineData("app.AppImage")]
    [InlineData("app.apk")]
    [InlineData("app-src.zip")]
    [InlineData("app.tar.gz")]
    [InlineData("SHA256SUMS")]
    [InlineData("app-darwin-arm64.zip")]
    public void OtherPlatformsAndNonInstallablesAreIgnored(string name) => Assert.Null(AssetClassifier.Classify(A(name)));

    [Fact]
    public void ArmOnlyReleaseIsNotOfferedOnX64() => Assert.Null(AssetSelector.Best(R("app-arm64.zip"), null, CpuArch.X64));

    [Fact]
    public void PickerSkipsDraftsPrereleasesAndReleasesWithoutWindowsFiles()
    {
        var now = DateTimeOffset.UtcNow;
        GitHubRelease Rel(long id, bool pre, int daysAgo, params string[] n) => new(id, $"v{id}.0", null, null, false, pre, now.AddDays(-daysAgo), "", n.Select(x => A(x)).ToList());
        var list = new[]
        {
            Rel(4, true, 1, "app-4.zip"),
            Rel(3, false, 2, "app-3.dmg"),
            Rel(2, false, 3, "app-2.zip"),
            Rel(1, false, 9, "app-1.zip"),
        };
        Assert.Equal(2, ReleasePicker.Latest(list, null, false, TimeSpan.Zero, now, CpuArch.X64)!.Value.Release.Id);
        Assert.Equal(4, ReleasePicker.Latest(list, null, true, TimeSpan.Zero, now, CpuArch.X64)!.Value.Release.Id);
        Assert.Equal(1, ReleasePicker.Latest(list, null, false, TimeSpan.FromDays(5), now, CpuArch.X64)!.Value.Release.Id);
    }
}

public class ChecksumFileTests
{
    private const string Sha = "cbcefa34677e10fe6dd19802f7d6b3b9860cd6de62afeaae7680e09c51b47779";

    [Theory]
    [InlineData(Sha + "  npp.portable.x64.zip\n", true)]
    [InlineData(Sha + " *npp.portable.x64.zip\r\n", true)]
    [InlineData("SHA256 (npp.portable.x64.zip) = " + Sha + "\n", true)]
    [InlineData(Sha + "  dist/npp.portable.x64.zip\n", true)]
    [InlineData(Sha + "  other.zip\n", false)]
    public void FindsTheListedFile(string content, bool found) =>
        Assert.Equal(found ? Sha : null, ChecksumFiles.Find(Encoding.UTF8.GetBytes(content), "npp.portable.x64.zip", false));

    [Fact]
    public void BareDigestOnlyInFileSpecificChecksum()
    {
        var bytes = Encoding.UTF8.GetBytes(Sha.ToUpperInvariant() + "\n");
        Assert.Equal(Sha, ChecksumFiles.Find(bytes, "x.zip", true));
        Assert.Null(ChecksumFiles.Find(bytes, "x.zip", false));
    }
}

public class UpdateDecisionTests
{
    private static InstalledInfo Installed(string tag, long id = 1) => new() { Tag = tag, ReleaseId = id, Version = tag, ReleasePublishedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };

    private static LatestRelease Latest(string tag, long id, int month = 2) => new(id, tag, null, new DateTimeOffset(2026, month, 1, 0, 0, 0, TimeSpan.Zero), "a.zip", 1, false);

    [Fact]
    public void NewerVersionIsAnUpdate() => Assert.True(UpdateDecision.IsUpdate(Installed("v1.0"), Latest("v1.1", 2)));

    [Fact]
    public void SameReleaseIsNot() => Assert.False(UpdateDecision.IsUpdate(Installed("v1.0"), Latest("v1.0", 1)));

    [Fact]
    public void OlderVersionIsNeverAnUpdate() => Assert.False(UpdateDecision.IsUpdate(Installed("v2.0"), Latest("v1.9", 2)));

    [Fact]
    public void UnreadableVersionsFallBackToDate()
    {
        Assert.True(UpdateDecision.IsUpdate(Installed("nightly"), Latest("nightly-x", 2, month: 3)));
        Assert.False(UpdateDecision.IsUpdate(new InstalledInfo { Tag = "nightly", ReleaseId = 1, Version = "nightly", ReleasePublishedAt = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero) }, Latest("nightly-x", 2, month: 3)));
    }

    [Fact]
    public void Downgrade()
    {
        Assert.True(UpdateDecision.IsDowngrade(Installed("v2.0"), "v1.0"));
        Assert.False(UpdateDecision.IsDowngrade(Installed("v1.0"), "v2.0"));
        Assert.False(UpdateDecision.IsDowngrade(null, "v1.0"));
    }
}
