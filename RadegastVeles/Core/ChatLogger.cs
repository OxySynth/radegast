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
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Radegast.Veles.ViewModels;

namespace Radegast.Veles.Core;

/// <summary>
/// Writes chat and IM lines to per-avatar log files under %APPDATA%\RadegastVeles\{AvatarName}\.
/// Each session (nearby chat → chat.txt, or IM partner/group name → {name}.txt) has its own file.
/// Lines are written on a background thread so the UI is never blocked.
/// Format: [yyyy/MM/dd H:mm] DisplayText
/// </summary>
public sealed class ChatLogger : IDisposable
{
    private static readonly Regex LineRegex = new(
        @"^\[(\d{4}/\d{2}/\d{2} \d+:\d{2})\] (.+)$",
        RegexOptions.Compiled);

    private readonly BlockingCollection<(string path, string line)> _queue =
        new BlockingCollection<(string, string)>(new ConcurrentQueue<(string, string)>());

    private readonly Thread _worker;
    private volatile bool _disposed;

    // Message lines this instance has appended to each log file. They sit at the end of
    // the file and are already on screen as live messages, so history reads skip past them.
    private readonly ConcurrentDictionary<string, int> _linesWrittenThisSession = new();

    // Parsed-message cache per log file, validated by (length, last-write ticks).
    // Without it every 50-line history chunk re-reads and re-scans the whole file,
    // which is O(n²) on long-lived logs and made scrolling through imported
    // Firestorm history (100k+ lines) effectively hang the UI.
    private sealed record CachedLog(long Length, long LastWriteTicks, List<(DateTime Timestamp, string Text)> Messages);
    private readonly ConcurrentDictionary<string, CachedLog> _historyCache = new();

    /// <summary>
    /// When set, overrides the default base directory (%APPDATA%\RadegastVeles).
    /// Changes take effect on the next call to <see cref="Log"/>.
    /// </summary>
    public string? BaseDirectory { get; set; }

    /// <summary>When false, <see cref="Log"/> silently discards all lines.</summary>
    public bool IsEnabled { get; set; } = true;

    private static readonly string DefaultBase = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RadegastVeles");

    public ChatLogger()
    {
        _worker = new Thread(ProcessQueue)
        {
            IsBackground = true,
            Name = "VelesChatLogger"
        };
        _worker.Start();
    }

    private string ResolveLogPath(string avatarName, string sessionName)
    {
        var root = string.IsNullOrWhiteSpace(BaseDirectory) ? DefaultBase : BaseDirectory;
        var dir  = Path.Combine(root, RadegastInstance.SafeFileName(avatarName));
        var exact = Path.Combine(dir, RadegastInstance.SafeFileName(sessionName) + ".txt");
        if (File.Exists(exact)) return exact;

        // Fallback for imported logs whose file name differs from the live
        // session label only in case/spacing/underscores or a trailing
        // "Resident" (Firestorm names files by legacy username, e.g.
        // "AlfonsoAV.txt" for the session "AlfonsoAV Resident", or group
        // names that differ slightly) -- same normalization the Firestorm
        // importer uses. Longest matching file wins; exact name is still
        // returned when nothing matches (so new files are created as before).
        try
        {
            if (Directory.Exists(dir))
            {
                var key = NormalizeSessionKey(sessionName);
                string? best = null;
                long bestLength = -1;
                foreach (var candidate in Directory.EnumerateFiles(dir, "*.txt"))
                {
                    if (NormalizeSessionKey(Path.GetFileNameWithoutExtension(candidate)) != key)
                        continue;
                    var length = new FileInfo(candidate).Length;
                    if (length > bestLength)
                    {
                        bestLength = length;
                        best = candidate;
                    }
                }
                if (best != null) return best;
            }
        }
        catch { /* fall back to the exact path */ }

        return exact;
    }

    /// <summary>Lowercase, drop non-alphanumerics, and drop a trailing "resident".</summary>
    private static string NormalizeSessionKey(string name)
    {
        var chars = name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray();
        var key = new string(chars);
        return key.EndsWith("resident", StringComparison.Ordinal)
            ? key[..^"resident".Length]
            : key;
    }

