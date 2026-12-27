// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using F = Unilacrum.SnapshotField;

namespace Unilacrum.AssetBundle
{
    public static partial class HumanoidRigBuilder
    {
        static float[] BodyMass(Dictionary<string, Vector3> points)
        {
            // Relative segment weights, ordered like Body. Missing segments
            // transfer their share to the preceding segment before normalization.
            float[] mass = { 24, 20, 20, 8, 8, 1.6f, 1.6f, 5, 24, 24, 2, 8, 1, 1, 4, 4, 3, 3, 1, 1, .4f, .4f, 0, 0, 0 };
            void Transfer(int from, int to)
            {
                if (points.ContainsKey(Body[from])) return;
                mass[to] += mass[from];
                mass[from] = 0;
            }
            Transfer(20, 5);
            Transfer(21, 6);
            Transfer(12, 9);
            Transfer(13, 9);
            Transfer(10, 9);
            Transfer(9, 8);
            Transfer(8, 7);
            float sum = mass.Sum();
            return mass.Select(m => m / sum).ToArray();
        }

        static (F root, float scale) BodyTransform(Dictionary<string, Vector3> points, float[] mass)
        {
            // Centers measured by displacing individual joints of a synthetic
            // humanoid while holding the rest of its skeleton fixed.
            var p = Body.Select(k => points.TryGetValue(k, out var v) ? v : Vector3.Zero).ToArray();
            var armMid = (p[14] + p[15]) * .5f;
            var legMid = (p[1] + p[2]) * .5f;
            var up = armMid - legMid;
            var across = (p[15] - p[14]) + (p[2] - p[1]);
            var front = Vector3.Cross(across, up);
            if (up.LengthSquared() < 1e-12f || front.LengthSquared() < 1e-12f)
                throw new InvalidDataException("Degenerate humanoid torso.");
            up = Vector3.Normalize(up);
            front = Vector3.Normalize(front);
            var rotation = Basis(Vector3.Cross(up, front), up, front);

            var torso = mass[10] > 0 && mass[12] > 0 && mass[13] > 0;
            Vector3 Chest(int i) => torso ? (p[i] + p[10] + p[12] + p[13]) / 4 : (p[i] + p[14] + p[15]) / 3;
            Vector3 Center(int i) => i switch
            {
                0 => (p[1] + p[2] + p[7]) / 3,
                1 or 2 or 3 or 4 or 12 or 13 or 14 or 15 or 17 => (p[i] + p[i + 2]) / 2,
                7 => mass[8] > 0 ? (p[7] + p[8]) / 2 : Vector3.Lerp(p[7], armMid, .9f),
                8 => mass[9] > 0 ? (p[8] + p[9]) / 2 : Chest(8),
                9 => Chest(9),
                10 => (p[10] + p[11]) / 2,
                // The asymmetric forearm pivot also occurs in symmetric test rigs.
                16 => (p[14] + p[18]) / 2,
                _ => p[i]
            };
            var center = Vector3.Zero;
            for (int i = 0; i < p.Length; i++) center += Center(i) * mass[i];
            if (!(center.Y > 0) || !float.IsFinite(center.Y))
                throw new InvalidDataException("Invalid humanoid body height.");
            return (X("m_RootX", center, rotation, Vector3.One), center.Y);
        }
    }
}
