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

namespace Radegast.Veles.Core;

/// <summary>Which caret/edit key a <see cref="CaretEcho.GetUtterance"/> call is echoing.</summary>
public enum CaretKey { Left, Right, CtrlLeft, CtrlRight, Home, End, Up, Down, Backspace, Delete }

/// <summary>
/// Pure caret-echo logic for issue #227's interim workaround: Avalonia 12.2's
/// TextBoxAutomationPeer has no TextPattern/ITextProvider, so a screen reader cannot
/// arrow through a Veles text box itself. Veles therefore computes what to speak from
/// the PRE-edit text/caret (the tunnel-phase KeyDown handler in App passes the state
/// before the TextBox processes the key) and speaks the RESULTING caret position's
/// character, word or line. No Avalonia types here, so this stays unit-testable headlessly.
/// </summary>
public static class CaretEcho
{
    /// <summary>
    /// Screen-reader-friendly name for a single character: punctuation is named explicitly
    /// ("comma", "period", "dash"...) and uppercase letters become "cap X", because backends
    /// such as prism/NVDA read a lone punctuation character unreliably (or not at all).
    /// </summary>
    public static string DescribeChar(char c) => c switch
    {
        ' ' => "space",
        '\t' => "tab",
        '\n' => "new line",
        '\r' => "carriage return",
        ',' => "comma",
        '.' => "period",
        '-' => "dash",
        '_' => "underscore",
        '\'' => "single quote",
        '"' => "double quote",
        '(' => "left paren",
        ')' => "right paren",
        '[' => "left bracket",
        ']' => "right bracket",
        '{' => "left brace",
        '}' => "right brace",
        ':' => "colon",
        ';' => "semicolon",
        '!' => "exclamation",
        '?' => "question",
        '/' => "slash",
        '\\' => "backslash",
        '|' => "vertical bar",
        '@' => "at sign",
        '#' => "hash",
        '$' => "dollar sign",
        '%' => "percent",
        '^' => "caret",
        '&' => "ampersand",
        '*' => "asterisk",
        '+' => "plus",
        '=' => "equals",
        '<' => "less than",
        '>' => "greater than",
        '`' => "backtick",
        '~' => "tilde",
        _ => DescribeOther(c),
    };

    private static string DescribeOther(char c)
    {
        if (char.IsUpper(c)) return $"cap {char.ToLowerInvariant(c)}";
        if (char.IsLetterOrDigit(c)) return c.ToString();
        if (char.IsWhiteSpace(c)) return "space";
        if (char.IsControl(c)) return "control character";
        return c.ToString();
    }

    /// <summary>
    /// The utterance to speak for <paramref name="key"/>, given the PRE-edit
    /// <paramref name="text"/>/<paramref name="caretIndex"/>/<paramref name="selectionStart"/>/
    /// <paramref name="selectionLength"/> snapshot. Returns null when the key is a no-operation
    /// that should stay silent (Backspace at the start, Delete at the end, Up/Down with no line
    /// that way, or Up/Down in a single-line box).
    /// </summary>
    public static string? GetUtterance(string? text, int caretIndex, int selectionStart,
        int selectionLength, CaretKey key, bool isMultiLine)
    {
        text ??= string.Empty;
        int len = text.Length;
        int caret = Math.Clamp(caretIndex, 0, len);
        int selStart = Math.Clamp(selectionStart, 0, len);
        int selLen = Math.Clamp(selectionLength, 0, len - selStart);
        int selEnd = selStart + selLen;

        return key switch
        {
            // Character at the RESULTING caret; a selection collapses to its start/end.
            CaretKey.Left => DescribeAt(text, selLen > 0 ? selStart : Math.Max(0, caret - 1)),
            CaretKey.Right => DescribeAt(text, selLen > 0 ? selEnd : Math.Min(len, caret + 1)),
            CaretKey.CtrlLeft => WordBefore(text, caret),
            CaretKey.CtrlRight => WordAfter(text, caret),
            CaretKey.Home => DescribeAt(text, LineStart(text, caret)),
            CaretKey.End => DescribeAt(text, LineEnd(text, caret)),
            CaretKey.Up => isMultiLine ? LineUtterance(text, caret, up: true) : null,
            CaretKey.Down => isMultiLine ? LineUtterance(text, caret, up: false) : null,
            // The character the edit removes, read from the pre-edit text.
            CaretKey.Backspace => selLen > 0 ? DescribeChar(text[selStart])
                : caret > 0 ? DescribeChar(text[caret - 1]) : null,
            CaretKey.Delete => selLen > 0 ? DescribeChar(text[selStart])
                : caret < len ? DescribeChar(text[caret]) : null,
            _ => null,
        };
    }

    private static string DescribeAt(string text, int index)
        => index >= 0 && index < text.Length ? DescribeChar(text[index]) : "blank";

    private static bool IsWordChar(char c)
        => char.IsLetterOrDigit(c) || c == '_' || c == '\'';

    /// <summary>Ctrl+Right: skip the word at the caret (if any) and following non-word
    /// characters, then speak the whole word at the destination.</summary>
    private static string WordAfter(string text, int caret)
    {
        int len = text.Length;
        int i = caret;
        while (i < len && IsWordChar(text[i])) i++;
        while (i < len && !IsWordChar(text[i])) i++;
        if (i >= len) return "blank";

        int start = i;
        while (i < len && IsWordChar(text[i])) i++;
        return text[start..i];
    }

    /// <summary>Ctrl+Left: step back over non-word characters and then the whole word,
    /// landing on that word's start, and speak the whole word there. Caret inside a word
    /// therefore speaks that word.</summary>
    private static string WordBefore(string text, int caret)
    {
        int len = text.Length;
        int i = caret;
        while (i > 0 && !IsWordChar(text[i - 1])) i--;
        while (i > 0 && IsWordChar(text[i - 1])) i--;
        if (i >= caret || i >= len || !IsWordChar(text[i])) return "blank";

        int end = i;
        while (end < len && IsWordChar(text[end])) end++;
        return text[i..end];
    }

    private static int LineStart(string text, int caret)
    {
        int i = Math.Clamp(caret, 0, text.Length);
        while (i > 0 && text[i - 1] != '\n') i--;
        return i;
    }

    private static int LineEnd(string text, int caret)
    {
        int i = Math.Clamp(caret, 0, text.Length);
        while (i < text.Length && text[i] != '\n'
               && !(text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n'))
            i++;
        return i;
    }

    /// <summary>The destination line for Up/Down, trimmed. Null when there is no line
    /// that way (caret already on the first/last line); "blank" for an empty destination line.</summary>
    private static string? LineUtterance(string text, int caret, bool up)
    {
        int destStart, destEnd;
        if (up)
        {
            int start = LineStart(text, caret);
            if (start == 0) return null;
            destEnd = start - 1; // the '\n' terminating the line above
            if (destEnd > 0 && text[destEnd - 1] == '\r') destEnd--;
            destStart = LineStart(text, destEnd);
        }
        else
        {
            int end = LineEnd(text, caret);
            if (end >= text.Length) return null;
            int nl = text.IndexOf('\n', end);
            if (nl < 0) return null;
            destStart = nl + 1;
            destEnd = LineEnd(text, destStart);
        }

        string line = text[destStart..destEnd].Trim();
        return line.Length > 0 ? line : "blank";
    }
}
