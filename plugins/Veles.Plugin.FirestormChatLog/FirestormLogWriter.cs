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
 * FOR A PARTICULAR PURPOSE. See the GNU Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Veles.Plugin.FirestormChatLog;

/// <summary>
/// Appends chat lines to Firestorm-layout log files:
/// <c>[yyyy/MM/dd HH:mm]  DisplayText</c> (24-hour zero-padded hour, two spaces —
/// matching files Firestorm itself writes). Failures are swallowed: logging must
/// never break the client (e.g. when the log drive is not mounted).
/// </summary>
public sealed class FirestormLogWriter
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string _accountDir;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _lastLineByPath = new();
    private readonly Dictionary<(string Label, bool IsGroup), (string Prefix, bool Monthly)> _prefixCache = new();

    public FirestormLogWriter(string accountDir) => _accountDir = accountDir;

    public string AccountDir => _accountDir;

    /// <summary>Nearby chat: appends to today's chat-YYYY-MM-DD.txt.</summary>
    public void WriteNearby(DateTime timestamp, string displayText)
    {
        var path = Path.Combine(_accountDir, $"chat-{timestamp:yyyy-MM-dd}.txt");
        Append(path, FormatLine(timestamp, displayText));
    }

    /// <summary>Personal or group IM: appends to the conversation's canonical Firestorm file.</summary>
    public void WriteSession(DateTime timestamp, string displayText, string sessionLabel, bool isGroup)
    {
        // An unresolved partner name falls back to a bare UUID upstream — never
        // create a log file named by UUID; the line is simply not mirrored.
        if (Guid.TryParse(sessionLabel, out _)) return;
        var path = ResolveSessionPath(timestamp, sessionLabel, isGroup);
        Append(path, FormatLine(timestamp, displayText));
    }

    public static string FormatLine(DateTime timestamp, string displayText) =>
        $"[{timestamp:yyyy/MM/dd HH:mm}]  {displayText}{'\n'}";

    private string ResolveSessionPath(DateTime timestamp, string sessionLabel, bool isGroup)
    {
        lock (_gate)
        {
            var key = (sessionLabel, isGroup);
            if (!_prefixCache.TryGetValue(key, out var resolved))
            {
                resolved = ResolvePrefix(sessionLabel, isGroup);
                _prefixCache[key] = resolved;
            }

            var fileName = resolved.Monthly
                ? $"{resolved.Prefix}-{timestamp:yyyy-MM}.txt"
                : $"{resolved.Prefix}.txt";
            return Path.Combine(_accountDir, fileName);
        }
    }

    /// <summary>
    /// Picks the existing file series for a conversation when there is one: a
    /// non-rotated file wins, otherwise the newest monthly prefix is reused so
    /// rotations continue seamlessly. New conversations start a single file
    /// (what current Firestorm does); groups get the " (group)" marker.
    /// </summary>
    private (string Prefix, bool Monthly) ResolvePrefix(string sessionLabel, bool isGroup)
    {
        string? newestMonthlyPrefix = null;

        if (Directory.Exists(_accountDir))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(_accountDir, "*.txt"))
                {
                    var fileName = Path.GetFileName(path);
                    if (FirestormFileNames.IsDailyChatFile(fileName)) continue;

                    var c = FirestormFileNames.Classify(fileName);
                    if (c.IsGroup != isGroup) continue;
                    if (!FirestormLogLocator.MatchesForConversation(c.SessionLabel, sessionLabel)) continue;

                    if (!c.IsMonthly)
                        return (c.Prefix, false);

                    if (newestMonthlyPrefix == null ||
                        string.Compare(fileName, newestMonthlyPrefix, StringComparison.Ordinal) > 0)
                    {
                        newestMonthlyPrefix = c.Prefix;
                    }
                }
            }
            catch { /* fall through to a fresh file name */ }
        }

        if (newestMonthlyPrefix != null)
            return (newestMonthlyPrefix, true);

        // New personal files follow Firestorm's legacy-username style: no trailing "Resident".
        var safe = FirestormFileNames.SafeFileName(
            isGroup ? sessionLabel : FirestormLogLocator.StripResidentSuffix(sessionLabel));
        return (isGroup ? safe + " (group)" : safe, false);
    }

    private void Append(string path, string line)
    {
        try
        {
            lock (_gate)
            {
                // The same outgoing line can arrive twice (ChatSent event and
                // simulator echo via ChatReceived): suppress an exact repeat
                // of the last line written to this file.
                if (_lastLineByPath.TryGetValue(path, out var last) && last == line)
                    return;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(path, line, Utf8NoBom);
                _lastLineByPath[path] = line;
            }
        }
        catch { /* logging must never break the client */ }
    }
}
