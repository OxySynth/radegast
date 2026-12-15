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
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using LibreMetaverse;
using NUnit.Framework;
using Radegast.Veles.Core;

namespace Radegast.Veles.Tests;

[TestFixture]
public class LegacyCommandsTests
{
    [Test]
    public void DescribeHeading_EastNorthWestSouth()
    {
        var from = new Vector3(128f, 128f, 32f);

        Assert.That(LegacyCommands.DescribeHeading(from, from + new Vector3(10f, 0f, 0f)), Is.EqualTo("East"));
        Assert.That(LegacyCommands.DescribeHeading(from, from + new Vector3(0f, 10f, 0f)), Is.EqualTo("North"));
        Assert.That(LegacyCommands.DescribeHeading(from, from + new Vector3(-10f, 0f, 0f)), Is.EqualTo("West"));
        Assert.That(LegacyCommands.DescribeHeading(from, from + new Vector3(0f, -10f, 0f)), Is.EqualTo("South"));
    }

    [Test]
    public void DescribeHeading_CoincidentPositions()
    {
        var p = new Vector3(1f, 2f, 3f);
        Assert.That(LegacyCommands.DescribeHeading(p, p), Is.EqualTo("right here"));
    }

    [Test]
    public void TryParseXyz_XyOnlyKeepsCurrentZ()
    {
        Assert.That(LegacyCommands.TryParseXyz("128,128", new Vector3(0f, 0f, 42f), out var result), Is.True);
        Assert.That(result, Is.EqualTo(new Vector3(128f, 128f, 42f)));
    }

    [Test]
    public void TryParseXyz_Xyz()
    {
        Assert.That(LegacyCommands.TryParseXyz("32,32,128", new Vector3(0f, 0f, 42f), out var result), Is.True);
        Assert.That(result, Is.EqualTo(new Vector3(32f, 32f, 128f)));
    }

    [Test]
    public void TryParseXyz_SpacesAroundCommas()
    {
        Assert.That(LegacyCommands.TryParseXyz("32, 32, 128", new Vector3(0f, 0f, 42f), out var result), Is.True);
        Assert.That(result, Is.EqualTo(new Vector3(32f, 32f, 128f)));
    }

    [Test]
    public void TryParseXyz_RejectsSingleCoordinate()
    {
        Assert.That(LegacyCommands.TryParseXyz("128", Vector3.Zero, out _), Is.False);
        Assert.That(LegacyCommands.TryParseXyz("", Vector3.Zero, out _), Is.False);
    }
}
