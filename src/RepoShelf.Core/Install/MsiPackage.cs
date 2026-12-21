// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RepoShelf.Core.Install;

/// <summary>The properties of an MSI package that matter for installing it.</summary>
public sealed record MsiInfo(string? ProductCode, string? ProductName, string? ProductVersion, string? Manufacturer,
    string? UpgradeCode, bool PerMachine)
{
    /// <summary>A per-machine package needs administrator rights: Windows shows its prompt (UAC).</summary>
    public bool NeedsElevation => PerMachine;
}

/// <summary>Windows Installer packages: reading properties (msi.dll) and running <c>msiexec</c> without its wizard.</summary>
public static partial class MsiPackage
{
    private const int MSIDBOPEN_READONLY = 0;

    [LibraryImport("msi.dll", EntryPoint = "MsiOpenDatabaseW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiOpenDatabase(string szDatabasePath, IntPtr szPersist, out IntPtr phDatabase);

    [LibraryImport("msi.dll", EntryPoint = "MsiDatabaseOpenViewW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiDatabaseOpenView(IntPtr hDatabase, string szQuery, out IntPtr phView);

    [LibraryImport("msi.dll")]
    private static partial uint MsiViewExecute(IntPtr hView, IntPtr hRecord);

    [LibraryImport("msi.dll")]
    private static partial uint MsiViewFetch(IntPtr hView, out IntPtr phRecord);

    [LibraryImport("msi.dll", EntryPoint = "MsiRecordGetStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiRecordGetString(IntPtr hRecord, uint iField, [Out] char[]? szValueBuf, ref uint pcchValueBuf);

    [LibraryImport("msi.dll")]
    private static partial uint MsiCloseHandle(IntPtr hAny);

    [LibraryImport("msi.dll", EntryPoint = "MsiGetProductInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint MsiGetProductInfo(string szProduct, string szProperty, [Out] char[]? lpValueBuf, ref uint pcchValueBuf);

    public static MsiInfo Read(string path)
    {
        if (MsiOpenDatabase(path, new IntPtr(MSIDBOPEN_READONLY), out var db) != 0)
        {
            throw new PackageException("The MSI package cannot be opened.");
        }
        try
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            if (MsiDatabaseOpenView(db, "SELECT `Property`, `Value` FROM `Property`", out var view) != 0)
            {
                throw new PackageException("The MSI package cannot be read.");
            }
            try
            {
                if (MsiViewExecute(view, IntPtr.Zero) != 0)
                {
                    throw new PackageException("The MSI package cannot be read.");
                }
                while (MsiViewFetch(view, out var rec) == 0)
                {
                    try
                    {
                        var name = RecordString(rec, 1);
                        var value = RecordString(rec, 2);
                        if (name is not null && value is not null && props.Count < 10_000)
                        {
                            props[name] = value;
                        }
                    }
                    finally
                    {
                        MsiCloseHandle(rec);
                    }
                }
            }
            finally
            {
                MsiCloseHandle(view);
            }
            props.TryGetValue("ALLUSERS", out var allUsers);
            props.TryGetValue("MSIINSTALLPERUSER", out var perUser);
            // ALLUSERS=1: per machine. ALLUSERS=2: per machine unless MSIINSTALLPERUSER=1. Empty/absent: per user.
            var perMachine = allUsers == "1" || (allUsers == "2" && perUser != "1");
            return new MsiInfo(Get(props, "ProductCode"), Get(props, "ProductName"), Get(props, "ProductVersion"),
                Get(props, "Manufacturer"), Get(props, "UpgradeCode"), perMachine);
        }
        finally
        {
            MsiCloseHandle(db);
        }
    }

    private static string? Get(Dictionary<string, string> p, string name) => p.TryGetValue(name, out var v) ? Util.TextSafety.Sanitize(v, 300) : null;

    private static string? RecordString(IntPtr rec, uint field)
    {
        uint len = 0;
        var r = MsiRecordGetString(rec, field, Array.Empty<char>(), ref len);
        if (r != 234 /* ERROR_MORE_DATA */ && r != 0)
        {
            return null;
        }
        if (len > 65_536)
        {
            return null;
        }
        len++;
        var buf = new char[len];
        return MsiRecordGetString(rec, field, buf, ref len) == 0 ? new string(buf, 0, (int)len) : null;
    }

    /// <summary>The installed version of a product, or <c>null</c> if it is not installed.</summary>
    public static string? InstalledVersion(string productCode)
    {
        uint len = 64;
        var buf = new char[len];
        var r = MsiGetProductInfo(productCode, "VersionString", buf, ref len);
        if (r == 234)
        {
            len++;
            buf = new char[len];
            r = MsiGetProductInfo(productCode, "VersionString", buf, ref len);
        }
        return r == 0 ? new string(buf, 0, (int)len) : null;
    }

    /// <summary>
    /// Installs the package without the Windows Installer wizard. A per-machine package runs with a progress bar only,
    /// because Windows needs to show its administrator prompt (the app tells the user before).
    /// </summary>
    public static async Task<int> InstallAsync(string msiPath, MsiInfo info, string logPath, CancellationToken ct)
    {
        var ui = info.NeedsElevation ? "/passive" : "/qn";
        var args = new StringBuilder();
        args.Append("/i ").Append(Quote(msiPath)).Append(' ').Append(ui).Append(" /norestart /l*v ").Append(Quote(logPath));
        return await RunMsiexecAsync(args.ToString(), info.NeedsElevation, ct).ConfigureAwait(false);
    }

    public static async Task<int> UninstallAsync(string productCode, bool perMachine, CancellationToken ct)
    {
        if (!Guid.TryParse(productCode, out _))
        {
            throw new PackageException("Invalid product code.");
        }
        return await RunMsiexecAsync($"/x {productCode} {(perMachine ? "/passive" : "/qn")} /norestart", perMachine, ct).ConfigureAwait(false);
    }

    /// <summary>Exit codes that mean success (3010: a restart is needed to finish).</summary>
    public static bool IsSuccess(int exitCode) => exitCode is 0 or 3010 or 1641;

    public static string Describe(int exitCode) => exitCode switch
    {
        0 => "OK",
        1602 => "cancelled",
        1603 => "fatal error during installation",
        1618 => "another installation is in progress",
        1619 => "the package could not be opened",
        1625 => "blocked by system policy",
        1638 => "another version of this product is already installed",
        3010 or 1641 => "a restart is needed to finish",
        _ => $"error {exitCode}",
    };

    private static async Task<int> RunMsiexecAsync(string args, bool elevate, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            Arguments = args,
            UseShellExecute = elevate,
            Verb = elevate ? "runas" : string.Empty,
            CreateNoWindow = !elevate,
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
            throw new PackageException("Windows Installer could not be started.");
        }
        using (process)
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    internal static string Quote(string s) => "\"" + s.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"";
}
