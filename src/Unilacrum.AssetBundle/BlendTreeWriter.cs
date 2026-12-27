// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using static Unilacrum.AssetBundle.AnimationSampling;
using Field = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    internal static partial class AnimationWriter
    {
        sealed partial class ControllerData
        {
            void Motions(IReadOnlyList<Field> nodes)
            {
                w.Write(1); // one unsynchronized layer
                w.Write(nodes.Count > 0 ? 0 : -1);
                w.Write(nodes.Count > 0 ? 1 : 0);
                if (nodes.Count == 0) return;
                allocation += 40 + 112L * nodes.Count;
                w.Write(nodes.Count);
                var referenced = new bool[nodes.Count];
                referenced[0] = true;
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (!referenced[i]) throw new InvalidDataException("Unreachable blend tree node.");
                    var node = nodes[i];
                    int type = I(node["type"]);
                    var children = node["children"].Children;
                    int count = children.Count;
                    bool leaf = type == -1;
                    bool two = type is 1 or 2 or 3;
                    if (type < -1 || type > 4 || leaf != (count == 0))
                        throw new InvalidDataException("Invalid blend tree node.");
                    w.Write(leaf ? 0 : type);
                    w.Write(two || type == 0 ? Name(S(node["x"])) : uint.MaxValue);
                    w.Write(two ? Name(S(node["y"])) : uint.MaxValue);
                    allocation += Padded(4L * count);
                    w.Write(count);
                    foreach (var child in children)
                    {
                        int index = I(child["index"]);
                        if (index <= i || index >= nodes.Count || referenced[index])
                            throw new InvalidDataException("Invalid blend tree child.");
                        referenced[index] = true;
                        w.Write(index);
                    }
                    w.Write(type == 0 ? count : 0);
                    if (type == 0)
                    {
                        allocation += 24 + Padded(4L * count);
                        foreach (var child in children) w.Write(F(child["threshold"]));
                    }
                    if (two) Blend2D(type, children);
                    else Zero(w, 5);
                    w.Write(type == 4 ? count : 0);
                    if (type == 4)
                    {
                        allocation += 32 + Padded(4L * count);
                        foreach (var child in children) w.Write(Name(S(child["parameter"])));
                    }
                    w.Write(B(node["normalized"]) ? 1 : 0);
                    var clip = plan.Find(node["clip"], "AnimationClip");
                    if (leaf != (clip != null)) throw new InvalidDataException("Invalid blend tree clip.");
                    int clipIndex = -1;
                    if (clip != null)
                    {
                        clipIndex = capturedClips ? clips.IndexOf(clip.Path) : Index(clips, clip.Path);
                        if (clipIndex < 0) throw new InvalidDataException("Motion is missing from controller clip table.");
                        if (i != 0 && clip.Data.Fields.SingleOrDefault(f => f.Name == "assetPath") is { } path &&
                            S(path).Length > 0)
                            Name(S(path) + S(clip.Data["name"]));
                    }
                    w.Write(clipIndex);
                    float speed = F(node["speed"]);
                    w.Write(leaf ? Finite(1f / speed) : 0f);
                    w.Write(F(node["cycle"]));
                    w.Write(B(node["mirror"]) ? 1 : 0);
                }
            }

            void Blend2D(int type, IReadOnlyList<Field> children)
            {
                int n = children.Count;
                var points = children.Select(c => new Vector2(F(c["x"]), F(c["y"]))).ToArray();
                if (type != 2 && points.Distinct().Count() != n)
                    throw new InvalidDataException("Coincident blend tree positions.");
                allocation += 120 + 8L * n;
                w.Write(n);
                foreach (var point in points) { w.Write(point.X); w.Write(point.Y); }
                if (type == 1) { Zero(w, 4); return; }

                // Freeform weights are projections between pairs of samples.
                // Use all other samples as neighbours so that no valid direction
                // is dropped by a spatial pruning heuristic.
                bool polar = type == 2;
                long pairs = (long)n * n;
                allocation += Padded((polar ? 4L * n : 0) + 12 * pairs + 24L * n + 4L * n * (n - 1));
                if (allocation > int.MaxValue) throw new InvalidDataException("Blend tree too large.");
                var lengths = points.Select(p => Finite(p.Length())).ToArray();
                w.Write(polar ? n : 0);
                if (polar) foreach (float length in lengths) w.Write(length);
                w.Write(n * n);
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        var a = points[i];
                        var b = points[j];
                        if (polar)
                        {
                            float cross = b.X * a.Y - a.X * b.Y;
                            float angle = lengths[i] == 0 || lengths[j] == 0 ? 0 :
                                MathF.Atan2(cross == 0 ? 0 : cross, Vector2.Dot(a, b));
                            w.Write(angle);
                            w.Write(a == b ? 0f : Finite(2 * (lengths[i] - lengths[j]) / (lengths[i] + lengths[j])));
                        }
                        else
                        {
                            w.Write(a.X - b.X); w.Write(a.Y - b.Y);
                        }
                    }
                }
                w.Write(n * n);
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                    {
                        float scale = polar ? (lengths[i] + lengths[j]) * .5f :
                            Vector2.DistanceSquared(points[i], points[j]);
                        w.Write(points[i] == points[j] && scale == 0 ? 0f : Finite(1f / scale));
                    }
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    // Coincident directional samples have no projection onto each other.
                    w.Write(points.Count(point => point != points[i]));
                    for (int j = 0; j < n; j++) if (points[i] != points[j]) w.Write(j);
                }
            }
        }
    }
}
