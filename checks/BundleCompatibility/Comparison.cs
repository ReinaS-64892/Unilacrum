// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;

namespace BundleCompatibility
{
    [Serializable]
    public sealed class Comparison
    {
        public const float Tolerance = 1e-5f;
        public string fixture, expected, actual;
        public int exactFloats, withinTolerance;
        public float maxAcceptedError;
        public string maxAcceptedPath = "";
        public List<string> differences = new List<string>();

        public void Compare(Snapshot a, Snapshot b)
        {
            Equal("asset", a.asset, b.asset);
            Equal("imageName", a.imageName, b.imageName);
            Items<int>("imageSettings", a.imageSettings, b.imageSettings, Equal);
            Items<int>("pixels", a.pixels, b.pixels, Equal);
            Equal("hasNormalMap", a.hasNormalMap, b.hasNormalMap);
            if (a.hasNormalMap && b.hasNormalMap) Near("normalScale", a.normalScale, b.normalScale);
            Items("uvTransform", a.uvTransform, b.uvTransform, Near);
            Items("skinBounds", a.skinBounds, b.skinBounds, Near);
            Items<int>("skinSettings", a.skinSettings, b.skinSettings, Equal);
            Items<string>("skinNames", a.skinNames, b.skinNames, Equal);
            Items<int>("skinCounts", a.skinCounts, b.skinCounts, Equal);
            Items("bindPoses", a.bindPoses, b.bindPoses, Near);
            Items("boneWeights", a.boneWeights, b.boneWeights, Near);
            Items("shapeValues", a.shapeValues, b.shapeValues, Near);
            Items("bakedPositions", a.bakedPositions, b.bakedPositions, Near);
            Items("nodes", a.nodes, b.nodes, (path, x, y) =>
            {
                Equal(path + ".name", x.name, y.name);
                Equal(path + ".parent", x.parent, y.parent);
                Equal(path + ".active", x.active, y.active);
                Equal(path + ".layer", x.layer, y.layer);
                Equal(path + ".tag", x.tag, y.tag);
                Equal(path + ".rendererEnabled", x.rendererEnabled, y.rendererEnabled);
                Items<int>(path + ".slots", x.slots, y.slots, Equal);
                Equal(path + ".mesh", x.mesh, y.mesh);
                Equal(path + ".material", x.material, y.material);
                Items<int>(path + ".cameraModes", x.cameraModes, y.cameraModes, Equal);
                Items<int>(path + ".lightModes", x.lightModes, y.lightModes, Equal);
                Items(path + ".camera", x.camera, y.camera, Near);
                Items(path + ".light", x.light, y.light, Near);
                Items<string>(path + ".components", x.components, y.components, Equal);
                Items(path + ".position", x.position, y.position, Near);
                Items(path + ".scale", x.scale, y.scale, Near);
                // q and -q describe the same orientation.
                if (x.rotation.Length != 4 || y.rotation.Length != 4)
                    differences.Add(path + ".rotation: expected xyzw");
                else
                {
                    float dot = 0;
                    for (int i = 0; i < 4; i++) dot += x.rotation[i] * y.rotation[i];
                    Items(path + ".rotation", x.rotation, y.rotation,
                        (p, l, r) => Near(p, l, dot < 0 ? -r : r));
                }
            });
            Items("meshes", a.meshes, b.meshes, (path, x, y) =>
            {
                Items(path + ".vertices", x.vertices, y.vertices, Near);
                Items<int>(path + ".indexCounts", x.indexCounts, y.indexCounts, Equal);
                Items<int>(path + ".uvCounts", x.uvCounts, y.uvCounts, Equal);
                Items(path + ".uv", x.uv, y.uv, Near);
                Items(path + ".normals", x.normals, y.normals, Near);
                Items(path + ".tangents", x.tangents, y.tangents, Near);
                Items(path + ".colors", x.colors, y.colors, Near);
                Items<int>(path + ".triangles", x.triangles, y.triangles, Equal);
            });
            Items("materials", a.materials, b.materials, (path, x, y) =>
            {
                Equal(path + ".shader", x.shader, y.shader);
                Items(path + ".color", x.color, y.color, Near);
            });
        }

        void Items<T>(string path, IList<T> a, IList<T> b, Action<string, T, T> check)
        {
            Equal(path + ".count", a.Count, b.Count);
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
                check($"{path}[{i}]", a[i], b[i]);
        }

        void Equal<T>(string path, T a, T b)
        {
            if (!Equals(a, b)) differences.Add($"{path}: expected {a}, got {b}");
        }

        void Near(string path, float a, float b)
        {
            float error = Math.Abs(a - b);
            if (!(error <= Tolerance))
                differences.Add($"{path}: expected {a:R}, got {b:R}");
            else if (error == 0)
                exactFloats++;
            else
            {
                withinTolerance++;
                if (error > maxAcceptedError)
                {
                    maxAcceptedError = error;
                    maxAcceptedPath = path;
                }
            }
        }
    }
}
