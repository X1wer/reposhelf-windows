// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RepoShelf.Core.Platform;

/// <summary>Finds and closes the running programs of an app folder (needed before replacing its files).</summary>
public static partial class RunningApps
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] buffer, ref uint size);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    /// <summary>Running processes whose program file is inside <paramref name="folder"/>.</summary>
    public static IReadOnlyList<Process> InFolder(string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var own = Environment.ProcessId;
        var result = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            if (p.Id == own || p.Id <= 4)
            {
                p.Dispose();
                continue;
            }
            var path = ImagePath(p.Id);
            if (path is not null && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(p);
            }
            else
            {
                p.Dispose();
            }
        }
        return result;
    }

    public static string? ImagePath(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var buffer = new char[1024];
            uint size = (uint)buffer.Length;
            return QueryFullProcessImageName(h, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>
    /// Asks the programs to close (like clicking their close button), waits, and reports whether all exited. Programs
    /// are never killed, so unsaved work is not lost: an app that asks "Save changes?" stays open.
    /// </summary>
    public static async Task<bool> CloseAsync(IReadOnlyList<Process> processes, TimeSpan wait, CancellationToken ct)
    {
        foreach (var p in processes)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                }
            }
            catch (InvalidOperationException)
            {
            }
        }
        var deadline = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < deadline)
        {
            if (processes.All(HasExited))
            {
                return true;
            }
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        return processes.All(HasExited);
    }

    private static bool HasExited(Process p)
    {
        try
        {
            return p.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>Starts a program the way a double click would (as the current user, normal window).</summary>
    public static void Launch(string exePath, string? arguments = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
        };
        using var _ = Process.Start(psi);
    }

    /// <summary>Opens a web page in the default browser (HTTPS only).</summary>
    public static void OpenUrl(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }
        using var _ = Process.Start(new ProcessStartInfo { FileName = url.AbsoluteUri, UseShellExecute = true });
    }

    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            using var _ = Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "\"" + folder + "\"", UseShellExecute = true });
        }
    }

    internal static string Describe(IReadOnlyList<Process> processes)
    {
        var sb = new StringBuilder();
        foreach (var p in processes.Take(5))
        {
            try
            {
                sb.Append(p.ProcessName).Append(' ');
            }
            catch (InvalidOperationException)
            {
            }
        }
        return sb.ToString().Trim();
    }
}
