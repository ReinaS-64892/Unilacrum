// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using BundleCompatibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using Unilacrum.Editor;

interface IFixtureBuilder
{
    string Name { get; }
    string Build(string sourceUlac, string asset, string output);
}

sealed class EditorBuilder : IFixtureBuilder
{
    readonly string compression;
    public EditorBuilder(string compression) => this.compression = compression;
    public string Name => "unity-" + compression;
    public string Build(string sourceUlac, string asset, string output) =>
        BundleBuilder.Build(asset, Path.GetFileNameWithoutExtension(sourceUlac).ToLowerInvariant(),
            output, EditorUserBuildSettings.activeBuildTarget, compression);
}

public static class BundleSmoke
{
    [Serializable]
    sealed class Report
    {
        public string unity = Application.unityVersion;
        public string target = EditorUserBuildSettings.activeBuildTarget.ToString();
        public string independentBuilder = "Root, Pivot, Hierarchy, Room (none, lz4, lzma)";
        public float tolerance = Comparison.Tolerance;
        public bool passed;
        public string error = "";
        public List<Comparison> comparisons = new List<Comparison>();
    }

    public static void Run()
    {
        var work = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
        var report = new Report();
        try
        {
            foreach (string mode in new[] { "none", "lz4", "lzma" })
            {
                VerifyStaticShape(Path.Combine(work, "Bundles", "StaticShape", "unilacrum-" + mode, "staticshape"));
                VerifyConstraints(Path.Combine(work, "Bundles", "Constraints", "unilacrum-" + mode, "constraints"));
            }
            foreach (var fixture in new[] { "Root", "Pivot", "Hierarchy", "Room" })
                Verify(work, fixture, report);
            if (File.Exists(Path.Combine(work, "input.ulac")))
            {
                var models = new List<string>
                {
                    "Stand", "Colored", "Multi", "MatMode2Hdr", "MatMode2Opacity", "MatMode2Zero", "MatMode2Glow", "MatMode2GlowGlass", "MatMode2GlowOff", "MatMode2Phong", "MatMode2PhongHigh", "MatMode2PhongGlass", "ColliderMulti", "Cam", "SimpleCam", "Lamp", "LampLimits"
                };
                models.AddRange(Fixtures.TransparentMaps);
                models.AddRange(Fixtures.Textured);
                models.AddRange(Fixtures.Skinned);
                report.independentBuilder += ", " + string.Join(", ", models) + " (none, lz4, lzma)";
                foreach (string fixture in models)
                    Verify(work, fixture, report);
            }
            report.passed = report.comparisons.TrueForAll(c => c.differences.Count == 0);
        }
        catch (Exception ex)
        {
            report.error = ex.Message;
            throw;
        }
        finally
        {
            File.WriteAllText(Path.Combine(work, "compatibility.json"), JsonUtility.ToJson(report, true));
        }
        if (!report.passed) throw new InvalidDataException("See compatibility.json for differences.");
        Debug.Log("UNILACRUM_BUNDLE_OK " + Application.unityVersion);
    }

    static void VerifyConstraints(string path)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new InvalidDataException("Cannot load the constraint fixture.");
        try
        {
            var prefab = bundle.LoadAsset<GameObject>("Assets/Constraints.prefab");
            // The lock is editor-only. Instantiation updates the rest position
            // even for a reference bundle built in the Editor.
            if (prefab.GetComponentInChildren<PositionConstraint>().translationAtRest != Vector3.right)
                throw new InvalidDataException("Incorrect rest position on the constraint prefab.");
            var instance = UnityEngine.Object.Instantiate(prefab);
            try
            {
                var first = instance.transform.Find("First");
                var second = instance.transform.Find("Second");
                T Check<T>() where T : Behaviour, IConstraint
                {
                    var c = instance.GetComponentInChildren<T>();
                    if (!c || !c.enabled || !c.constraintActive || c.weight != .625f ||
                        c.sourceCount != 2 || c.GetSource(0).sourceTransform != first || c.GetSource(0).weight != .25f ||
                        c.GetSource(1).sourceTransform != second || c.GetSource(1).weight != .75f)
                        throw new InvalidDataException($"Incorrect {typeof(T).Name} state or sources.");
                    return c;
                }
                var position = Check<PositionConstraint>();
                var rotation = Check<RotationConstraint>();
                var scale = Check<ScaleConstraint>();
                var parent = Check<ParentConstraint>();
                var aim = Check<AimConstraint>();
                var look = instance.GetComponentInChildren<LookAtConstraint>();
                const Axis axes = Axis.X | Axis.Z;
                if (position.translationAxis != axes || position.translationAtRest != Vector3.zero ||
                    position.translationOffset != Vector3.up || rotation.rotationAxis != axes ||
                    rotation.rotationOffset != Vector3.up || scale.scalingAxis != axes || scale.scaleOffset != Vector3.up ||
                    parent.rotationAxis != Axis.Y || parent.GetTranslationOffset(0) != Vector3.right ||
                    parent.GetRotationOffset(1) != Vector3.forward || aim.worldUpObject != second ||
                    aim.worldUpType != AimConstraint.WorldUpType.ObjectRotationUp || aim.worldUpVector != Vector3.right ||
                    !look || look.GetSource(0).sourceTransform != first || look.roll != 17 ||
                    !look.useUpObject || look.worldUpObject != second)
                    throw new InvalidDataException("Incorrect axes, offsets or world-up references.");
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
            Debug.Log("CONSTRAINTS_BUNDLE_OK");
        }
        finally { bundle.Unload(true); }
    }

