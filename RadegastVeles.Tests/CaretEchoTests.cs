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

using NUnit.Framework;
using Radegast.Veles.Core;

namespace Radegast.Veles.Tests;

/// <summary>Issue #227 interim caret echo: pure logic only, no UI.</summary>
[TestFixture]
public class CaretEchoTests
{
    private static string? Echo(string? text, int caret, CaretKey key, bool multiLine = false,
        int selStart = 0, int selLen = 0)
        => CaretEcho.GetUtterance(text, caret, selStart, selLen, key, multiLine);

    [TestCase('a', "a")]
    [TestCase('z', "z")]
    [TestCase('B', "cap b")]
    [TestCase('Z', "cap z")]
    [TestCase('5', "5")]
    [TestCase(' ', "space")]
    [TestCase('\t', "tab")]
    [TestCase('\n', "new line")]
    [TestCase('\r', "carriage return")]
    [TestCase(',', "comma")]
    [TestCase('.', "period")]
    [TestCase('-', "dash")]
    [TestCase('_', "underscore")]
    [TestCase('\'', "single quote")]
    [TestCase('"', "double quote")]
    [TestCase('(', "left paren")]
    [TestCase(')', "right paren")]
    [TestCase('[', "left bracket")]
    [TestCase(']', "right bracket")]
    [TestCase('{', "left brace")]
    [TestCase('}', "right brace")]
    [TestCase(':', "colon")]
    [TestCase(';', "semicolon")]
    [TestCase('!', "exclamation")]
    [TestCase('?', "question")]
    [TestCase('/', "slash")]
    [TestCase('\\', "backslash")]
    [TestCase('|', "vertical bar")]
    [TestCase('@', "at sign")]
    [TestCase('#', "hash")]
    [TestCase('$', "dollar sign")]
    [TestCase('%', "percent")]
    [TestCase('^', "caret")]
    [TestCase('&', "ampersand")]
    [TestCase('*', "asterisk")]
    [TestCase('+', "plus")]
    [TestCase('=', "equals")]
    [TestCase('<', "less than")]
    [TestCase('>', "greater than")]
    [TestCase('`', "backtick")]
    [TestCase('~', "tilde")]
    public void DescribeChar_NamesCharacters(char c, string expected)
    {
        Assert.That(CaretEcho.DescribeChar(c), Is.EqualTo(expected));
    }

    [Test]
    public void Left_SpeaksCharacterAtResultingCaret()
    {
        Assert.That(Echo("abc", 1, CaretKey.Left), Is.EqualTo("a"));
        Assert.That(Echo("abc", 0, CaretKey.Left), Is.EqualTo("a")); // already at start: stays
        Assert.That(Echo("Ab", 1, CaretKey.Left), Is.EqualTo("cap a"));
        Assert.That(Echo("a,c", 2, CaretKey.Left), Is.EqualTo("comma"));
    }

    [Test]
    public void Right_SpeaksCharacterAtResultingCaret()
    {
        Assert.That(Echo("abc", 0, CaretKey.Right), Is.EqualTo("b"));
        Assert.That(Echo("abc", 1, CaretKey.Right), Is.EqualTo("c"));
        Assert.That(Echo("abc", 2, CaretKey.Right), Is.EqualTo("blank")); // lands at end
        Assert.That(Echo("abc", 3, CaretKey.Right), Is.EqualTo("blank")); // already at end
    }

    [Test]
    public void Arrows_OnEmptyText_SpeakBlank()
    {
        Assert.That(Echo("", 0, CaretKey.Left), Is.EqualTo("blank"));
        Assert.That(Echo("", 0, CaretKey.Right), Is.EqualTo("blank"));
        Assert.That(Echo(null, 0, CaretKey.Right), Is.EqualTo("blank"));
    }

    [Test]
    public void Arrows_WithSelection_CollapseToSelectionEnds()
    {
        // "hello world" with "world" selected.
        Assert.That(Echo("hello world", 11, CaretKey.Left, selStart: 6, selLen: 5), Is.EqualTo("w"));
        Assert.That(Echo("hello world", 6, CaretKey.Right, selStart: 6, selLen: 5), Is.EqualTo("blank"));
    }

    [Test]
    public void Caret_IsClampedToTextBounds()
    {
        Assert.That(Echo("ab", 99, CaretKey.Right), Is.EqualTo("blank"));
        Assert.That(Echo("ab", -5, CaretKey.Left), Is.EqualTo("a"));
    }

    [Test]
    public void CtrlRight_SpeaksWordAfterCaret()
    {
        const string text = "hello world";
        Assert.That(Echo(text, 0, CaretKey.CtrlRight), Is.EqualTo("world"));
        Assert.That(Echo(text, 2, CaretKey.CtrlRight), Is.EqualTo("world")); // inside "hello"
        Assert.That(Echo(text, 5, CaretKey.CtrlRight), Is.EqualTo("world")); // on the space
        Assert.That(Echo(text, 6, CaretKey.CtrlRight), Is.EqualTo("blank")); // at "world", none after
        Assert.That(Echo(text, 11, CaretKey.CtrlRight), Is.EqualTo("blank"));
    }

