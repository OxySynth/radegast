/**
 * Radegast Metaverse Client
 * Copyright(c) 2009-2014, Radegast Development Team
 * Copyright(c) 2016-2025, Sjofn, LLC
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
using System.Timers;

using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Radegast.Automation
{
    public class AutoSitPreferences
    {
        private UUID m_primitive = UUID.Zero;
        private string m_primitiveName = string.Empty;
        private List<UUID> m_primitives = new List<UUID>();
        private List<string> m_primitiveNames = new List<string>();

        /// <summary>
        /// Legacy single target, kept for backward compatibility. This is the first
        /// entry of <see cref="Primitives"/> when the list is non-empty. Setting it
        /// replaces the whole target list with this single prim.
        /// </summary>
        public UUID Primitive
        {
            get => m_primitives.Count > 0 ? m_primitives[0] : m_primitive;
            set
            {
                m_primitive = value;
                m_primitives = value != UUID.Zero
                    ? new List<UUID> { value }
                    : new List<UUID>();
                m_primitiveNames = value != UUID.Zero
                    ? new List<string> { m_primitiveName ?? string.Empty }
                    : new List<string>();
            }
        }

        /// <summary>
        /// Legacy single target name, aligned with (i.e. the name of) the first
        /// entry of <see cref="Primitives"/>.
        /// </summary>
        public string PrimitiveName
        {
            get => m_primitiveNames.Count > 0 ? m_primitiveNames[0] : (m_primitiveName ?? string.Empty);
            set
            {
                m_primitiveName = value ?? string.Empty;
                if (m_primitiveNames.Count > 0)
                {
                    m_primitiveNames[0] = m_primitiveName;
                }
                else if (m_primitives.Count > 0)
                {
                    m_primitiveNames.Add(m_primitiveName);
                }
            }
        }

        /// <summary>
        /// All auto-sit targets, in preference order. Kept aligned by index with
        /// <see cref="PrimitiveNames"/>.
        /// </summary>
        public List<UUID> Primitives
        {
            get => m_primitives;
            set => SetPrimitives(value, null);
        }

        /// <summary>Target names, aligned by index with <see cref="Primitives"/>.</summary>
        public List<string> PrimitiveNames
        {
            get => m_primitiveNames;
            set => SetPrimitiveNames(value);
        }

        public bool Enabled { get; set; }

        private void SetPrimitives(List<UUID>? primitives, List<string>? names)
        {
            m_primitives = new List<UUID>();
            if (primitives != null)
            {
                foreach (UUID id in primitives)
                {
                    if (id != UUID.Zero && !m_primitives.Contains(id))
                    {
                        m_primitives.Add(id);
                    }
                }
            }

            List<string> sourceNames = names ?? m_primitiveNames;
            m_primitiveNames = new List<string>();
            for (int i = 0; i < m_primitives.Count; i++)
            {
                m_primitiveNames.Add(i < sourceNames.Count ? (sourceNames[i] ?? string.Empty) : string.Empty);
            }

            m_primitive = m_primitives.Count > 0 ? m_primitives[0] : UUID.Zero;
            m_primitiveName = m_primitiveNames.Count > 0 ? m_primitiveNames[0] : string.Empty;
        }

        private void SetPrimitiveNames(List<string>? names)
        {
            m_primitiveNames = new List<string>();
            if (names != null)
            {
                foreach (string? name in names)
                {
                    m_primitiveNames.Add(name ?? string.Empty);
                }
            }

            // Keep the names list aligned with the prim list when targets already
            // exist. With no targets yet, keep the supplied names as-is so an
            // object initializer that sets names first is not silently lost;
            // SetPrimitives re-aligns when the prim list arrives.
            if (m_primitives.Count > 0)
            {
                while (m_primitiveNames.Count < m_primitives.Count) m_primitiveNames.Add(string.Empty);
                if (m_primitiveNames.Count > m_primitives.Count)
                {
                    m_primitiveNames.RemoveRange(m_primitives.Count, m_primitiveNames.Count - m_primitives.Count);
                }
                if (m_primitiveNames.Count > 0) m_primitiveName = m_primitiveNames[0];
            }
        }

        public static explicit operator AutoSitPreferences(OSD osd){
            AutoSitPreferences prefs = new AutoSitPreferences();

            if (osd == null || osd.Type != OSDType.Map) return prefs;

            OSDMap map = (OSDMap)osd;
            prefs.Enabled = map.ContainsKey("Enabled") && map["Enabled"].AsBoolean();

            UUID legacyPrimitive = map.ContainsKey("Primitive") ? map["Primitive"].AsUUID() : UUID.Zero;
            string legacyName = map.ContainsKey("PrimitiveName") ? map["PrimitiveName"].AsString() : "";

            List<UUID> primitives = new List<UUID>();
            List<string> names = new List<string>();

            if (map.ContainsKey("Primitives") && map["Primitives"].Type == OSDType.Array)
            {
                OSDArray array = (OSDArray)map["Primitives"];
                for (int i = 0; i < array.Count; i++)
                {
                    UUID id = array[i].AsUUID();
                    if (id != UUID.Zero && !primitives.Contains(id))
                    {
                        primitives.Add(id);
                    }
                }
            }

            if (map.ContainsKey("PrimitiveNames") && map["PrimitiveNames"].Type == OSDType.Array)
            {
                OSDArray array = (OSDArray)map["PrimitiveNames"];
                for (int i = 0; i < array.Count && i < primitives.Count; i++)
                {
                    names.Add(array[i].AsString() ?? string.Empty);
                }
            }

            // Legacy settings written before multi-target support have no
            // "Primitives"/"PrimitiveNames" keys: fall back to the single target.
            if (primitives.Count == 0 && legacyPrimitive != UUID.Zero)
            {
                primitives.Add(legacyPrimitive);
                if (names.Count == 0) names.Add(legacyName ?? string.Empty);
            }

            prefs.SetPrimitives(primitives, names);

            return prefs;
        }

        public static implicit operator OSD(AutoSitPreferences prefs){
            return (OSDMap)prefs;
        }

        public static explicit operator OSDMap(AutoSitPreferences prefs)
        {
            // Snapshot the effective (de-duplicated, non-zero) target list so the
            // single-prim keys and the list keys always mirror each other, even
            // if a caller mutated Primitives in place.
            List<UUID> primitives = new List<UUID>();
            List<string> names = new List<string>();
            if (prefs.m_primitives != null)
            {
                for (int i = 0; i < prefs.m_primitives.Count; i++)
                {
                    UUID id = prefs.m_primitives[i];
                    if (id == UUID.Zero || primitives.Contains(id)) continue;
                    primitives.Add(id);
                    names.Add(i < prefs.m_primitiveNames.Count ? (prefs.m_primitiveNames[i] ?? string.Empty) : string.Empty);
                }
            }

            if (primitives.Count == 0 && prefs.m_primitive != UUID.Zero)
            {
                primitives.Add(prefs.m_primitive);
                names.Add(prefs.m_primitiveName ?? string.Empty);
            }
            else if (primitives.Count > 0 && names.Count > 0 && string.IsNullOrEmpty(names[0]))
            {
                // Nothing to fill in: an empty first name stays empty.
            }

            OSDArray primitivesOSD = new OSDArray(primitives.Count);
            foreach (UUID id in primitives)
            {
                primitivesOSD.Add(new OSDString(id.ToString()));
            }

            OSDArray namesOSD = new OSDArray(names.Count);
            foreach (string name in names)
            {
                namesOSD.Add(new OSDString(name ?? string.Empty));
            }

            OSDMap map = new OSDMap(5)
            {
                ["Primitive"] = primitives.Count > 0 ? primitives[0] : UUID.Zero,
                ["PrimitiveName"] = names.Count > 0 ? names[0] : string.Empty,
                ["Enabled"] = prefs.Enabled,
                ["Primitives"] = primitivesOSD,
                ["PrimitiveNames"] = namesOSD
            };


            return map;
        }

        public static explicit operator AutoSitPreferences(Settings s){
            return (s != null && s.TryGetValue("AutoSit", out var value)) ? (AutoSitPreferences)value : new AutoSitPreferences();
        }
    }

    public class AutoSit : IDisposable
    {
        private const string c_label = "Use as Auto-Sit target";

        private readonly RadegastInstance m_instance;
        private Timer? m_Timer;

        public AutoSit(RadegastInstance instance)
        {
            m_instance = instance;
            m_Timer = new Timer(10 * 1000);
            m_Timer.Elapsed += (sender, args) => {
                TrySit();
            };
            m_Timer.Enabled = false;
        }

        public void Dispose()
        {
            if (m_Timer != null)
            {
                m_Timer.Enabled = false;
                m_Timer.Dispose();
                m_Timer = null;
            }
        }

        /// <summary>
        /// Arms the retry timer as soon as we land in a sim, instead of waiting on a single
        /// one-shot sit attempt to succeed first. Keeps retrying every 10s until a target
        /// prim's data has arrived (or auto-sit gets disabled), rather than giving up for the
        /// rest of the session if the first attempt loses a race with scene load.
        /// </summary>
        public void Arm()
        {
            AutoSitPreferences? prefs = CurrentPreferencesInternal;
            if (prefs != null && prefs.Enabled && EffectiveTargets(prefs).Count > 0)
            {
                StartTimer();
            }
            else
            {
                StopTimer();
            }
        }

        public AutoSitPreferences? Preferences
        {
            get => !m_instance.Client.Network.Connected ? null : (AutoSitPreferences)m_instance.ClientSettings;

            set {
                if (value == null) value = new AutoSitPreferences();
                if (m_instance.ClientSettings != null)
                {
                    m_instance.ClientSettings["AutoSit"] = value!;
                }
                bool shouldRegister = value.Enabled && EffectiveTargets(value).Count > 0;
                if (shouldRegister)
                {
                    m_instance.RegisterContextAction(typeof(Primitive), c_label, PrimitiveContextAction);
                }
                else
                {
                    m_instance.DeregisterContextAction(typeof(Primitive), c_label);
                }

                if (value.Enabled && EffectiveTargets(value).Count > 0)
                {
                    StartTimer();
                }
                else
                {
                    StopTimer();
                }
            }
        }

        /// <summary>Current preferences regardless of connection state, or null if
        /// client settings have not been loaded yet (e.g. before login completes).</summary>
        private AutoSitPreferences? CurrentPreferencesInternal
        {
            get
            {
                try
                {
                    if (m_instance.ClientSettings == null) return null;
                    return (AutoSitPreferences)m_instance.ClientSettings;
                }
                catch
                {
                    return null;
                }
            }
        }

        private static List<(UUID Id, string Name)> EffectiveTargets(AutoSitPreferences? prefs)
        {
            List<(UUID Id, string Name)> result = new List<(UUID Id, string Name)>();
            if (prefs == null) return result;

            List<UUID> primitives = prefs.Primitives;
            List<string> names = prefs.PrimitiveNames;
            for (int i = 0; i < primitives.Count; i++)
            {
                UUID id = primitives[i];
                if (id == UUID.Zero || result.Any(t => t.Id == id)) continue;
                string name = i < names.Count ? (names[i] ?? string.Empty) : string.Empty;
                if (i == 0 && string.IsNullOrEmpty(name)) name = prefs.PrimitiveName ?? string.Empty;
                result.Add((id, name));
            }

            if (result.Count == 0 && prefs.Primitive != UUID.Zero)
            {
                result.Add((prefs.Primitive, prefs.PrimitiveName ?? string.Empty));
            }

            return result;
        }

        private static AutoSitPreferences ToPreferences(bool enabled, List<(UUID Id, string Name)> targets)
        {
            return new AutoSitPreferences
            {
                Enabled = enabled,
                Primitives = targets.Select(t => t.Id).ToList(),
                PrimitiveNames = targets.Select(t => t.Name ?? string.Empty).ToList()
            };
        }

        private void StartTimer()
        {
            if (m_Timer != null) m_Timer.Enabled = true;
        }

        private void StopTimer()
        {
            if (m_Timer != null) m_Timer.Enabled = false;
        }

        /// <summary>All current auto-sit targets, in preference order.</summary>
        public IReadOnlyList<(UUID Id, string Name)> Targets => EffectiveTargets(CurrentPreferencesInternal);

        /// <summary>Whether auto-sit is enabled. Setting it preserves the target list
        /// and arms (on enable) or stops (on disable) the retry timer.</summary>
        public bool Enabled
        {
            get => CurrentPreferencesInternal?.Enabled ?? false;
            set
            {
                AutoSitPreferences current = CurrentPreferencesInternal ?? new AutoSitPreferences();
                List<(UUID Id, string Name)> targets = EffectiveTargets(current);
                Preferences = ToPreferences(value, targets);
                if (value)
                {
                    Arm();
                }
                else
                {
                    StopTimer();
                }
            }
        }

        /// <summary>Flips <see cref="Enabled"/> and returns the new state. Enabling arms
        /// the retry timer and makes an immediate sit attempt; disabling stops the timer.</summary>
        public bool ToggleEnabled()
        {
            bool newState = !Enabled;
            Enabled = newState;
            if (newState)
            {
                Arm();
                TrySit();
            }
            else
            {
                StopTimer();
            }
            return newState;
        }

        /// <summary>Adds a target (or updates its name if it is already listed).
        /// Returns true if the stored preferences changed.</summary>
        public bool AddTarget(UUID primitive, string? primitiveName)
        {
            if (primitive == UUID.Zero) return false;
            if (m_instance.ClientSettings == null) return false;

            AutoSitPreferences current = CurrentPreferencesInternal ?? new AutoSitPreferences();
            List<(UUID Id, string Name)> targets = EffectiveTargets(current);
            int index = targets.FindIndex(t => t.Id == primitive);
            if (index >= 0)
            {
                if (string.IsNullOrEmpty(primitiveName) || primitiveName == targets[index].Name) return false;
                targets[index] = (primitive, primitiveName);
            }
            else
            {
                targets.Add((primitive, primitiveName ?? string.Empty));
            }

            Preferences = ToPreferences(current.Enabled, targets);
            return true;
        }

        /// <summary>Removes a target. Returns true if it was listed and removed.</summary>
        public bool RemoveTarget(UUID primitive)
        {
            if (primitive == UUID.Zero) return false;
            if (m_instance.ClientSettings == null) return false;

            AutoSitPreferences current = CurrentPreferencesInternal ?? new AutoSitPreferences();
            List<(UUID Id, string Name)> targets = EffectiveTargets(current);
            int index = targets.FindIndex(t => t.Id == primitive);
            if (index < 0) return false;

            targets.RemoveAt(index);
            Preferences = ToPreferences(current.Enabled, targets);
            return true;
        }

        /// <summary>Replaces the whole target list, preserving the enabled state.</summary>
        public void SetTargets(IReadOnlyList<(UUID Id, string Name)> targets)
        {
            if (m_instance.ClientSettings == null) return;

            AutoSitPreferences current = CurrentPreferencesInternal ?? new AutoSitPreferences();
            List<(UUID Id, string Name)> list = targets == null
                ? new List<(UUID Id, string Name)>()
                : new List<(UUID Id, string Name)>(targets);
            Preferences = ToPreferences(current.Enabled, list);
        }

        public void PrimitiveContextAction(object? sender, EventArgs e)
        {
            Primitive prim = (Primitive)sender!;
            string name = prim.Properties != null ? prim.Properties.Name : "";
            AddTarget(prim.ID, name);
            if (prim.Properties == null)
            {
                m_instance.Client.Objects.ObjectProperties += Objects_ObjectProperties;
                m_instance.Client.Objects.ObjectPropertiesUpdated += Objects_ObjectProperties;
            }
        }

        public void Objects_ObjectProperties(object? sender, ObjectPropertiesEventArgs e)
        {
            AutoSitPreferences? prefs = CurrentPreferencesInternal;
            if (prefs == null) return;

            List<(UUID Id, string Name)> targets = EffectiveTargets(prefs);
            int index = targets.FindIndex(t => t.Id == e.Properties.ObjectID);
            if (index < 0) return;

            if (targets[index].Name != e.Properties.Name)
            {
                targets[index] = (targets[index].Id, e.Properties.Name ?? string.Empty);
                Preferences = ToPreferences(prefs.Enabled, targets);
            }

            m_instance.Client.Objects.ObjectProperties -= Objects_ObjectProperties;
            m_instance.Client.Objects.ObjectPropertiesUpdated -= Objects_ObjectProperties;
        }

        public void TrySit()
        {
            AutoSitPreferences? prefs = CurrentPreferencesInternal;
            if (prefs != null && m_instance.Client.Network.Connected)
            {
                List<(UUID Id, string Name)> targets = EffectiveTargets(prefs);
                if (prefs.Enabled && targets.Count > 0)
                {
                    if (!m_instance.State.IsSitting)
                    {
                        // Sit on the first listed target whose prim data has arrived.
                        // ObjectsPrimitives is keyed by local ID, so match on the
                        // prim's asset UUID.
                        Simulator? sim = m_instance.Client.Network.CurrentSim;
                        UUID target = UUID.Zero;
                        if (sim != null)
                        {
                            foreach (var listed in targets)
                            {
                                if (sim.ObjectsPrimitives.Values.Any(p => p != null && p.ID == listed.Id))
                                {
                                    target = listed.Id;
                                    break;
                                }
                            }
                        }

                        if (target != UUID.Zero)
                        {
                            m_instance.State.SetSitting(true, target);
                        }
                        // Whether or not a target prim has arrived yet, keep the
                        // retry timer armed until one does (or auto-sit is disabled).
                        StartTimer();
                    }
                    else
                    {
                        // SittingOn is a local ID; resolve it to the prim's asset UUID.
                        uint sittingOn = m_instance.Client.Self.SittingOn;
                        Simulator? sim = m_instance.Client.Network.CurrentSim;
                        bool sittingOnTarget = false;
                        if (sim != null && sim.ObjectsPrimitives.TryGetValue(sittingOn, out Primitive? sittingPrim)
                            && sittingPrim != null)
                        {
                            sittingOnTarget = targets.Any(t => t.Id == sittingPrim.ID);
                        }

                        if (!sittingOnTarget)
                        {
                            // Preserve the previous desync handling: only stand up
                            // when what we are sitting on is unknown to this sim.
                            // Sitting on some other known prim is left alone.
                            if (sim != null && !sim.ObjectsPrimitives.ContainsKey(sittingOn))
                            {
                                m_instance.State.SetSitting(false, UUID.Zero);
                            }
                        }
                    }
                }
                else
                {
                    StopTimer();
                }
            }
            else
            {
                StopTimer();
            }
        }
    }
}
