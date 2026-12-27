// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;

namespace BundleCompatibility
{
    public static class Fixtures
    {
        public static int ShapeCount(string name) => name switch
        {
            "VisibilityOnlySkin" or "NoCluster2" => 0,
            "LaterSplit" or "EarlySplit" or "NormalSplit" or "ShapeFallback" or "ShapeWeights" or "SharedName" => 2,
            _ => 1
        };

        public static readonly string[] TransparentMaps = { "TexSlot1TransparentColor", "TexSlot2TransparentColor" };

        public static readonly string[] Textured = { "Textured", "GlowMap", "GlowDual", "GlowDark", "GlowLegacy", "TileDiffuse", "TileMirror", "TileZero", "GlowTile", "BumpNormal", "BumpZero", "BumpBoth", "BumpLegacy" };

        public static readonly string[] Skinned =
        {
            "Deformed", "Weights", "NoCluster0", "NoCluster2", "AuxBone2", "ExtraBone10", "VisibilityOnlySkin", "VisibilityOnlyShape",
            "Joined", "DifferentSkin", "DifferentShape", "Converge", "Diverge",
            "LaterSplit", "EarlySplit", "NormalSplit", "Inbetween", "ShapeFallback", "ShapeWeights", "SharedName"
        };
    }

    [Serializable]
    public sealed class Snapshot
    {
        public string asset;
        public string imageName = "";
        public int[] imageSettings = Array.Empty<int>(), pixels = Array.Empty<int>();
        public bool hasNormalMap;
        public float normalScale;
        public float[] uvTransform = Array.Empty<float>();
        public float[] skinBounds = Array.Empty<float>();
        public int[] skinSettings = Array.Empty<int>();
        public string[] skinNames = Array.Empty<string>();
        public int[] skinCounts = Array.Empty<int>();
        public float[] bindPoses = Array.Empty<float>(), boneWeights = Array.Empty<float>();
        public float[] shapeValues = Array.Empty<float>(), bakedPositions = Array.Empty<float>();
        public List<Node> nodes = new List<Node>();
        public List<Geometry> meshes = new List<Geometry>();
        public List<Surface> materials = new List<Surface>();

        // First encounter in depth-first sibling order defines identity, independent
        // of the source IDs or Unity instance IDs. -1 represents a missing reference.
        public static int Intern<T>(List<T> values, T value)
        {
            int index = values.IndexOf(value);
            if (index >= 0) return index;
            values.Add(value);
            return values.Count - 1;
        }
    }

    [Serializable]
    public sealed class Node
    {
        public string name, tag;
        public int parent, layer, mesh = -1, material = -1;
        public bool active, rendererEnabled;
        public int[] slots = Array.Empty<int>();
        public float[] position, rotation, scale;
        public string[] components;
        public int[] cameraModes = Array.Empty<int>(), lightModes = Array.Empty<int>();
        public float[] camera = Array.Empty<float>(), light = Array.Empty<float>();
    }

    [Serializable]
    public sealed class Geometry
    {
        public float[] vertices;
        public int[] triangles;
        public int[] indexCounts = Array.Empty<int>();
        public float[] normals = Array.Empty<float>(), tangents = Array.Empty<float>(), colors = Array.Empty<float>();
        public int[] uvCounts = Array.Empty<int>();
        public float[] uv = Array.Empty<float>();
    }

    [Serializable]
    public sealed class Surface
    {
        public string shader;
        public float[] color;
    }
}
