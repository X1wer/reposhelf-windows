// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using RepoShelf.Core.Settings;

namespace RepoShelf.Core.Tests;

public class SettingsTests
{
    [Theory]
    [InlineData(0.5, 0.7)]
    [InlineData(0.7, 0.7)]
    [InlineData(0.9, 0.9)]
    [InlineData(1.0, 1.0)]
    [InlineData(3.0, 2.5)]
    public void TextScaleIsKeptBetween70And250Percent(double stored, double used) =>
        Assert.Equal(used, new AppSettings { TextScale = stored }.ClampedTextScale, 3);

    [Fact]
    public void DefaultsAreSafeAndReadable()
    {
        var s = new AppSettings();
        Assert.Equal(1.0, s.TextScale);
        Assert.Equal(IconSize.Medium, s.IconSize);
        Assert.False(s.AutoInstall);
        Assert.Null(s.SelfUpdate);
    }

    [Fact]
    public void IconSizeAndTextScaleAreSaved()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Path);
        store.Update(s =>
        {
            s.IconSize = IconSize.ExtraLarge;
            s.TextScale = 0.8;
        });
        var reloaded = new SettingsStore(dir.Path).Current;
        Assert.Equal(IconSize.ExtraLarge, reloaded.IconSize);
        Assert.Equal(0.8, reloaded.TextScale);
    }

    [Fact]
    public void OlderSettingsFileWithoutIconSizeStillLoads()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), """{"textScale":1.5,"textWeight":"bold"}""");
        var s = new SettingsStore(dir.Path).Current;
        Assert.Equal(1.5, s.TextScale);
        Assert.Equal(TextWeight.Bold, s.TextWeight);
        Assert.Equal(IconSize.Medium, s.IconSize);
    }
}