    [Test]
    public void CtrlRight_SkipsPunctuationRuns()
    {
        Assert.That(Echo("hello,  world!", 5, CaretKey.CtrlRight), Is.EqualTo("world"));
        Assert.That(Echo("don't stop", 0, CaretKey.CtrlRight), Is.EqualTo("stop")); // apostrophe keeps word whole
    }

    [Test]
    public void CtrlLeft_SpeaksWordBeforeCaret()
    {
        const string text = "hello world";
        Assert.That(Echo(text, 11, CaretKey.CtrlLeft), Is.EqualTo("world"));
        Assert.That(Echo(text, 8, CaretKey.CtrlLeft), Is.EqualTo("world")); // inside "world"
        Assert.That(Echo(text, 6, CaretKey.CtrlLeft), Is.EqualTo("hello")); // at "world" start
        Assert.That(Echo(text, 0, CaretKey.CtrlLeft), Is.EqualTo("blank"));
    }

    [Test]
    public void CtrlLeft_SkipsWhitespaceAndPunctuation()
    {
        Assert.That(Echo("hello   ", 8, CaretKey.CtrlLeft), Is.EqualTo("hello"));
        Assert.That(Echo("hi,there", 8, CaretKey.CtrlLeft), Is.EqualTo("there"));
        Assert.That(Echo("hi,there", 3, CaretKey.CtrlLeft), Is.EqualTo("hi"));
        Assert.That(Echo("...abc", 3, CaretKey.CtrlLeft), Is.EqualTo("blank")); // no word before
    }

    [Test]
    public void Home_SpeaksFirstCharacterOfLine()
    {
        Assert.That(Echo("abc def", 5, CaretKey.Home), Is.EqualTo("a"));
        Assert.That(Echo("one\ntwo", 5, CaretKey.Home, multiLine: true), Is.EqualTo("t"));
        Assert.That(Echo("", 0, CaretKey.Home), Is.EqualTo("blank"));
    }

    [Test]
    public void End_SpeaksCharacterAtLineEnd()
    {
        Assert.That(Echo("abc", 0, CaretKey.End), Is.EqualTo("blank")); // caret lands at end of text
        Assert.That(Echo("", 0, CaretKey.End), Is.EqualTo("blank"));
        Assert.That(Echo("one\ntwo", 1, CaretKey.End, multiLine: true), Is.EqualTo("new line"));
        Assert.That(Echo("one\ntwo", 4, CaretKey.End, multiLine: true), Is.EqualTo("blank"));
    }

    [Test]
    public void Backspace_SpeaksRemovedCharacter()
    {
        Assert.That(Echo("abc", 1, CaretKey.Backspace), Is.EqualTo("a"));
        Assert.That(Echo("a,c", 2, CaretKey.Backspace), Is.EqualTo("comma"));
        Assert.That(Echo("Ab", 1, CaretKey.Backspace), Is.EqualTo("cap a"));
        Assert.That(Echo("abc", 0, CaretKey.Backspace), Is.Null); // nothing to remove
    }

    [Test]
    public void Delete_SpeaksRemovedCharacter()
    {
        Assert.That(Echo("abc", 1, CaretKey.Delete), Is.EqualTo("b"));
        Assert.That(Echo("abc", 3, CaretKey.Delete), Is.Null); // nothing to remove
    }

    [Test]
    public void Edits_WithSelection_SpeakFirstRemovedCharacter()
    {
        Assert.That(Echo("hello", 4, CaretKey.Backspace, selStart: 1, selLen: 3), Is.EqualTo("e"));
        Assert.That(Echo("hello", 1, CaretKey.Delete, selStart: 1, selLen: 3), Is.EqualTo("e"));
    }

    [Test]
    public void UpDown_SpeakDestinationLine()
    {
        const string text = "one\ntwo\nthree"; // line 2 starts at index 4
        Assert.That(Echo(text, 5, CaretKey.Up, multiLine: true), Is.EqualTo("one"));
        Assert.That(Echo(text, 5, CaretKey.Down, multiLine: true), Is.EqualTo("three"));
    }

    [Test]
    public void UpDown_TrimDestinationLine()
    {
        Assert.That(Echo("top\n  padded  ", 1, CaretKey.Down, multiLine: true), Is.EqualTo("padded"));
        Assert.That(Echo("  padded  \ntop", 12, CaretKey.Up, multiLine: true), Is.EqualTo("padded"));
    }

    [Test]
    public void UpDown_AtEdgeLine_StaySilent()
    {
        const string text = "one\ntwo";
        Assert.That(Echo(text, 1, CaretKey.Up, multiLine: true), Is.Null);
        Assert.That(Echo(text, 5, CaretKey.Down, multiLine: true), Is.Null);
    }

    [Test]
    public void UpDown_OntoEmptyLine_SpeakBlank()
    {
        Assert.That(Echo("a\n\nb", 0, CaretKey.Down, multiLine: true), Is.EqualTo("blank"));
    }

    [Test]
    public void UpDown_InSingleLineBox_StaySilent()
    {
        Assert.That(Echo("abc", 1, CaretKey.Up), Is.Null);
        Assert.That(Echo("abc", 1, CaretKey.Down), Is.Null);
    }
}
