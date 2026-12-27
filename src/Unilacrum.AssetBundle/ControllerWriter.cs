// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Unilacrum.AssetBundle.PrefabBundleWriter;
using Field = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    internal static partial class AnimationWriter
    {
        internal static void Controller(BinaryWriter w, ObjectSnapshot data, PlaybackPlan plan) =>
            new ControllerData(w, plan).Write(data);

        // Indices in a state machine are local to a layer. The string table,
        // animation clips and behaviour indices belong to the whole controller.
        sealed partial class ControllerData
        {
            readonly BinaryWriter w;
            readonly PlaybackPlan plan;
            readonly Dictionary<uint, string> names = new();
            readonly List<long> clips = new();
            bool capturedClips;
            readonly List<long> behaviours = new();
            readonly List<int> indices = new();
            readonly SortedDictionary<(uint state, int layer), (int start, int count)> ranges = new();

            // The allocation size includes aligned player arrays and pointer
            // tables, but excludes strings, PPtrs and the behaviour vectors.
            long allocation = 248;
            static long Padded(long bytes) => (bytes + 7) & ~7L;

            internal ControllerData(BinaryWriter writer, PlaybackPlan playback)
            {
                w = writer;
                plan = playback;
            }

            uint Name(string name)
            {
                uint hash = Id(name);
                if (names.TryGetValue(hash, out var existing) && existing != name)
                    throw new InvalidDataException("Ambiguous animator name ID.");
                names[hash] = name;
                return hash;
            }

            internal void Write(ObjectSnapshot data)
            {
                Text(w, S(data["name"]));
                long size = w.BaseStream.Position;
                w.Write(0);
                Name("GravityWeight");
                if (data.Fields.SingleOrDefault(f => f.Name == "clips") is { } table)
                {
                    if (table.ElementType != "PPtr<AnimationClip>")
                        throw new InvalidDataException("Expected an animation clip table.");
                    foreach (var item in table.Children)
                    {
                        long path = plan.Link(item, "AnimationClip");
                        if (path == 0) throw new InvalidDataException("Missing controller clip.");
                        clips.Add(path);
                    }
                    capturedClips = true;
                }
                var layers = data["layers"].Children;
                if (layers.Count == 0) throw new InvalidDataException("Expected an animator layer.");
                w.Write(layers.Count);
                for (int i = 0; i < layers.Count; i++) Layer(layers[i], i);
                w.Write(layers.Count);
                for (int i = 0; i < layers.Count; i++) Machine(layers[i], i);
                Parameters(data["parameters"].Children);
                if (allocation > int.MaxValue) throw new InvalidDataException("Animator controller too large.");
                long end = w.BaseStream.Position;
                w.BaseStream.Position = size;
                w.Write((int)allocation);
                w.BaseStream.Position = end;

                w.Write(names.Count);
                foreach (var name in names) { w.Write(name.Key); Text(w, name.Value); }
                w.Write(clips.Count);
                foreach (long path in clips) Reference(w, path);
                w.Write(ranges.Count);
                foreach (var entry in ranges)
                {
                    w.Write(entry.Key.state); w.Write(entry.Key.layer);
                    w.Write(entry.Value.start); w.Write(entry.Value.count);
                }
                w.Write(indices.Count);
                foreach (int index in indices) w.Write(index);
                w.Write(behaviours.Count);
                foreach (long path in behaviours) Reference(w, path);
                w.Write(1); // multithreaded state machine
            }

            static int Index(List<long> assets, long path)
            {
                if (path == 0) throw new InvalidDataException("Expected a controller asset reference.");
                int id = assets.IndexOf(path);
                if (id >= 0) return id;
                assets.Add(path);
                return assets.Count - 1;
            }

            void Behaviours(uint state, int layer, IEnumerable<Field> items)
            {
                int start = indices.Count;
                foreach (var item in items)
                    indices.Add(Index(behaviours, plan.Link(item, "StateMachineBehaviour")));
                if (indices.Count != start && !ranges.TryAdd((state, layer), (start, indices.Count - start)))
                    throw new InvalidDataException("Duplicate behaviour range.");
            }

            void Parameters(IReadOnlyList<Field> parameters)
            {
                var floats = new List<float>();
                var ints = new List<int>();
                var bools = new List<bool>();
                var seen = new HashSet<uint>();
                w.Write(parameters.Count);
                foreach (var parameter in parameters)
                {
                    uint name = Name(S(parameter["name"]));
                    if (!seen.Add(name)) throw new InvalidDataException("Duplicate animator parameter.");
                    w.Write(name);
                    int type = I(parameter["type"]);
                    w.Write(type);
                    switch (type)
                    {
                        case 1: w.Write(floats.Count); floats.Add(F(parameter["float"])); break;
                        case 3: w.Write(ints.Count); ints.Add(I(parameter["int"])); break;
                        case 4: case 9: w.Write(bools.Count); bools.Add(B(parameter["bool"])); break;
                        default: throw new InvalidDataException("Invalid animator parameter type.");
                    }
                }
                Zero(w, 3); // no position, rotation or scale parameters
                w.Write(floats.Count); foreach (var value in floats) w.Write(value);
                w.Write(ints.Count); foreach (var value in ints) w.Write(value);
                w.Write(bools.Count); foreach (var value in bools) w.Write(value);
                Align(w, 4);
                allocation += Padded(12L * parameters.Count) + 4L * (floats.Count + ints.Count) + bools.Count;
            }

            // AvatarMaskBodyPart order. Each bit selects a group of humanoid
            // motion channels in the compiled layer mask.
            static readonly (uint a, uint b, uint c)[] Parts =
            {
                (1, 0, 0), (0x3fe, 0xc0000000, 1), (0x3ffc00, 0, 6),
                (0x3fc00000, 0, 0x78), (0xc0000000, 0x3f, 0x780),
                (0, 0x7fc0, 0x7800), (0, 0xff8000, 0x78000),
                (0, 0x10000000, 0), (0, 0x20000000, 0), (0, 0x1000000, 0),
                (0, 0x2000000, 0), (0, 0x4000000, 0), (0, 0x8000000, 0)
            };

            void Layer(Field layer, int index)
            {
                allocation += 344;
                w.Write(index);
                w.Write(0);
                var mask = plan.Find(layer["mask"], "AvatarMask")?.Data;
                if (mask == null)
                {
                    w.Write(uint.MaxValue); w.Write(uint.MaxValue); w.Write(0x7ffff);
                    w.Write(0);
                }
                else
                {
                    var parts = mask["body"].Children;
                    if (parts.Count != Parts.Length) throw new InvalidDataException("Incorrect body mask length.");
                    uint x = 0, y = 0, z = 0;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (!B(parts[i])) continue;
                        x |= Parts[i].a; y |= Parts[i].b; z |= Parts[i].c;
                    }
                    w.Write(x); w.Write(y); w.Write(z);
                    var paths = mask["transforms"].Children;
                    w.Write(paths.Count);
                    if (paths.Count > 0) allocation += 24 + 8L * paths.Count;
                    foreach (var path in paths)
                    {
                        w.Write(Id(S(path["path"])));
                        w.Write(B(path["active"]) ? 1f : 0f);
                    }
                }
                w.Write(Name(S(layer["name"])));
                w.Write(I(layer["mode"]));
                w.Write(F(layer["weight"]));
                w.Write(B(layer["ik"])); w.Write(false); Align(w, 4);
            }

            void Conditions(Field transition)
            {
                var conditions = transition["conditions"].Children;
                allocation += 32L * conditions.Count;
                w.Write(conditions.Count);
                foreach (var c in conditions)
                {
                    w.Write(I(c["mode"])); w.Write(Name(S(c["parameter"])));
                    w.Write(F(c["threshold"])); w.Write(0f);
                }
            }

            const int Selector = 30000;
            static int Entry(int machine) => Selector + 2 * machine;
            static int Exit(int machine) => Entry(machine) + 1;

            void Machine(Field layer, int layerIndex)
            {
                var states = layer["states"].Children;
                var machines = layer["machines"].Children;
                if (machines.Count == 0 || states.Count >= Selector)
                    throw new InvalidDataException("Invalid animator state count.");
                allocation += 144L * states.Count + 176L * (machines.Count - 1);
                var paths = machines.Select(m => S(m["path"])).ToArray();
                var parents = machines.Select(m => I(m["parent"])).ToArray();
                var defaults = machines.Select(m => I(m["default"])).ToArray();
                var owners = states.Select(s => I(s["machine"])).ToArray();
                if (owners.Any(i => (uint)i >= machines.Count))
                    throw new InvalidDataException("Invalid state machine owner.");
                var inherited = new List<Field>[machines.Count];
                for (int i = 0; i < machines.Count; i++)
                {
                    int parent = parents[i];
                    if ((i == 0 ? parent != -1 : parent < 0 || parent >= i) ||
                        defaults[i] < -1 || defaults[i] >= states.Count)
                        throw new InvalidDataException("Invalid state machine parent or default state.");
                    inherited[i] = i == 0 ? new() : new(inherited[parent]);
                    var own = machines[i]["behaviours"].Children;
                    inherited[i].AddRange(own);
                    if (own.Count > 0) Behaviours(Name(paths[i]), layerIndex, own);
                }
                var simple = states.Select(s => S(s["name"])).ToArray();
                var full = simple.Select((name, i) => paths[owners[i]] + "." + name).ToArray();
                string ShortMachine(int i) => paths[i].Substring(paths[i].LastIndexOf('.') + 1);
                int Destination(Field t, int owner)
                {
                    int target = I(t["target"]);
                    return S(t["kind"]) switch
                    {
                        "state" when (uint)target < states.Count => target,
                        "entry" when (uint)target < machines.Count => Entry(target),
                        "exit" when owner >= 0 => Exit(owner),
                        _ => throw new InvalidDataException("Invalid animator transition target.")
                    };
                }
                void Transition(Field t, int source, int owner)
                {
                    allocation += 80;
                    Conditions(t);
                    int destination = Destination(t, owner);
                    w.Write(destination);
                    string dest = destination < Selector ? simple[destination] :
                        destination % 2 == 0 ? ShortMachine(I(t["target"])) : "Exit";
                    string target = destination < Selector ? full[destination] : "Exit";
                    w.Write(Name((source < 0 ? "Entry" : full[source]) + " -> " + target));
                    w.Write(Name((source < 0 ? "AnyState" : simple[source]) + " -> " + dest));
                    w.Write(Name(S(t["name"])));
                    w.Write(F(t["duration"])); w.Write(F(t["offset"])); w.Write(F(t["exitTime"]));
                    w.Write(B(t["hasExitTime"])); w.Write(B(t["fixedDuration"])); Align(w, 4);
                    w.Write(I(t["interruption"]));
                    w.Write(B(t["ordered"])); w.Write(B(t["self"])); Align(w, 4);
                }
                w.Write(states.Count);
                for (int i = 0; i < states.Count; i++)
                {
                    var state = states[i];
                    int owner = owners[i];
                    var transitions = state["transitions"].Children;
                    w.Write(transitions.Count);
                    foreach (var t in transitions) Transition(t, i, owner);
                    Motions(state["motions"].Children);
                    w.Write(Name(simple[i]));
                    w.Write(Name(owner == 0 ? full[i] : ShortMachine(owner) + "." + simple[i]));
                    uint hash = Name(full[i]);
                    w.Write(hash);
                    foreach (var key in new[] { "tag", "speedParam", "mirrorParam", "cycleParam", "timeParam" })
                        w.Write(Name(S(state[key])));
                    w.Write(F(state["speed"])); w.Write(F(state["cycle"]));
                    w.Write(B(state["ik"])); w.Write(B(state["writeDefault"]));
                    w.Write(B(state["loop"])); w.Write(B(state["mirror"]));
                    Behaviours(hash, layerIndex, inherited[owner].Concat(state["behaviours"].Children));
                }
                w.Write(machines.Sum(m => m["any"].Children.Count));
                for (int i = 0; i < machines.Count; i++)
                    foreach (var t in machines[i]["any"].Children) Transition(t, -1, i);

                // Two selectors per machine handle entry and exit. The root
                // returns to its own entry after exiting.
                w.Write(2 * machines.Count);
                for (int i = 0; i < machines.Count; i++)
                {
                    void Select(bool entry)
                    {
                        var items = machines[i][entry ? "entry" : "exit"].Children;
                        bool fallback = entry || items.Count == 0 || items[^1]["conditions"].Children.Count != 0;
                        int count = items.Count + (fallback ? 1 : 0);
                        allocation += 40L * (count - 1);
                        w.Write(count);
                        foreach (var t in items)
                        {
                            w.Write(Destination(t, entry ? i : parents[i]));
                            Conditions(t);
                        }
                        if (fallback)
                        {
                            w.Write(entry ? defaults[i] : i == 0 ? Entry(0) : Exit(parents[i]));
                            w.Write(0);
                        }
                        w.Write(Id(paths[i]));
                        w.Write(entry ? 1 : 0);
                    }
                    Select(true);
                    Select(false);
                }
                w.Write(Math.Max(0, defaults[0]));
                w.Write(1);
            }
        }
    }
}
