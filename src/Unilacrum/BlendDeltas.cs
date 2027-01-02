// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Google.Protobuf.Collections;
using Sparse = Unilacrum.Wire.Deformation.Types.SparseDeltas;

namespace Unilacrum
{
    // The logical vertex count is untrusted. Allocate in proportion to stored values only.
    internal sealed class BlendDeltas : IReadOnlyList<Vector3>
    {
        private readonly Sparse data;
        public int Count => data.Count;

        private BlendDeltas(Sparse data)
        {
            if (data.Count <= 0 || data.Indices.Count * 3L != data.Values.Count)
                throw new InvalidDataException("Invalid sparse blend shape dimensions.");
            int previous = -1;
            foreach (int index in data.Indices)
            {
                if (index <= previous || index >= data.Count)
                    throw new InvalidDataException("Invalid sparse blend shape index.");
                previous = index;
            }
            if (!data.Values.All(float.IsFinite))
                throw new InvalidDataException("Non-finite sparse blend shape value.");
            this.data = data;
        }

        private Vector3 Value(int i) => new Vector3(data.Values[i*3], data.Values[i*3+1], data.Values[i*3+2]);

        public Vector3 this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int lo = 0, hi = data.Indices.Count;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    int vertex = data.Indices[mid];
                    if (vertex == index) return Value(mid);
                    if (vertex < index) lo = mid + 1;
                    else hi = mid;
                }
                return Vector3.Zero;
            }
        }

        // Merge position, normal and tangent channels by vertex without
        // searching the sparse index or expanding a full frame.
        internal struct Cursor
        {
            readonly IReadOnlyList<Vector3> channel;
            readonly BlendDeltas? sparse;
            int offset;

            internal Cursor(IReadOnlyList<Vector3> channel)
            {
                this.channel = channel;
                sparse = channel as BlendDeltas;
                offset = 0;
            }

            internal int Vertex => sparse == null
                ? offset < channel.Count ? offset : int.MaxValue
                : offset < sparse.data.Indices.Count ? sparse.data.Indices[offset] : int.MaxValue;

            internal Vector3 Take(int vertex)
            {
                if (Vertex != vertex) return Vector3.Zero;
                return sparse == null ? channel[offset++] : sparse.Value(offset++);
            }
        }

        internal void CopyTo(Span<Vector3> destination)
        {
            if (destination.Length != Count) throw new ArgumentException(nameof(destination));
            destination.Clear();
            for (int i = 0; i < data.Indices.Count; i++) destination[data.Indices[i]] = Value(i);
        }

        public IEnumerator<Vector3> GetEnumerator()
        {
            int next = 0;
            for (int i = 0; i < Count; i++)
                yield return next < data.Indices.Count && data.Indices[next] == i ? Value(next++) : Vector3.Zero;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public static IReadOnlyList<Vector3> Freeze(IEnumerable<Vector3> values)
        {
            if (values is BlendDeltas sparse) return sparse;
            var array = values.ToArray();
            return Pack(array) ?? Array.AsReadOnly(array);
        }

        internal static IReadOnlyList<Vector3> FreezeSpan(ReadOnlySpan<Vector3> values) =>
            Pack(values) ?? Array.AsReadOnly(values.ToArray());

        // Decide before allocating a dense snapshot. Stop counting once dense wins.
        private static IReadOnlyList<Vector3>? Pack(ReadOnlySpan<Vector3> array)
        {
            if (array.Length < 64) return null;
            int count = 0;
            foreach (var v in array)
                if (v != Vector3.Zero && ++count > array.Length / 2) return null;
            var packed = new Sparse { Count = array.Length };
            for (int i = 0; i < array.Length; i++)
            {
                var v = array[i];
                if (v == Vector3.Zero) continue;
                packed.Indices.Add(i);
                packed.Values.Add(v.X);
                packed.Values.Add(v.Y);
                packed.Values.Add(v.Z);
            }
            return new BlendDeltas(packed);
        }

        public static IEnumerable<Vector3> Read(RepeatedField<float> dense, Sparse? sparse)
        {
            if (sparse == null) return ReadDense(dense);
            if (dense.Count != 0) throw new InvalidDataException("Ambiguous blend shape channel.");
            return new BlendDeltas(sparse);
        }

        private static IEnumerable<Vector3> ReadDense(RepeatedField<float> values)
        {
            if (values.Count % 3 != 0) throw new InvalidDataException("Expected xyz blend frame deltas.");
            for (int i = 0; i < values.Count; i += 3)
                yield return new Vector3(values[i], values[i + 1], values[i + 2]);
        }

        public static Sparse? Write(RepeatedField<float> dense, IReadOnlyList<Vector3> deltas)
        {
            if (deltas is BlendDeltas sparse) return sparse.data;
            foreach (var v in deltas)
            {
                dense.Add(v.X);
                dense.Add(v.Y);
                dense.Add(v.Z);
            }
            return null;
        }
    }
}
