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
 * FOR A PARTICULAR PURPOSE. See the GUID General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Veles.Plugin.FirestormChatLog;

/// <summary>
/// Merges Firestorm-layout logs into Veles' own core log files
/// (<c>&lt;base&gt;/&lt;Avatar&gt;/&lt;session&gt;.txt</c>) so the core history
/// reader surfaces them in the Nearby/IM scrollback. Idempotent: a line whose
/// timestamp + normalized body already exists in the core file is not added
/// again, so re-running on every startup only imports what is new.
/// Existing core lines keep their relative order on timestamp ties; files are
/// rewritten (sorted, core line format) only when something was added.
/// </summary>
public static class FirestormChatLogImporter
{
    private static readonly Regex LineRegex = new(
        @"^\[(\d{4}/\d{2}/\d{2} \d{1,2}:\d{2})\]\s+(.+)$", RegexOptions.Compiled);

    private static readonly Regex SpeakerRegex = new(
        @"^[^:\n]{1,100}:\s+", RegexOptions.Compiled);

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public sealed record ImportResult(int Sessions, int FilesRead, int MessagesConsidered, int MessagesAdded);

    /// <returns>Number of sessions processed and lines added.</returns>
    public static ImportResult Import(string firestormAccountDir, string velesBaseDir, string avatarName)
    {
        if (!Directory.Exists(firestormAccountDir))
            return new ImportResult(0, 0, 0, 0);

        // Group Firestorm files by conversation match-key (case/spacing/underscore/
        // trailing-"Resident"-insensitive): the same partner appears under several
        // naming variants across Firestorm eras ("Foo Bar-2021-01.txt" beside
        // "FooBar.txt"), and they must merge into one core file, idempotently.
        var bySession = new Dictionary<string, (string Label, bool IsGroup, List<string> Files)>();
        var filesRead = 0;
        foreach (var path in Directory.EnumerateFiles(firestormAccountDir, "*.txt").OrderBy(p => p, StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(path);
            string label;
            var isGroup = false;
            if (FirestormFileNames.IsDailyChatFile(fileName))
            {
                label = "chat";
            }
            else
            {
                var classified = FirestormFileNames.Classify(fileName);
                label = classified.SessionLabel;
                isGroup = classified.IsGroup;
            }

            var key = FirestormLogLocator.MatchKey(label);
            if (!bySession.TryGetValue(key, out var entry))
                bySession[key] = entry = (label, isGroup, []);
            if (isGroup && !entry.IsGroup)
                bySession[key] = (entry.Label, true, entry.Files);
            entry.Files.Add(path);
            filesRead++;
        }

        var considered = 0;
        var added = 0;
        var coreDir = Path.Combine(velesBaseDir, FirestormFileNames.SafeFileName(avatarName));

        // Existing core files by match-key. The core reader only finds history
        // under the exact session-label name (e.g. "AlfonsoAV Resident"),
        // while Firestorm files use the legacy username ("AlfonsoAV") for
        // dotless accounts — so personal core targets use the legacy-expanded
        // label (see ExpandLegacyLabel), merging in any previously imported
        // wrong-named file and removing it afterwards.
        var coreByMatch = new Dictionary<string, List<string>>();
        if (Directory.Exists(coreDir))
        {
            foreach (var p in Directory.EnumerateFiles(coreDir, "*.txt").OrderBy(p => p, StringComparer.Ordinal))
            {
                // Core files may carry the " (group)" Firestorm marker in their name
                // (from earlier imports); strip it so they merge with the plain name.
                var stem = Path.GetFileNameWithoutExtension(p);
                while (stem.EndsWith(" (group)", StringComparison.OrdinalIgnoreCase))
                    stem = stem[..^" (group)".Length];
                var key = FirestormLogLocator.MatchKey(stem);
                if (!coreByMatch.TryGetValue(key, out var list))
                    coreByMatch[key] = list = [];
                list.Add(p);
            }
        }

        var existingByPath = new Dictionary<string, List<(DateTime Timestamp, string Text)>>(StringComparer.Ordinal);
        var knownByPath = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var (key, (label, isGroup, files)) in bySession)
        {
            var legacyLabel = ExpandLegacyLabel(label, isGroup);
            var legacyPath = Path.Combine(coreDir, FirestormFileNames.SafeFileName(legacyLabel) + ".txt");
            var matchedPaths = coreByMatch.TryGetValue(key, out var mp) ? mp : [];

            // Always consolidate onto the canonical legacy-expanded name: all
            // matched variant files are merged into it and then removed, so a
            // conversation ends up with exactly one core file.
            var corePath = legacyPath;

            if (!existingByPath.TryGetValue(corePath, out var existing))
            {
                // Union of every existing variant file for this conversation
                // (dedupe by timestamp+normalized body, first wins).
                existing = [];
                var seen = new HashSet<string>();
                foreach (var p in matchedPaths)
                {
                    List<(DateTime Timestamp, string Text)> parsed;
                    try { parsed = ParseMessages(File.ReadAllLines(p, Encoding.UTF8)); }
                    catch { continue; }
                    foreach (var msg in parsed)
                    {
                        if (seen.Add(DedupeKey(msg.Timestamp, msg.Text)))
                            existing.Add(msg);
                    }
                }
                existingByPath[corePath] = existing;
                knownByPath[corePath] = seen;
            }
            var known = knownByPath[corePath];

            var fresh = new List<(DateTime Timestamp, string Text)>();
            foreach (var file in files)
            {
                string[] lines;
                try { lines = File.ReadAllLines(file, Encoding.UTF8); }
                catch { continue; }

                foreach (var msg in ParseMessages(lines))
                {
                    considered++;
                    if (known.Add(DedupeKey(msg.Timestamp, msg.Text)))
                        fresh.Add(msg);
                }
            }

            var migrating = !matchedPaths.Contains(corePath);
            if (fresh.Count == 0 && !migrating) continue;

            var merged = existing.Concat(fresh).OrderBy(m => m.Timestamp).ToList();
            RewriteCoreFile(corePath, merged);
            existingByPath[corePath] = merged;
            added += fresh.Count;

            // Remove variant files merged into the canonical target above.
            foreach (var p in matchedPaths)
            {
                if (p != corePath)
                {
                    try { File.Delete(p); } catch { }
                }
            }
            coreByMatch[key] = [corePath];
        }

        return new ImportResult(bySession.Count, filesRead, considered, added);
    }

