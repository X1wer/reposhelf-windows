// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using RepoShelf.Core.Settings;

namespace RepoShelf.Core.Platform;

/// <summary>
/// Installing RepoShelf Windows itself for the current user (no administrator rights): the program file, Start menu
/// and desktop shortcuts, an entry in Settings → Apps, the scheduled background check and the link used by
/// notifications.
/// </summary>
public static class SelfInstall
{
    public const string ProtocolScheme = "reposhelf-windows";
    public const string TaskName = "RepoShelf Windows update check";
    private const string ArpKeyName = "RepoShelf.Windows";

    public static bool IsRunningInstalled =>
        Environment.ProcessPath is string p && string.Equals(Path.GetFullPath(p), Path.GetFullPath(AppPaths.SelfInstallExe), StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled => File.Exists(AppPaths.SelfInstallExe);

    public static string StartMenuShortcut => Path.Combine(Shell.StartMenuProgramsDir, "RepoShelf Windows.lnk");

    public static string DesktopShortcut => Path.Combine(Shell.DesktopDir, "RepoShelf Windows.lnk");

    /// <summary>Copies the running program into the user's Programs folder and registers it.</summary>
    public static void Install(bool desktopShortcut, string version)
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("unknown program path");
        Directory.CreateDirectory(AppPaths.SelfInstallDir);
        var target = AppPaths.SelfInstallExe;
        var installedVersion = File.Exists(target) ? Releases.ReleaseVersion.TryParse(FileVersionInfo.GetVersionInfo(target).ProductVersion?.Split('+')[0]) : null;
        var newer = installedVersion is not null && Releases.ReleaseVersion.TryParse(version) is { } running && installedVersion.CompareTo(running) > 0;
        // An older downloaded copy never replaces a newer installed one.
        if (!newer && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            var temp = target + ".new";
            File.Copy(source, temp, overwrite: true);
            if (File.Exists(target))
            {
                var old = Path.Combine(AppPaths.SelfInstallDir, "RepoShelf.old.exe");
                if (File.Exists(old))
                {
                    File.Delete(old);
                }
                File.Move(target, old); // works even if that copy is running
            }
            File.Move(temp, target);
        }
        Register(desktopShortcut, version);
    }

    /// <summary>Shortcuts, Settings → Apps entry and notification link (repeated after every self-update).</summary>
    public static void Register(bool desktopShortcut, string version)
    {
        var exe = AppPaths.SelfInstallExe;
        Shell.CreateShortcut(StartMenuShortcut, exe, null, AppPaths.SelfInstallDir, "RepoShelf Windows", exe, AppPaths.AppUserModelId);
        if (desktopShortcut)
        {
            Shell.CreateShortcut(DesktopShortcut, exe, null, AppPaths.SelfInstallDir, "RepoShelf Windows", exe, null);
        }
        using (var key = Registry.CurrentUser.CreateSubKey($@"{UninstallRegistry.UninstallPath}\{ArpKeyName}", writable: true))
        {
            key.SetValue("DisplayName", "RepoShelf Windows");
            key.SetValue("DisplayVersion", version);
            key.SetValue("Publisher", "RepoShelf contributors");
            key.SetValue("InstallLocation", AppPaths.SelfInstallDir);
            key.SetValue("DisplayIcon", exe);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall-self");
            key.SetValue("URLInfoAbout", "https://github.com/X1wer/reposhelf-windows");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
        }
        // Notifications open RepoShelf through this link; it can only open a page, never install anything.
        using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProtocolScheme}", writable: true))
        {
            key.SetValue(string.Empty, "URL:RepoShelf Windows");
            key.SetValue("URL Protocol", string.Empty);
            using var cmd = key.CreateSubKey(@"shell\open\command", writable: true);
            cmd.SetValue(string.Empty, $"\"{exe}\" --open \"%1\"");
        }
    }

    /// <summary>Removes everything <see cref="Install"/> created, except the user's data (asked separately).</summary>
    public static void Uninstall()
    {
        RemoveSchedule();
        Shell.DeleteFileQuietly(StartMenuShortcut);
        if (Shell.ShortcutTarget(DesktopShortcut) is string t && t.StartsWith(AppPaths.SelfInstallDir, StringComparison.OrdinalIgnoreCase))
        {
            Shell.DeleteFileQuietly(DesktopShortcut);
        }
        Registry.CurrentUser.DeleteSubKeyTree($@"{UninstallRegistry.UninstallPath}\{ArpKeyName}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProtocolScheme}", throwOnMissingSubKey: false);
        // The running program file cannot delete itself: a short helper does it after this process has exited.
        var dir = AppPaths.SelfInstallDir;
        var script = $"/c timeout /t 3 /nobreak >nul & del /f /q \"{AppPaths.SelfInstallExe}\" \"{Path.Combine(dir, "RepoShelf.old.exe")}\" & rmdir \"{dir}\"";
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = script,
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }

    /// <summary>Creates or replaces the scheduled background check (per user, runs only while the user is signed in).</summary>
    public static bool Schedule(CheckInterval interval)
    {
        if (interval == CheckInterval.Manual)
        {
            RemoveSchedule();
            return true;
        }
        var period = interval switch
        {
            CheckInterval.Hours6 => "PT6H",
            CheckInterval.Hours12 => "PT12H",
            CheckInterval.Weekly => "P7D",
            _ => "P1D",
        };
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("no user");
        var start = DateTime.Now.AddMinutes(15).ToString("yyyy-MM-dd'T'HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var exe = SecurityElement.Escape(AppPaths.SelfInstallExe);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Checks the apps installed with RepoShelf Windows for updates.</Description></RegistrationInfo>
              <Triggers>
                <TimeTrigger>
                  <Repetition><Interval>{period}</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>
                  <StartBoundary>{start}</StartBoundary>
                  <Enabled>true</Enabled>
                </TimeTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author"><UserId>{sid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
                <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{exe}"</Command><Arguments>--background-check</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), $"reposhelf-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try
        {
            return RunSchtasks($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"") == 0;
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static void RemoveSchedule() => RunSchtasks($"/Delete /F /TN \"{TaskName}\"");

    private static int RunSchtasks(string args)
    {
        using var p = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            Arguments = args,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
        if (p is null)
        {
            return -1;
        }
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit(30_000);
        return p.HasExited ? p.ExitCode : -1;
    }
}
