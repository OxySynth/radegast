/*
 * Radegast Metaverse Client
 * Copyright (c) 2026, Sjofn LLC
 * All rights reserved.
 *
 * Radegast is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Lesser General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful, but WITHOUT
 * ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS
 * FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Veles.Plugin.FirestormChatLog;

/// <summary>
/// Locates Firestorm's conversation-log directory (<c>InstantMessageLogPath</c>,
/// shown in Firestorm as Preferences &gt; Network &amp; Files &gt; Directories &gt;
/// "Conversation logs and transcripts location") and the per-account subfolder
/// Firestorm keeps inside it (the legacy login name with '.' replaced by '_',
/// e.g. <c>someavatar_resident</c>).
/// </summary>
public static class FirestormLogLocator
{
    // The settings entry is a map (Backup/Comment/Type/Value) and the Comment's
    // <string> comes first — anchor on <key>Value</key> so we don't return the comment.
    private static readonly Regex PathRegex = new(
        @"<key>\s*InstantMessageLogPath\s*</key>.*?<key>\s*Value\s*</key>\s*<string>([^<]*)</string>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex EntryRegex = new(
        @"<key>\s*InstantMessageLogPath\s*</key>(.*?)</map>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex AnyStringRegex = new(
        @"<string>([^<]*)</string>", RegexOptions.Compiled);

    private static readonly string[] FirestormDataDirs =
    [
        ".firestorm_x64",
        ".firestorm",
        ".firestorm_x86_64",
    ];

    /// <summary>Extracts the InstantMessageLogPath value from a settings_per_account.xml body.</summary>
    public static string? ParseInstantMessageLogPath(string settingsXml)
    {
        if (string.IsNullOrWhiteSpace(settingsXml)) return null;

        var m = PathRegex.Match(settingsXml);
        if (m.Success)
        {
            var value = XmlUnescape(m.Groups[1].Value.Trim());
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        // Fallback for other entry shapes: the first <string> in the entry that looks like a path.
        var entry = EntryRegex.Match(settingsXml);
        if (entry.Success)
        {
            foreach (Match s in AnyStringRegex.Matches(entry.Groups[1].Value))
            {
                var value = XmlUnescape(s.Groups[1].Value.Trim());
                if (value.Contains('/') || value.Contains('\\'))
                    return value;
            }
        }

        return null;
    }

    /// <summary>
    /// Auto-detects the log root from Firestorm per-account settings under
    /// <paramref name="homeDir"/>. When <paramref name="avatarName"/> is known, the
    /// account whose folder matches it is preferred; otherwise the first found.
    /// </summary>
    public static string? AutoDetectRoot(string homeDir, string? avatarName)
    {
        string? fallback = null;

        foreach (var dataDirName in FirestormDataDirs)
        {
            var dataDir = Path.Combine(homeDir, dataDirName);
            if (!Directory.Exists(dataDir)) continue;

            IEnumerable<string> accountDirs;
            try { accountDirs = Directory.EnumerateDirectories(dataDir); }
            catch { continue; }

            foreach (var accountDir in accountDirs)
            {
                var settingsFile = Path.Combine(accountDir, "settings_per_account.xml");
                if (!File.Exists(settingsFile)) continue;

                string? root;
                try { root = ParseInstantMessageLogPath(File.ReadAllText(settingsFile)); }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(root)) continue;

                root = ExpandHome(root, homeDir);
                if (!string.IsNullOrWhiteSpace(avatarName) &&
                    NamesMatch(Path.GetFileName(accountDir), avatarName))
                    return root;

                fallback ??= root;
            }
        }

        return fallback;
    }

    /// <summary>Explicit override wins; otherwise auto-detection is used.</summary>
    public static string? ResolveRoot(string? overrideDir, string homeDir, string? avatarName)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
            return ExpandHome(overrideDir.Trim(), homeDir);
        return AutoDetectRoot(homeDir, avatarName);
    }

    /// <summary>
    /// Finds (or derives) the account subfolder inside <paramref name="root"/> for
    /// <paramref name="avatarName"/>. An existing matching subfolder wins; otherwise
    /// the conventional derived name (lowercase, spaces to underscores) is returned
    /// even if it does not exist yet.
    /// </summary>
    public static string ResolveAccountDir(string root, string avatarName)
    {
        if (Directory.Exists(root))
        {
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    if (NamesMatch(Path.GetFileName(sub), avatarName))
                        return sub;
                }
            }
            catch { /* fall through to the derived name */ }
        }

        return Path.Combine(root, avatarName.Replace(' ', '_').ToLowerInvariant());
    }

    /// <summary>Case/punctuation-insensitive name comparison ("Some Avatar" ~ "someavatar_resident").</summary>
    public static bool NamesMatch(string a, string b) =>
        string.Equals(NormalizeKey(a), NormalizeKey(b), StringComparison.Ordinal);

    /// <summary>
    /// Match key for conversation names: <see cref="NormalizeKey"/> plus a trailing
    /// "Resident" dropped. Firestorm file names use the legacy username without it
    /// ("BigSharko.txt") while Veles session labels can carry it
    /// ("BigSharko Resident"), and Firestorm may also uppercase/underscore legacy
    /// names — all of those must match each other.
    /// </summary>
    public static string MatchKey(string value)
    {
        var key = NormalizeKey(value);
        return key.EndsWith("resident", StringComparison.Ordinal)
            ? key[..^"resident".Length]
            : key;
    }

    public static bool MatchesForConversation(string a, string b) =>
        string.Equals(MatchKey(a), MatchKey(b), StringComparison.Ordinal);

    /// <summary>Drops a trailing " Resident" (any case) from a display/legacy label, for Firestorm-style file names.</summary>
    public static string StripResidentSuffix(string label)
    {
        var trimmed = label.TrimEnd();
        return trimmed.EndsWith(" Resident", StringComparison.OrdinalIgnoreCase)
            ? trimmed[..^" Resident".Length]
            : label;
    }

    private static readonly Regex ChatLogDirRegex = new(
        @"<key>\s*chat_log_dir\s*</key>\s*<string>([^<]*)</string>",
        RegexOptions.Compiled);

    /// <summary>Extracts Veles' own chat_log_dir setting from a settings.xml body (empty = unset).</summary>
    public static string? ParseChatLogDir(string settingsXml)
    {
        if (string.IsNullOrWhiteSpace(settingsXml)) return null;
        var m = ChatLogDirRegex.Match(settingsXml);
        if (!m.Success) return null;
        var value = XmlUnescape(m.Groups[1].Value.Trim());
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// The directory the core logger actually reads/writes: the user's
    /// chat_log_dir from Veles' settings.xml when set, else the default
    /// <paramref name="defaultBaseDir"/>. Imports must land here or the core
    /// history reader never sees them.
    /// </summary>
    public static string ResolveVelesBaseDir(string defaultBaseDir)
    {
        try
        {
            var settingsFile = Path.Combine(defaultBaseDir, "settings.xml");
            if (File.Exists(settingsFile))
            {
                var custom = ParseChatLogDir(File.ReadAllText(settingsFile));
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    return ExpandHome(custom, home);
                }
            }
        }
        catch { /* fall back to the default below */ }
        return defaultBaseDir;
    }

    /// <summary>Lowercases and drops everything that is not a letter or digit.</summary>
    public static string NormalizeKey(string value)
    {
        var chars = new List<char>(value.Length);
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c))
                chars.Add(char.ToLowerInvariant(c));
        }
        return new string(chars.ToArray());
    }

    public static string ExpandHome(string path, string homeDir)
    {
        if (path == "~") return homeDir;
        if (path.StartsWith("~/", StringComparison.Ordinal))
            return Path.Combine(homeDir, path[2..]);
        return path;
    }

    private static string XmlUnescape(string value) =>
        value.Replace("&lt;", "<")
             .Replace("&gt;", ">")
             .Replace("&quot;", "\"")
             .Replace("&apos;", "'")
             .Replace("&amp;", "&");
}