    // This synthetic mesh keeps its morph data on a MeshFilter, as in Legacy mode 0.
    static void VerifyStaticShape(string path)
    {
        var bundle = AssetBundle.LoadFromFile(path);
        if (!bundle) throw new InvalidDataException("Cannot load static blend shape fixture.");
        try
        {
            var root = bundle.LoadAsset<GameObject>("Assets/StaticShape.prefab");
            var mesh = root.GetComponent<MeshFilter>().sharedMesh;
            if (!root.GetComponent<MeshRenderer>() || root.GetComponent<SkinnedMeshRenderer>() ||
                mesh.bindposeCount != 0 || mesh.blendShapeCount != 1 || mesh.GetBlendShapeName(0) != "Raise" ||
                mesh.bounds != new Bounds(Vector3.one * .5f, Vector3.one))
                throw new InvalidDataException("Static blend shape mesh or renderer changed.");
            var dual = root.transform.Find("Dual");
            var retained = dual.GetComponent<MeshFilter>().sharedMesh;
            var skin = dual.GetComponent<SkinnedMeshRenderer>();
            if (dual.GetComponent<MeshRenderer>() || retained == skin.sharedMesh ||
                retained.bounds.size.x != 2 || skin.sharedMesh.bounds.size.x != 1 || skin.bones[0] != dual)
                throw new InvalidDataException("MeshFilter and skinned mesh references changed.");
            var morph = root.transform.Find("Morph");
            if (root.GetComponent<MeshCollider>().sharedMesh != mesh ||
                dual.GetComponent<MeshCollider>().sharedMesh != retained ||
                morph.GetComponent<MeshCollider>().sharedMesh != morph.GetComponent<SkinnedMeshRenderer>().sharedMesh)
                throw new InvalidDataException("Collider lost its base mesh reference.");
            var delta = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(0, 0, delta, null, null);
            if (delta[1] != Vector3.forward) throw new InvalidDataException("Static shape lost its vertex offset.");
        }
        finally { bundle.Unload(true); }
    }

