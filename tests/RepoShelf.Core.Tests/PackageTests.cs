// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text;
using RepoShelf.Core.Install;
using RepoShelf.Core.Util;

namespace RepoShelf.Core.Tests;

public class PortablePackageTests
{
    [Theory]
    [InlineData("app/app.exe", "app/app.exe")]
    [InlineData(@"App\bin\tool.exe", "App/bin/tool.exe")]
    [InlineData("dir/", "dir/")]
    [InlineData("../evil.exe", null)]
    [InlineData("a/../../evil.exe", null)]
    [InlineData("/abs.exe", null)]
    [InlineData(@"C:\Windows\evil.exe", null)]
    [InlineData("file.txt:stream", null)]
    [InlineData("CON", null)]
    [InlineData("dir/nul.txt", null)]
    [InlineData("trailing.", null)]
    [InlineData("a/ b", null)]
    [InlineData("a|b", null)]
    public void EntryNames(string name, string? expected) => Assert.Equal(expected, PortablePackage.NormalizeEntryName(name));

    [Fact]
    public void BackslashArchiveWithTopFolderIsStripped()
    {
        using var dir = new TempDir();
        var zip = Path.Combine(dir.Path, "a.zip");
        File.WriteAllBytes(zip, Zips.Make((@"YTDLPStudio\YTDLPStudio.exe", "exe"), (@"YTDLPStudio\bin\yt-dlp.exe", "x"), (@"YTDLPStudio\README.md", "r")));
        var layout = PortablePackage.InspectZip(zip, "YTDLPStudio.exe", "YTDLP Studio", "YTDLP-Studio");
        Assert.Equal("YTDLPStudio/", layout.StripPrefix);
        Assert.Equal("YTDLPStudio.exe", layout.MainExecutable);
        var manifest = PortablePackage.Extract(zip, layout, Path.Combine(dir.Path, "stage"), null, CancellationToken.None);
        Assert.Equal(3, manifest.Count);
        Assert.True(File.Exists(Path.Combine(dir.Path, "stage", "bin", "yt-dlp.exe")));
        Assert.Equal(Hashing.Sha256Hex("exe"u8), manifest["YTDLPStudio.exe"]);
    }

    [Fact]
    public void ZipSlipIsRejectedBeforeAnythingIsWritten()
    {
        using var dir = new TempDir();
        var zip = Path.Combine(dir.Path, "a.zip");
        File.WriteAllBytes(zip, Zips.Make(("app.exe", "x"), ("../../evil.exe", "evil")));
        Assert.Throws<PackageException>(() => PortablePackage.InspectZip(zip, null, "app", "app"));
    }

    [Fact]
    public void DuplicateNamesDifferingInCaseAreRejected()
    {
        using var dir = new TempDir();
        var zip = Path.Combine(dir.Path, "a.zip");
        File.WriteAllBytes(zip, Zips.Make(("app.exe", "x"), ("App.EXE", "y")));
        Assert.Throws<PackageException>(() => PortablePackage.InspectZip(zip, null, "app", "app"));
    }

    [Fact]
    public void NotAZip()
    {
        using var dir = new TempDir();
        var zip = Path.Combine(dir.Path, "a.zip");
        File.WriteAllText(zip, "not a zip");
        Assert.Throws<PackageException>(() => PortablePackage.InspectZip(zip, null, "app", "app"));
    }

    [Theory]
    [InlineData(new[] { "notepad++.exe", "updater/GUP.exe" }, "Notepad++", "notepad-plus-plus", "notepad++.exe")]
    [InlineData(new[] { "unins000.exe", "Tool.exe" }, "Something", "something", "Tool.exe")]
    [InlineData(new[] { "a.exe", "b.exe" }, "B", "repo", "b.exe")]
    [InlineData(new[] { "bin/app.exe", "readme.txt" }, "X", "y", "bin/app.exe")]
    public void MainExecutableDetection(string[] files, string app, string repo, string expected) =>
        Assert.Equal(expected, PortablePackage.FindMainExecutable(files, null, app, repo));

    [Fact]
    public void AmbiguousExecutablesNeedAHint() => Assert.Null(PortablePackage.FindMainExecutable(["a.exe", "b.exe"], null, "X", "y"));
}

public class PortableInstallerTests
{
    private static (PortableInstaller Installer, TempDir Dir) Make()
    {
        var dir = new TempDir();
        return (new PortableInstaller(dir.Sub("apps"), dir.Sub("backups")), dir);
    }

