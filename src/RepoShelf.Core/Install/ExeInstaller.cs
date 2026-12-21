// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Text;

namespace RepoShelf.Core.Install;

public enum InstallerKind
{
    /// <summary>Not an installer: a stand-alone program (installed like a portable app).</summary>
    NotAnInstaller,
    InnoSetup,
    Nsis,
    WixBurn,
    /// <summary>An installer of a type RepoShelf cannot run silently: it opens its own wizard.</summary>
    Unknown,
}

public sealed record ExeInfo(InstallerKind Kind, bool RequiresAdmin)
{
    public string? SilentArguments => Kind switch
    {
        InstallerKind.InnoSetup => "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOCANCEL",
        InstallerKind.Nsis => "/S",
        InstallerKind.WixBurn => "/quiet /norestart",
        _ => null,
    };

    /// <summary>True if Windows or the installer will show a window (administrator prompt or wizard).</summary>
    public bool ShowsWindow => RequiresAdmin || Kind == InstallerKind.Unknown;
}

/// <summary>Installer programs (.exe): recognizing the common types and running them.</summary>
public static class ExeInstaller
{
    private const int ScanBytes = 16 * 1024 * 1024;

    /// <summary>Looks at the file's content (embedded manifest, installer markers) to tell what it is.</summary>
    public static ExeInfo Inspect(string path, string fileName)
    {
        var data = ReadHead(path);
        var text = Encoding.Latin1.GetString(data);
        var kind = InstallerKind.NotAnInstaller;
        if (text.Contains("Inno Setup Setup Data", StringComparison.Ordinal) || text.Contains("JR.Inno.Setup", StringComparison.Ordinal))
        {
            kind = InstallerKind.InnoSetup;
        }
        else if (text.Contains("Nullsoft.NSIS", StringComparison.Ordinal) || text.Contains("NullsoftInst", StringComparison.Ordinal))
        {
            kind = InstallerKind.Nsis;
        }
        else if (text.Contains(".wixburn", StringComparison.Ordinal))
        {
            kind = InstallerKind.WixBurn;
        }
        else if (LooksLikeInstaller(text, fileName))
        {
            kind = InstallerKind.Unknown;
        }
        var requiresAdmin = text.Contains("requireAdministrator", StringComparison.Ordinal)
            || text.Contains("highestAvailable", StringComparison.Ordinal)
            // Inno Setup elevates itself unless built for the current user only.
            || (kind == InstallerKind.InnoSetup && !text.Contains("PrivilegesRequired=lowest", StringComparison.Ordinal));
        return new ExeInfo(kind, requiresAdmin);
    }

    private static bool LooksLikeInstaller(string text, string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name.Contains("setup", StringComparison.Ordinal) || name.Contains("install", StringComparison.Ordinal)
            || text.Contains("InstallShield", StringComparison.Ordinal) || text.Contains("Advanced Installer", StringComparison.Ordinal)
            || text.Contains("Squirrel", StringComparison.Ordinal) || text.Contains("Wise Installation", StringComparison.Ordinal)
            || text.Contains("Setup Factory", StringComparison.Ordinal);
    }

    private static byte[] ReadHead(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        // The manifest and most markers are near the start; NSIS and Inno also leave markers in the overlay.
        var len = (int)Math.Min(fs.Length, ScanBytes);
        var buf = new byte[len];
        fs.ReadExactly(buf, 0, len);
        return buf;
    }

    /// <summary>
    /// Runs the installer: silently for known types, otherwise with its own wizard. With <c>UseShellExecute</c>, so
    /// Windows can show its administrator prompt when the installer asks for it.
    /// </summary>
    public static async Task<int> RunAsync(string path, ExeInfo info, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = path,
            Arguments = info.SilentArguments ?? string.Empty,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        };
        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return 1602; // the user said "No" in the administrator prompt
        }
        if (process is null)
        {
            throw new PackageException("The installer could not be started.");
        }
        using (process)
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    /// <summary>Runs an installed program's own uninstaller (quiet variant when the program registered one).</summary>
    public static async Task<int> RunUninstallAsync(string commandLine, CancellationToken ct)
    {
        var (file, args) = SplitCommandLine(commandLine);
        if (file is null)
        {
            throw new PackageException("The program has no uninstaller.");
        }
        var psi = new ProcessStartInfo { FileName = file, Arguments = args, UseShellExecute = true };
        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return 1602;
        }
        if (process is null)
        {
            return -1;
        }
        using (process)
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    internal static (string? File, string Args) SplitCommandLine(string commandLine)
    {
        var s = commandLine.Trim();
        if (s.Length == 0)
        {
            return (null, string.Empty);
        }
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            return end < 0 ? (null, string.Empty) : (s[1..end], s[(end + 1)..].Trim());
        }
        // Unquoted: the longest prefix ending in .exe that exists.
        var idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return (null, string.Empty);
        }
        return (s[..(idx + 4)], s[(idx + 4)..].Trim());
    }
}