    /// <summary>
    /// Firestorm personal files are named by legacy username: dotless accounts
    /// have no space ("AlfonsoAV.txt") and underscored ones use '_'
    /// ("john_doe"), while Veles session labels use the legacy display name
    /// ("AlfonsoAV Resident", "John Doe"). Expand the label accordingly for
    /// personal sessions (never for groups or the nearby "chat" session).
    /// </summary>
    private static string ExpandLegacyLabel(string label, bool isGroup)
    {
        if (isGroup || string.Equals(label, "chat", StringComparison.OrdinalIgnoreCase))
            return label;
        var expanded = label.Replace('_', ' ');
        return expanded.Contains(' ') ? expanded : expanded + " Resident";
    }

    private static void RewriteCoreFile(string path, List<(DateTime Timestamp, string Text)> messages)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        foreach (var m in messages)
            sb.Append($"[{m.Timestamp:yyyy/MM/dd H:mm}] {m.Text}{'\n'}");

        var tmp = path + ".tmp-import";
        File.WriteAllText(tmp, sb.ToString(), Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Parses log lines (either viewer's format) into messages; continuation lines stay attached.</summary>
    public static List<(DateTime Timestamp, string Text)> ParseMessages(IEnumerable<string> lines)
    {
        var result = new List<(DateTime Timestamp, string Text)>();
        var currentTs = default(DateTime);
        StringBuilder? current = null;

        void Flush()
        {
            if (current != null)
                result.Add((currentTs, current.ToString()));
        }

        foreach (var raw in lines)
        {
            var m = LineRegex.Match(raw);
            if (m.Success &&
                DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd H:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts))
            {
                Flush();
                currentTs = ts;
                current = new StringBuilder(m.Groups[2].Value.Trim());
                continue;
            }

            current?.Append('\n').Append(raw);
        }

        Flush();
        return result;
    }

    private static string DedupeKey(DateTime timestamp, string text) =>
        $"{timestamp:yyyy-MM-dd HH:mm}|{NormalizeBody(text)}";

    /// <summary>
    /// Speaker-insensitive body used for deduping: Firestorm writes
    /// "Name (username): body" while Veles writes "Name: body", and emotes differ
    /// by a leading "* " — normalize those away so the same line logged by
    /// either viewer (or imported twice) collapses to one.
    /// </summary>
    public static string NormalizeBody(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("* ", StringComparison.Ordinal))
            t = t[2..].TrimStart();

        var speaker = SpeakerRegex.Match(t);
        if (speaker.Success)
            t = t[speaker.Length..];

        return t.Trim();
    }
}