    private static Dictionary<string, string> Stage(string stage, params (string Rel, string Content)[] files)
    {
        Directory.CreateDirectory(stage);
        var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, content) in files)
        {
            var p = Path.Combine(stage, rel.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, content);
            m[rel] = Hashing.Sha256Hex(Encoding.UTF8.GetBytes(content));
        }
        return m;
    }

    [Fact]
    public void UpdateKeepsUserDataAndUnchangedSettings()
    {
        var (inst, dir) = Make();
        using (dir)
        {
            var v1 = Stage(inst.StagingDir("app"), ("app.exe", "v1"), ("config.ini", "default"), ("lang/en.txt", "en1"), ("old.dll", "old"));
            var s1 = Directory.GetDirectories(Path.Combine(dir.Path, "apps", ".staging"))[0];
            inst.Commit("app", s1, v1, null);
            var appDir = inst.AppDir("app");
            // The user changes the settings and the app writes its own data.
            File.WriteAllText(Path.Combine(appDir, "config.ini"), "user setting");
            File.WriteAllText(Path.Combine(appDir, "data.db"), "user data");

            var stage2 = inst.StagingDir("app");
            var v2 = Stage(stage2, ("app.exe", "v2"), ("config.ini", "default"), ("lang/en.txt", "en2"), ("new.dll", "new"));
            var result = inst.Commit("app", stage2, v2, v1);

            Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, "app.exe")));
            Assert.Equal("user setting", File.ReadAllText(Path.Combine(appDir, "config.ini")));
            Assert.Equal("user data", File.ReadAllText(Path.Combine(appDir, "data.db")));
            Assert.Equal("en2", File.ReadAllText(Path.Combine(appDir, "lang", "en.txt")));
            Assert.True(File.Exists(Path.Combine(appDir, "new.dll")));
            Assert.False(File.Exists(Path.Combine(appDir, "old.dll")));
            Assert.Empty(result.ReplacedUserChanges);
            Assert.False(Directory.Exists(stage2));
        }
    }

    [Fact]
    public void ChangedSettingIsReplacedWhenThePackageChangesItButKeptInTheBackup()
    {
        var (inst, dir) = Make();
        using (dir)
        {
            var s1 = inst.StagingDir("app");
            var v1 = Stage(s1, ("app.exe", "v1"), ("config.ini", "default1"));
            inst.Commit("app", s1, v1, null);
            File.WriteAllText(Path.Combine(inst.AppDir("app"), "config.ini"), "user");
            var s2 = inst.StagingDir("app");
            var v2 = Stage(s2, ("app.exe", "v2"), ("config.ini", "default2"));
            var result = inst.Commit("app", s2, v2, v1);
            Assert.Equal("default2", File.ReadAllText(Path.Combine(inst.AppDir("app"), "config.ini")));
            Assert.Equal(["config.ini"], result.ReplacedUserChanges);
            Assert.Equal("user", File.ReadAllText(Path.Combine(result.BackupDir!, "config.ini")));
        }
    }

    [Fact]
    public void FailedUpdateIsRolledBack()
    {
        var (inst, dir) = Make();
        using (dir)
        {
            var s1 = inst.StagingDir("app");
            var v1 = Stage(s1, ("a.dll", "a1"), ("b.dll", "b1"), ("z.exe", "z1"));
            inst.Commit("app", s1, v1, null);
            var appDir = inst.AppDir("app");
            var s2 = inst.StagingDir("app");
            var v2 = Stage(s2, ("a.dll", "a2"), ("b.dll", "b2"), ("z.exe", "z2"));
            // z.exe is "running": opened without sharing, so it cannot be moved.
            using (new FileStream(Path.Combine(appDir, "z.exe"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.ThrowsAny<IOException>(() => inst.Commit("app", s2, v2, v1));
            }
            Assert.Equal("a1", File.ReadAllText(Path.Combine(appDir, "a.dll")));
            Assert.Equal("b1", File.ReadAllText(Path.Combine(appDir, "b.dll")));
            Assert.Equal("z1", File.ReadAllText(Path.Combine(appDir, "z.exe")));
        }
    }

    [Fact]
    public void UninstallRemovesPackageFilesAndKeepsUserDataUnlessAsked()
    {
        var (inst, dir) = Make();
        using (dir)
        {
            var s1 = inst.StagingDir("app");
            var v1 = Stage(s1, ("app.exe", "v1"), ("sub/lib.dll", "l"));
            inst.Commit("app", s1, v1, null);
            File.WriteAllText(Path.Combine(inst.AppDir("app"), "notes.txt"), "mine");
            inst.Uninstall("app", v1, removeUserData: false, sendToRecycleBin: null);
            Assert.False(File.Exists(Path.Combine(inst.AppDir("app"), "app.exe")));
            Assert.False(Directory.Exists(Path.Combine(inst.AppDir("app"), "sub")));
            Assert.True(File.Exists(Path.Combine(inst.AppDir("app"), "notes.txt")));
            string? recycled = null;
            inst.Uninstall("app", v1, removeUserData: true, sendToRecycleBin: p => recycled = p);
            Assert.Equal(Path.GetFullPath(inst.AppDir("app")), recycled);
        }
    }
}