    /// <summary>
    /// Queues a chat line for writing.
    /// </summary>
    /// <param name="avatarName">The logged-in avatar's full name (used as sub-directory).</param>
    /// <param name="sessionName">"chat" for nearby, or the partner/group name for IMs.</param>
    /// <param name="timestamp">When the message was received/sent.</param>
    /// <param name="displayText">
    /// Already-formatted text, e.g. "Igor Linden: howdy" or "* Igor Linden waves".
    /// </param>
    public void Log(string avatarName, string sessionName, DateTime timestamp, string displayText)
    {
        if (!IsEnabled || _disposed || string.IsNullOrWhiteSpace(avatarName)) return;

        var path = ResolveLogPath(avatarName, sessionName);
        var line = $"[{timestamp:yyyy/MM/dd H:mm}] {displayText}{Environment.NewLine}";

        try { _queue.Add((path, line)); }
        catch { /* disposed — discard */ }
    }

    /// <summary>
    /// Reads up to <paramref name="take"/> history lines from the log file, counting back
    /// from where the file ended when this session started and skipping the last
    /// <paramref name="skip"/> of those lines (already loaded).
    /// Returns them in chronological order (oldest first) as history <see cref="ChatLine"/> objects.
    /// </summary>
    public IReadOnlyList<ChatLine> ReadHistoryChunk(
        string avatarName, string sessionName, int skip, int take, out bool hasMore)
    {
        hasMore = false;
        var result = new List<ChatLine>();
        if (string.IsNullOrWhiteSpace(avatarName)) return result;

        var path = ResolveLogPath(avatarName, sessionName);
        if (!File.Exists(path)) return result;

        List<(DateTime Timestamp, string Text)> messages;
        try
        {
            var info = new FileInfo(path);
            info.Refresh();
            var length = info.Length;
            var ticks = info.LastWriteTimeUtc.Ticks;
            if (_historyCache.TryGetValue(path, out var cached) &&
                cached.Length == length && cached.LastWriteTicks == ticks)
            {
                messages = cached.Messages;
            }
            else
            {
                messages = ParseMessages(File.ReadAllLines(path, System.Text.Encoding.UTF8));
                _historyCache[path] = new CachedLog(length, ticks, messages);
            }
        }
        catch { return result; }

        // Skip the last `skip` messages (plus any this session appended live,
        // which are already on screen), then take `take` before those. Only
        // messages are counted, here and in the caller's offset.
        skip += _linesWrittenThisSession.GetValueOrDefault(path);
        var end = Math.Max(0, messages.Count - skip);
        var start = Math.Max(0, end - take);
        for (var i = start; i < end; i++)
            result.Add(new ChatLine(messages[i].Timestamp, string.Empty, messages[i].Text, ChatLineType.History));
        hasMore = start > 0;
        return result;
    }

    /// <summary>
    /// Parses a whole log file top-down into messages. A line that does not start
    /// a message continues the message above it; blank continuation lines at the
    /// end of a message are dropped.
    /// </summary>
    private static List<(DateTime Timestamp, string Text)> ParseMessages(IEnumerable<string> lines)
    {
        var result = new List<(DateTime Timestamp, string Text)>();
        var currentTs = default(DateTime);
        List<string>? current = null;

        void Flush()
        {
            if (current == null) return;
            var end = current.Count;
            while (end > 1 && string.IsNullOrWhiteSpace(current[end - 1])) end--;
            result.Add((currentTs, string.Join("\n", current.Take(end))));
            current = null;
        }

        foreach (var raw in lines)
        {
            if (TryParseLine(raw, out var ts, out var text))
            {
                Flush();
                currentTs = ts;
                current = [text];
            }
            else
            {
                current?.Add(raw);
            }
        }
        Flush();
        return result;
    }

    private void ProcessQueue()
    {
        foreach (var (path, line) in _queue.GetConsumingEnumerable())
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.AppendAllText(path, line, System.Text.Encoding.UTF8);
                int written = CountMessageLines(line);
                _linesWrittenThisSession.AddOrUpdate(path, written, (_, n) => n + written);
            }
            catch { }
        }
    }

    private static bool TryParseLine(string raw, out DateTime timestamp, out string text)
    {
        timestamp = default;
        text = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var m = LineRegex.Match(raw);
        if (!m.Success) return false;
        if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd H:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp))
            return false;
        text = m.Groups[2].Value;
        return true;
    }

    private static int CountMessageLines(string text)
    {
        int count = 0;
        foreach (var part in text.Split('\n'))
            if (TryParseLine(part.TrimEnd('\r'), out _, out _)) count++;
        return count;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _worker.Join(TimeSpan.FromSeconds(5));
    }
}
