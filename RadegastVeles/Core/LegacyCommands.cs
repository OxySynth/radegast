/**
 * Radegast Metaverse Client
 * Copyright(c) 2009-2014, Radegast Development Team
 * Copyright(c) 2016-2026, Sjofn, LLC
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
 * along with this program.If not, see<https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using LibreMetaverse;
using Radegast.Commands;

namespace Radegast.Veles.Core;

/// <summary>
/// Veles ports of the Legacy (WinForms) chat commands that were registered in
/// the Legacy client by scanning its own executable
/// (<c>Radegast/Core/Commands/*.cs</c>). Shared Core only registers
/// <c>//help</c>/<c>//status</c>, and the Veles plugin loader deliberately
/// blacklists <c>RadegastVeles.dll</c>, so without this registration every
/// <c>//follow</c>/<c>//go</c>/… typed in Veles chat was sent to the
/// simulator as literal chat instead of executing.
///
/// The implementations mirror the Legacy commands, replacing their
/// ChatConsole/ObjectsConsole lookups with the simulator's live
/// <see cref="Simulator.ObjectsAvatars"/>/<see cref="Simulator.ObjectsPrimitives"/>
/// dictionaries and <see cref="StateManager"/> (shared with Legacy).
/// </summary>
internal static class LegacyCommands
{
    public static void Register(IRadegastInstance instance)
    {
        instance.CommandsManager.AddCmd("follow", "Follows a person", "follow (person name|stop)",
            (name, args, wl) => Follow(instance, args, wl));
        instance.CommandsManager.AddCmd("go", "Moves avatar",
            "go [tp] (distance|xyz|object|person|help) [additional args] (type \"//go help\" for full usage)",
            (name, args, wl) => Go(instance, args, wl));
        instance.CommandsManager.AddCmd("face", "Changes the direction",
            "face (direction|heading|object|person|help) [additional args] (type \"//face help\" for full usage)",
            (name, args, wl) => Face(instance, args, wl));
        instance.CommandsManager.AddCmd("find", "Finds nearby person or object", "find (object|person) name",
            (name, args, wl) => Find(instance, args, wl));
        instance.CommandsManager.AddCmd("sit", "Sits on an object or on the ground", "sit (object name|ground)",
            (name, args, wl) => Sit(instance, args, wl));
        instance.CommandsManager.AddCmd("unsit", "Unsits if seated", "unsit",
            (name, args, wl) =>
            {
                instance.State.SetSitting(false, UUID.Zero);
                wl("Stood up");
            });
        instance.CommandsManager.AddCmd("tp", "Teleport to a named landmark from the \"Radegast Landmarks\" inventory folder",
            "tp (list|landmark name|landmark number|help) (type \"//tp help\" for full usage)",
            (name, args, wl) => Tp(instance, args, wl));
        instance.CommandsManager.AddCmd("siminfo", "Prints out available information about the current region", "siminfo",
            (name, args, wl) => SimInfo(instance, wl));
        instance.CommandsManager.AddCmd("pause", "pauses command script execution", "pause [seconds]",
            (name, args, wl) => Pause(args, wl));
    }

    // ── shared lookups ────────────────────────────────────────────────

    /// <summary>Avatars currently known to the simulator (Legacy used the chat radar list).</summary>
    private static IEnumerable<UUID> KnownAvatars(IRadegastInstance instance)
    {
        var sim = instance.Client?.Network?.CurrentSim;
        if (sim == null) yield break;
        foreach (var av in sim.ObjectsAvatars.Values)
        {
            if (av?.ID != null && av.ID != UUID.Zero)
                yield return av.ID;
        }
    }

    private static UUID FindPerson(IRadegastInstance instance, string namePrefix)
    {
        foreach (var id in KnownAvatars(instance))
        {
            if (instance.Names.Get(id).StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return UUID.Zero;
    }

    private static Primitive? FindObject(IRadegastInstance instance, string nameContains)
    {
        var sim = instance.Client?.Network?.CurrentSim;
        if (sim == null) return null;
        var myPos = instance.Client.Self.SimPosition;
        return sim.ObjectsPrimitives.Values
            .Where(p => p?.Properties != null &&
                        p.Properties.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0)
            .OrderBy(p => Vector3.Distance(myPos, p.Position))
            .FirstOrDefault();
    }

    /// <summary>Our position, adjusted for sitting on a prim (same adjustment Legacy's //find used).</summary>
    private static Vector3 MyPosition(IRadegastInstance instance)
    {
        var client = instance.Client;
        var myPos = client.Self.RelativePosition;
        var sim = client.Network.CurrentSim;
        if (sim != null && client.Self.SittingOn != 0 &&
            sim.ObjectsPrimitives.TryGetValue(client.Self.SittingOn, out var seat) && seat != null)
        {
            myPos = seat.Position + myPos;
        }
        return myPos;
    }

    /// <summary>Compass heading from <paramref name="from"/> toward <paramref name="to"/>.</summary>
    internal static string DescribeHeading(Vector3 from, Vector3 to)
    {
        if (Vector3.Distance(from, to) < 0.01f) return "right here";

        // Legacy used RotationBetween(UnitX, dir) + RotToEuler, which reports
        // "East" for a due-west target (the 180-degree rotation axis is
        // ambiguous). Atan2(dy, dx) matches KnownHeadings' degree convention
        // (E=0, N=90) for every direction, including due west.
        double degrees = Math.Atan2(to.Y - from.Y, to.X - from.X) * 57.2957795d;
        int facing = (int)Math.Round(degrees);
        if (facing < 0) facing += 360;
        return StateManager.ClosestKnownHeading(facing % 360).Name;
    }

    private static string DescribeElevation(Vector3 from, Vector3 to)
    {
        float elev = to.Z - from.Z;
        if (Math.Abs(elev) < 2f) return " at our level";
        return elev > 0 ? $", {elev:0} meters above our level" : $", {-elev:0} meters below our level";
    }

    /// <summary>Parses "x,y[,z]" (Legacy //go xyz). Z defaults to the current position's Z.</summary>
    internal static bool TryParseXyz(string args, Vector3 currentPos, out Vector3 result)
    {
        result = Vector3.Zero;
        var coords = Regex.Split(args.Trim(), @"\D+").Where(c => c.Length > 0).ToArray();
        if (coords.Length < 2) return false;
        if (!int.TryParse(coords[0], out int x) || !int.TryParse(coords[1], out int y)) return false;
        int z = coords.Length > 2 && int.TryParse(coords[2], out int parsedZ) ? parsedZ : (int)currentPos.Z;
        result = new Vector3(x, y, z);
        return true;
    }

    private static List<string> SplitArgs(string[] args)
        => new List<string>(Regex.Split(string.Join(" ", args).Trim(), @"\s+", RegexOptions.IgnoreCase))
            .Where(a => a.Length > 0).ToList();

    // ── follow ────────────────────────────────────────────────────────

    private static void Follow(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        if (cmdArgs.Length == 0)
        {
            wl(instance.State.FollowName == string.Empty
                ? $"Follow inactive, type {CommandsManager.CmdPrefix}follow person name, to start following them"
                : $"Following {instance.State.FollowName}");
            return;
        }

        string cmd = string.Join(" ", cmdArgs);
        if (cmd.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            instance.State.StopFollowing();
            wl("Following stopped");
            return;
        }

        var person = FindPerson(instance, cmd);
        if (person == UUID.Zero)
        {
            wl("Could not find {0}", cmd);
            return;
        }

        instance.State.Follow(instance.Names.Get(person), person);
        wl("Following {0}", instance.State.FollowName);
    }

    // ── go ────────────────────────────────────────────────────────────

    private static void Go(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        var args = SplitArgs(cmdArgs);
        if (args.Count == 0) { PrintUsage(wl, "go"); return; }

        bool useTP = false;
        if (args[0].Equals("tp", StringComparison.OrdinalIgnoreCase))
        {
            useTP = true;
            args.RemoveAt(0);
        }
        if (args.Count == 0) { PrintUsage(wl, "go"); return; }

        string subcmd = args[0];
        args.RemoveAt(0);

        // Distance mode: //go [tp] <meters> [compass]
        if (int.TryParse(subcmd, out int distance))
        {
            if (distance < 1) return;
            var heading = instance.Client!.Self.Movement.BodyRotation;
            KnownHeading? kh = null;
            if (args.Count > 0)
            {
                kh = StateManager.KnownHeadings.FirstOrDefault(h => h.ID.Equals(args[0], StringComparison.OrdinalIgnoreCase));
                if (kh != null) heading = kh.Heading;
            }

            var targetPos = instance.Client.Self.SimPosition + new Vector3(distance, 0f, 0f) * heading;
            instance.Client.Self.Movement.BodyRotation = instance.Client.Self.Movement.HeadRotation = heading;
            instance.Client.Self.Movement.Camera.LookAt(instance.Client.Self.SimPosition, targetPos);
            instance.Client.Self.Movement.SendUpdate(true);
            wl("Going {0} to {1:0},{2:0},{3:0}", kh == null ? string.Empty : kh.Name, targetPos.X, targetPos.Y, targetPos.Z);
            instance.State.MoveTo(targetPos, useTP);
            return;
        }

        if (subcmd.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            wl(@"Usage:

{0}go [tp] (distance|xyz|object|person|help) [additional args]
- tp is an optional parameter after go command. If specified use teleport instead of walking to reach the destination when parcel permits it.

Distance mode:
Specifies distance in meters to move with optional direction. If direction is not specified we move forward.
Examples:
{0}go 10 -- moves 10m forward
{0}go 15 e -- moves 15m to the east
{0}go tp 20 se -- teleports 20m to the southeast of our current position

XYZ mode:
Moves to X, Y and optionally Z coordinate
Examples:
{0}go xyz 128,128  -- walks toward the center of the sim, using our current elevation (Z)
{0}go tp xyz 32,32,128 -- teleports to position 32,32,128 within our current region

Object mode:
Moves towards a named object
Examples:
{0}go object desk chair -- walk toward the closest object whose name begins with ""desk chair""
{0}go tp object dance floor -- teleports to the closest object whose name begins with ""dance floor""

Person mode:
Moves toward a person
Examples:
{0}go person Alice -- walk toward the closest person whose name begins with Alice
{0}go tp person Bob -- teleports to the closest person whose name begins with Bob", CommandsManager.CmdPrefix);
            return;
        }

        if (args.Count == 0) { PrintUsage(wl, "go"); return; }
        string subarg = string.Join(" ", args);

        switch (subcmd.ToLowerInvariant())
        {
            case "xyz":
                if (!TryParseXyz(subarg, instance.Client!.Self.SimPosition, out var xyz))
                {
                    PrintUsage(wl, "go");
                    return;
                }
                wl("Going to {0:0},{1:0},{2:0}", xyz.X, xyz.Y, xyz.Z);
                instance.State.MoveTo(xyz, useTP);
                return;

            case "person":
            {
                var person = FindPerson(instance, subarg);
                if (person == UUID.Zero) { wl("Could not find {0}", subarg); return; }
                string pname = instance.Names.Get(person);
                if (!instance.State.TryFindAvatar(person, out var targetPos))
                {
                    wl("Could not locate {0}", pname);
                    return;
                }
                wl("Going to {3} at {0:0},{1:0},{2:0}", targetPos.X, targetPos.Y, targetPos.Z, pname);
                instance.State.MoveTo(targetPos, useTP);
                return;
            }

            case "object":
            {
                var target = FindObject(instance, subarg);
                if (target == null) { wl("Could not find '{0}' nearby", subarg); return; }
                wl("Going to object '{0}' at {1:0},{2:0},{3:0}", target.Properties!.Name, target.Position.X, target.Position.Y, target.Position.Z);
                instance.State.MoveTo(target.Position, useTP);
                return;
            }

            default:
                wl("Unrecognized go command {0}", subcmd);
                return;
        }
    }

    // ── face ──────────────────────────────────────────────────────────

    private static void Face(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        var args = SplitArgs(cmdArgs);
        if (args.Count == 0) { PrintUsage(wl, "face"); return; }

        string subcmd = args[0];
        args.RemoveAt(0);

        if (int.TryParse(subcmd, out int heading))
        {
            var rad = 0.0174532925d * heading;
            instance.Client!.Self.Movement.UpdateFromHeading(rad, true);
            wl("Facing {0} degrees", ((heading % 360) + 360) % 360);
            return;
        }

        if (subcmd.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            wl(@"Usage:
{0}face (direction|heading|object|person|help) [additional args]

Direction (in degrees) mode:
Specifies heading in degrees which we should be oriented in
Examples:
{0}face 0 -- face east
{0}face 180 -- face west

Heading mode:
Specifies compass heading we should be facing
Examples:
{0}face n -- face east
{0}face sw -- face southwest

Object mode:
Turns toward a named object
Example:
{0}face object desk chair -- turn toward object whose name contains ""desk chair""

Person mode:
Turns toward a person
Examples:
{0}face person Alice -- turn toward the closest person whose name begins with Alice", CommandsManager.CmdPrefix);
            return;
        }

        var kh = StateManager.KnownHeadings.FirstOrDefault(h => h.ID.Equals(subcmd, StringComparison.OrdinalIgnoreCase));
        if (kh != null)
        {
            instance.Client!.Self.Movement.BodyRotation = instance.Client.Self.Movement.HeadRotation = kh.Heading;
            wl("Facing {0}", kh.Name);
            return;
        }

        if (args.Count == 0) { PrintUsage(wl, "face"); return; }
        string subarg = string.Join(" ", args);

        switch (subcmd.ToLowerInvariant())
        {
            case "person":
            {
                var person = FindPerson(instance, subarg);
                if (person == UUID.Zero) { wl("Could not find {0}", subarg); return; }
                string pname = instance.Names.Get(person);
                if (!instance.State.TryFindAvatar(person, out var targetPos))
                {
                    wl("Could not locate {0}", pname);
                    return;
                }
                wl("Facing {0}", pname);
                instance.Client!.Self.Movement.TurnToward(targetPos);
                return;
            }

            case "object":
            {
                var target = FindObject(instance, subarg);
                if (target == null) { wl("Could not find '{0}' nearby", subarg); return; }
                wl("Facing object '{0}'", target.Properties!.Name);
                instance.Client!.Self.Movement.TurnToward(target.Position);
                return;
            }

            default:
                wl("Unrecognized face command {0}", subcmd);
                return;
        }
    }

    // ── find ──────────────────────────────────────────────────────────

    private static void Find(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        if (cmdArgs.Length == 0) { PrintUsage(wl, "find (object|person) name"); return; }

        var args = SplitArgs(cmdArgs);
        string subcmd = args[0];
        args.RemoveAt(0);
        if (args.Count == 0) { PrintUsage(wl, "find (object|person) name"); return; }
        string subarg = string.Join(" ", args);

        var sim = instance.Client?.Network?.CurrentSim;
        if (sim == null) { wl("Not connected to a region."); return; }
        var myPos = MyPosition(instance);
        var sb = new StringBuilder();

        if (subcmd.Equals("object", StringComparison.OrdinalIgnoreCase))
        {
            var targets = sim.ObjectsPrimitives.Values
                .Where(p => p?.Properties != null &&
                            p.Properties.Name.IndexOf(subarg, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(p => Vector3.Distance(myPos, p.Position));
            foreach (var target in targets)
            {
                sb.AppendFormat("{0} is {1:0} meters away to the {2}{3}",
                    target.Properties!.Name,
                    Vector3.Distance(myPos, target.Position),
                    DescribeHeading(myPos, target.Position),
                    DescribeElevation(myPos, target.Position));
                sb.AppendLine();
            }

            if (sb.Length == 0) wl("Could not find '{0}' nearby", subarg);
            else wl(sb.ToString());
            return;
        }

        if (subcmd.Equals("person", StringComparison.OrdinalIgnoreCase))
        {
            var people = KnownAvatars(instance)
                .Where(id => id != instance.Client!.Self.AgentID &&
                             instance.Names.Get(id).StartsWith(subarg, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (people.Count == 0) { wl("Could not find {0}", subarg); return; }

            foreach (var person in people)
            {
                string pname = instance.Names.Get(person);
                var targetPos = Vector3.Zero;
                bool located = false;

                var avi = sim.ObjectsAvatars.Values.FirstOrDefault(a => a?.ID == person);
                if (avi != null)
                {
                    if (avi.ParentID == 0)
                    {
                        targetPos = avi.Position;
                        located = true;
                    }
                    else if (sim.ObjectsPrimitives.TryGetValue(avi.ParentID, out var seatObj) && seatObj != null)
                    {
                        targetPos = seatObj.Position + avi.Position;
                        located = true;
                    }
                }
                else if (instance.State.TryGetCoarsePosition(sim, person, out var pos) && pos.Z > 0.01f)
                {
                    // coarse altitude 0 means unknown (above 1020 m), as in StateManager.AvatarPosition
                    targetPos = pos;
                    located = true;
                }

                if (!located)
                {
                    wl("Could not locate {0}", pname);
                    continue;
                }

                sb.AppendFormat("{0} is {1:0} meters away to the {2}{3}",
                    pname,
                    Vector3.Distance(myPos, targetPos),
                    DescribeHeading(myPos, targetPos),
                    DescribeElevation(myPos, targetPos));
                sb.AppendLine();
            }

            if (sb.Length > 0) wl(sb.ToString());
            return;
        }

        PrintUsage(wl, "find (object|person) name");
    }

    // ── sit ───────────────────────────────────────────────────────────

    private static void Sit(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        if (cmdArgs.Length == 0) { PrintUsage(wl, "sit (object name|ground)"); return; }

        string cmd = string.Join(" ", cmdArgs);
        if (cmd.Equals("ground", StringComparison.OrdinalIgnoreCase))
        {
            instance.Client!.Self.SitOnGround();
            wl("Sat on the ground");
            return;
        }

        var target = FindObject(instance, cmd);
        if (target == null) { wl("Could not find '{0}' nearby", cmd); return; }
        wl("Requesting to sit on object '{0}'", target.Properties!.Name);
        instance.State.SetSitting(true, target.ID);
    }

    // ── tp ────────────────────────────────────────────────────────────

    private const string LandmarkFolderName = "Radegast Landmarks";

    private static void Tp(IRadegastInstance instance, string[] cmdArgs, ConsoleWriteLine wl)
    {
        if (cmdArgs.Length == 0) { PrintUsage(wl, "tp (list|landmark name|landmark number|help)"); return; }

        if (cmdArgs[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            wl(@"Usage:
{0}tp (list|landmark name|landmark number|help)

List mode:
Lists landmarks in ""{1}"" folder
Example:
{0}tp list

Landmark name mode:
Specifies name of the landmark to teleport to
Example:
{0}tp Home -- teleports to a landmark whose name begins with ""Home""

Landmark number mode:
Teleport to landmark number specified
Example:
{0}tp 3 -- teleports to landmark number 3 as printed in {0}tp list output", CommandsManager.CmdPrefix, LandmarkFolderName);
            return;
        }

        var inv = instance.Client?.Inventory?.Store;
        if (inv == null) { wl("Inventory not available."); return; }

        var folder = inv.GetContents(inv.RootFolder)
            .OfType<InventoryFolder>()
            .FirstOrDefault(f => f.Name == LandmarkFolderName);
        if (folder == null)
        {
            instance.Client!.Inventory.CreateFolder(inv.RootFolder.UUID, LandmarkFolderName);
            wl("Could not find \"{0}\" folder in the inventory, creating one.", LandmarkFolderName);
            return;
        }

        var landmarks = inv.GetContents(folder)
            .OfType<InventoryLandmark>()
            .OrderBy(l => l.CreationDate)
            .ToList();
        if (landmarks.Count == 0)
        {
            wl("\"{0}\" folder is empty, nothing to do.", LandmarkFolderName);
            return;
        }

        string cmd = string.Join(" ", cmdArgs);

        if (cmd.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.AppendLine("Landmarks:");
            for (int i = 0; i < landmarks.Count; i++)
                sb.AppendLine($"{i + 1}. {landmarks[i].Name}");
            wl(sb.ToString());
            return;
        }

        if (int.TryParse(cmd, out int lmnr))
        {
            if (lmnr >= 1 && lmnr <= landmarks.Count)
            {
                wl("Teleporting to {0}", landmarks[lmnr - 1].Name);
                instance.Client!.Self.RequestTeleport(landmarks[lmnr - 1].AssetUUID);
            }
            else
            {
                wl("Valid landmark number is between 1 and {0}", landmarks.Count);
            }
            return;
        }

        var lm = landmarks.FirstOrDefault(l => l.Name.StartsWith(cmd, StringComparison.OrdinalIgnoreCase));
        if (lm == null)
        {
            wl("Could not find landmark {0}, try {1}tp list", cmd, CommandsManager.CmdPrefix);
        }
        else
        {
            wl("Teleporting to {0}", lm.Name);
            instance.Client!.Self.RequestTeleport(lm.AssetUUID);
        }
    }

    // ── siminfo / pause ───────────────────────────────────────────────

    private static void SimInfo(IRadegastInstance instance, ConsoleWriteLine wl)
    {
        var sim = instance.Client?.Network?.CurrentSim;
        if (sim == null) { wl("Not connected to a region."); return; }

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendFormat("Information on region {0}:{1}", sim.Name, Environment.NewLine);
        sb.AppendFormat("Product name: {0}{1}", sim.ProductName, Environment.NewLine);
        sb.AppendFormat("Product SKU: {0}{1}", sim.ProductSku, Environment.NewLine);
        sb.AppendFormat("Regions per CPU: {0}{1}", sim.CPURatio, Environment.NewLine);
        sb.AppendFormat("CPU class: {0}{1}", sim.CPUClass, Environment.NewLine);
        sb.AppendFormat("Datacenter: {0}{1}", sim.ColoLocation, Environment.NewLine);
        sb.AppendFormat("Agents: {0}{1}", sim.Stats.Agents, Environment.NewLine);
        sb.AppendFormat("Active scripts: {0}{1}", sim.Stats.ActiveScripts, Environment.NewLine);
        sb.AppendFormat("Time dilation: {0}{1}", sim.Stats.Dilation, Environment.NewLine);
        wl(sb.ToString());
    }

    private static void Pause(string[] cmdArgs, ConsoleWriteLine wl)
    {
        if (cmdArgs.Length == 0 || !float.TryParse(cmdArgs[0], out float time))
        {
            wl("pause [seconds]");
        }
        else
        {
            wl("pausing for " + time);
            Thread.Sleep((int)(time * 1000));
            wl("paused for " + time);
        }
    }

    private static void PrintUsage(ConsoleWriteLine wl, string usage)
        => wl("Wrong arguments. Use {0}{1}", CommandsManager.CmdPrefix, usage);
}
