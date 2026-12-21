// SPDX-FileCopyrightText: 2026 RepoShelf contributors
// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security;
using Windows.UI.Notifications;

namespace RepoShelf.Core.Platform;

/// <summary>
/// Windows notifications (toasts). They need the Start menu shortcut with RepoShelf's app ID, created when RepoShelf
/// is installed; a copy run without installing shows no notifications. Clicking opens the given RepoShelf page
/// through the <c>reposhelf-windows:</c> link.
/// </summary>
public static class Notifications
{
    public static bool Show(string tag, string title, string body, string target, string buttonText)
    {
        try
        {
            var launch = SecurityElement.Escape($"{SelfInstall.ProtocolScheme}:{target}");
            var xml = $"""
                <toast launch="{launch}" activationType="protocol">
                  <visual><binding template="ToastGeneric"><text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(body)}</text></binding></visual>
                  <actions><action content="{SecurityElement.Escape(buttonText)}" activationType="protocol" arguments="{launch}"/></actions>
                </toast>
                """;
            var doc = new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc) { Tag = tag.Length > 64 ? tag[..64] : tag, Group = "reposhelf" };
            ToastNotificationManager.CreateToastNotifier(AppPaths.AppUserModelId).Show(toast);
            return true;
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads a <c>reposhelf-windows:</c> link. Only two forms exist: <c>updates</c> and <c>app/&lt;key&gt;</c>.
    /// Anything else is ignored; a link can never start an installation.
    /// </summary>
    public static (string Page, string? AppKey)? ParseLink(string? uri)
    {
        if (uri is null || uri.Length > 200 || !uri.StartsWith(SelfInstall.ProtocolScheme + ":", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var rest = uri[(SelfInstall.ProtocolScheme.Length + 1)..].TrimStart('/');
        if (rest.Equals("updates", StringComparison.OrdinalIgnoreCase))
        {
            return ("updates", null);
        }
        if (rest.StartsWith("app/", StringComparison.OrdinalIgnoreCase))
        {
            var key = rest[4..];
            if (key.Length is > 0 and <= 64 && key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_'))
            {
                return ("app", key);
            }
        }
        return null;
    }
}
