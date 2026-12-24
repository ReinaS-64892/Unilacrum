using System;
using System.Collections.Generic;
using System.IO;
using BundleCompatibility;
using UnityEditor;
using UnityEngine;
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
        public string independentBuilder = "Root, Pivot, Hierarchy, Room (none, lz4)";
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
            foreach (var fixture in new[] { "Root", "Pivot", "Hierarchy", "Room" })
                Verify(work, fixture, report);
            if (File.Exists(Path.Combine(work, "input.ulac")))
            {
                report.independentBuilder += ", Stand, Colored, Multi (none, lz4)";
                foreach (string fixture in new[] { "Stand", "Colored", "Multi" })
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

    static void Verify(string work, string fixture, Report report)
    {
        var prefix = Path.Combine(work, fixture);
        var expected = JsonUtility.FromJson<Snapshot>(File.ReadAllText(prefix + ".expected.json"));
        var snapshots = new Dictionary<string, Snapshot> { { "source", expected } };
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

        var asset = expected.asset;
        // Compare the same hierarchy under its destination prefab path.
        if (fixture == "Stand")
            Add("unity-fbx", BundleCapture.Read(asset, AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Stand.fbx")));
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
        Add("import", BundleCapture.Read(asset, prefab));
        if (fixture == "Room") RoomFixture.Check(prefab);
        var builders = new IFixtureBuilder[]
        {
            new EditorBuilder("lz4"), new EditorBuilder("none"),
            new IndependentBuilder("none"), new IndependentBuilder("lz4")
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
                Add(builder.Name, BundleCapture.Read(asset, root));
                if (fixture == "Room") RoomFixture.Check(root);
                if (fixture == "Colored" || fixture == "Multi")
                {
                    var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{fixture}.fbx");
                    TriangleFixture.Compare(fixture, original, root, RoomFixture.SavedColor);
                    NumericChecks.Report($"bundle-{fixture}-{builder.Name}");
                }
            }
            finally { bundle.Unload(true); }
        }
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
