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
using System.IO;
using System.Text.RegularExpressions;

namespace Veles.Plugin.FirestormChatLog;

/// <summary>
/// Firestorm conversation-log file naming:
/// nearby chat is <c>chat-YYYY-MM-DD.txt</c> (daily); a personal IM is
/// <c>&lt;Name&gt;.txt</c> or, in older Firestorm versions/settings, rotated monthly
/// as <c>&lt;Name&gt;-YYYY-MM.txt</c>; group chat inserts <c> (group)</c> before any
/// rotation suffix.
/// </summary>
public static class FirestormFileNames
{
    private static readonly Regex DailyChatRegex = new(
        @"^chat-\d{4}-\d{2}-\d{2}\.txt$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MonthlySuffixRegex = new(
        @"-\d{4}-\d{2}$", RegexOptions.Compiled);

    private const string GroupSuffix = " (group)";

    public readonly record struct Classified(string SessionLabel, bool IsGroup, bool IsMonthly, string Prefix);

    public static bool IsDailyChatFile(string fileName) => DailyChatRegex.IsMatch(fileName);

    /// <summary>
    /// Classifies a log file name. <see cref="Classified.SessionLabel"/> is the conversation
    /// label with rotation/group suffixes removed (the name Veles uses for its own log file);
    /// <see cref="Classified.Prefix"/> keeps any " (group)" marker so new files in the same
    /// series can be named consistently.
    /// </summary>
    public static Classified Classify(string fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var isMonthly = MonthlySuffixRegex.IsMatch(baseName);
        if (isMonthly)
            baseName = MonthlySuffixRegex.Replace(baseName, string.Empty);

        // Strip every trailing " (group)" marker: Firestorm appends one for group
        // chat, and when the group's own name ends in "(group)" the file gets two
        // ("Foo (group) (group).txt") -- both are the conversation "Foo".
        var isGroup = false;
        var label = baseName;
        while (label.EndsWith(GroupSuffix, StringComparison.OrdinalIgnoreCase))
        {
            isGroup = true;
            label = label[..^GroupSuffix.Length];
        }
        return new Classified(label, isGroup, isMonthly, baseName);
    }

    /// <summary>Replaces characters that are invalid in a file name with '_', as the core logger does.</summary>
    public static string SafeFileName(string original)
    {
        if (string.IsNullOrEmpty(original)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var chars = original.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '_';
        }
        return new string(chars);
    }
}