    // ColliderMulti has two separated triangles. Check both after Unity has
    // instantiated the prefab and cooked its non-convex collision mesh.
    static void CheckCollision(GameObject prefab)
    {
        var instance = UnityEngine.Object.Instantiate(prefab);
        try
        {
            Physics.SyncTransforms();
            var collider = instance.GetComponentInChildren<MeshCollider>();
            var mesh = collider.sharedMesh;
            var vertices = mesh.vertices;
            for (int slot = 0; slot < 2; slot++)
            {
                var indices = mesh.GetTriangles(slot);
                Vector3 Point(int i) => collider.transform.TransformPoint(vertices[indices[i]]);
                var a = Point(0);
                var b = Point(1);
                var c = Point(2);
                var center = (a + b + c) / 3;
                var normal = Vector3.Cross(b - a, c - a).normalized;
                if (!collider.Raycast(new Ray(center + normal, -normal), out var hit, 2) ||
                    !hit.collider || hit.collider != collider ||
                    NumericChecks.Differs(Vector3.Distance(hit.point, center), .0001f) ||
                    NumericChecks.Differs(Vector3.Distance(hit.normal, normal), .0001f))
                    throw new InvalidDataException($"Unexpected collision for {prefab.name} slot {slot}.");
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(instance); }
    }

    static void Verify(string work, string fixture, Report report)
    {
        var prefix = Path.Combine(work, fixture);
        bool transparentMap = Array.IndexOf(Fixtures.TransparentMaps, fixture) >= 0;
        bool textured = Array.IndexOf(Fixtures.Textured, fixture) >= 0;
        bool optics = fixture is "Cam" or "SimpleCam" or "Lamp" or "LampLimits";
        bool skin = Array.IndexOf(Fixtures.Skinned, fixture) >= 0;
        var snapshots = new Dictionary<string, Snapshot>();
        void Add(string name, Snapshot snapshot)
        {
            File.WriteAllText(prefix + "." + name + ".json", JsonUtility.ToJson(snapshot, true));
            foreach (var previous in snapshots)
            {
                var check = new Comparison { fixture = fixture, expected = previous.Key, actual = name };
                report.comparisons.Add(check);
                check.Compare(previous.Value, snapshot);
            }
            snapshots.Add(name, snapshot);
        }

        string asset;
        Snapshot Capture(GameObject model, string path) => optics ? BundleCapture.Read(path, model, includeGeometry: false) :
            textured ? BundleCapture.Textured(path, model, fixture) :
            skin ? SkinFixture.Read(path, model) : BundleCapture.Read(path, model);
        if (fixture == "Textured")
        {
            var importer = (TextureImporter)AssetImporter.GetAtPath("Assets/Grid.png");
            importer.isReadable = true;
            importer.mipmapEnabled = false;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.filterMode = FilterMode.Bilinear;
            importer.anisoLevel = 1;
            importer.SaveAndReimport();
        }
        if (optics || skin || textured || transparentMap || fixture is "MatMode2Opacity" or "MatMode2Zero" or "MatMode2Glow" or "MatMode2GlowGlass" or "MatMode2GlowOff" or "MatMode2Phong" or "MatMode2PhongHigh" or "MatMode2PhongGlass")
        {
            asset = $"Assets/{fixture}.prefab";
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{fixture}.fbx");
            Add("unity-fbx", Capture(source, asset));
            var instance = UnityEngine.Object.Instantiate(source);
            try
            {
                instance.name = fixture;
                PrefabUtility.SaveAsPrefabAsset(instance, asset);
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
        }
        else
        {
            var expected = JsonUtility.FromJson<Snapshot>(File.ReadAllText(prefix + ".expected.json"));
            snapshots.Add("source", expected);
            asset = expected.asset;
        }
        // Compare the same hierarchy under its destination prefab path.
        if (fixture == "Stand")
            Add("unity-fbx", BundleCapture.Read(asset, AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stand.fbx")));
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
        Add("import", Capture(prefab, asset));
        if (fixture == "Room") RoomFixture.Check(prefab);
        var builders = new IFixtureBuilder[]
        {
            new EditorBuilder("lz4"), new EditorBuilder("none"), new EditorBuilder("lzma"),
            new IndependentBuilder("none"), new IndependentBuilder("lz4"), new IndependentBuilder("lzma")
        };
        foreach (var builder in builders)
        {
            var output = Path.Combine(work, "Bundles", fixture, builder.Name);
            var path = builder.Build(prefix + ".ulac", asset, output);
            // Only load the synthetic fixture just produced by this test.
            var bundle = AssetBundle.LoadFromFile(path);
            if (!bundle) throw new InvalidDataException($"Cannot load {fixture} from {builder.Name}");
            try
            {
                var names = bundle.GetAllAssetNames();
                if (names.Length != 1 || !string.Equals(asset, names[0], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unexpected asset list for {fixture} from {builder.Name}");
                var root = bundle.LoadAsset<GameObject>(asset);
                Add(builder.Name, Capture(root, asset));
                if (fixture == "Room") RoomFixture.Check(root);
                if (transparentMap || fixture is "Colored" or "Multi" or "MatMode2Hdr" or "MatMode2Opacity" or "MatMode2Zero" or "MatMode2Glow" or "MatMode2GlowGlass" or "MatMode2GlowOff" or "MatMode2Phong" or "MatMode2PhongHigh" or "MatMode2PhongGlass" or "ColliderMulti")
                {
                    var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{fixture}.fbx");
                    TriangleFixture.VerifyCollider(original, fixture == "ColliderMulti");
                    TriangleFixture.VerifyCollider(root, fixture == "ColliderMulti");
                    if (fixture == "ColliderMulti")
                    {
                        CheckCollision(original);
                        CheckCollision(root);
                    }
                    TriangleFixture.Compare(fixture, original, root, RoomFixture.SavedColor);
                    NumericChecks.Report($"bundle-{fixture}-{builder.Name}");
                }
            }
            finally { bundle.Unload(true); }
        }
        if (textured) Debug.Log("TEXTURE_BUNDLE_OK " + fixture);
        if (skin) Debug.Log("SKIN_BUNDLE_OK " + fixture);
    }
}

// The .NET process writes this fixture before Unity starts.
sealed class IndependentBuilder : IFixtureBuilder
{
    public string Name { get; }
    public IndependentBuilder(string compression) => Name = "unilacrum-" + compression;
    public string Build(string sourceUlac, string asset, string output) =>
        Path.Combine(output, Path.GetFileNameWithoutExtension(sourceUlac).ToLowerInvariant());
}
