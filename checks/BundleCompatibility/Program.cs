using Unilacrum.AssetBundle;
using System.Numerics;
using System.Text.Json;
using BundleCompatibility;
using Unilacrum;
using Unilacrum.Yaml;

var work = args[0];
var target = Enum.Parse<BundleTarget>(args[1]);
using var stream = File.OpenRead(Path.Combine(work, "sample.ulac"));
var hierarchy = new SceneDocument();
var parent = hierarchy.CreateGameObject("Hierarchy");
var child = parent.CreateChild("Joint");
child.LocalPosition = new Vector3(-2, .25f, 4);
child.LocalScale = new Vector3(2, 3, .5f);
child.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .75f);
child.Layer = 5;
child.Tag = "Player";
child.Active = false;
child.CreateChild("Tip").Tag = "Finish";
parent.CreateChild("Joint").Tag = "Respawn";
parent.CreateChild("Camera").Tag = "MainCamera";
parent.CreateChild("Control").Tag = "GameController";
var minimal = new SceneDocument();
minimal.CreateGameObject("Root");
var moved = new SceneDocument();
var pivot = moved.CreateGameObject("Pivot");
pivot.LocalPosition = new Vector3(2.5f, -3, 17);
pivot.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .625f);
pivot.LocalScale = new Vector3(.5f, 3, 2);
pivot.Layer = 5;
pivot.Active = false;
var scenes = new List<SceneDocument> { minimal, moved, hierarchy, ScenePackage.Read(stream) };
if (File.Exists(Path.Combine(work, "input.ulac")))
{
    using var model = File.OpenRead(Path.Combine(work, "input.ulac"));
    var stand = ScenePackage.Read(model);
    if (stand.Roots.Single().Name != "Stand" || stand.Nodes.Count != 5)
        throw new InvalidDataException("Missing FBX transform hierarchy.");
    scenes.Add(stand);
}
foreach (var scene in scenes)
{
    var name = scene.Roots.Single().Name;
    var snapshot = Expected(scene);
    var plan = new PrefabPlan(scene, target);
    File.WriteAllText(Path.Combine(work, name + ".plan.json"),
        JsonSerializer.Serialize(plan, new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
    using (var output = File.Open(Path.Combine(work, name + ".ulac"), FileMode.CreateNew))
        ScenePackage.Write(output, scene);
    if (name != "Room")
    {
        using var input = File.OpenRead(Path.Combine(work, name + ".ulac"));
        var source = ScenePackage.Read(input);
        var key = name.ToLowerInvariant();
        foreach (var mode in new[] { BundleCompression.None, BundleCompression.Lz4 })
        {
            var builder = "unilacrum-" + mode.ToString().ToLowerInvariant();
            var folder = Directory.CreateDirectory(Path.Combine(work, "Bundles", name, builder));
            using var bundle = File.Open(Path.Combine(folder.FullName, key), FileMode.CreateNew);
            PrefabBundleWriter.Write(bundle, source, key, target, mode);
        }
    }
    File.WriteAllText(Path.Combine(work, name + ".expected.json"),
        JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { IncludeFields = true }));
    foreach (var asset in SceneYaml.Export(scene, name + ".prefab"))
    {
        var path = Path.Combine(work, "project", "Assets", asset.Path);
        File.WriteAllText(path, asset.Content!.Source);
        File.WriteAllText(path + ".meta", asset.Metadata!.Source);
    }
}

static Snapshot Expected(SceneDocument scene)
{
    var root = scene.Roots.Single();
    var result = new Snapshot { asset = $"Assets/{root.Name}.prefab" };
    var meshes = new List<string>();
    var materials = new List<string>();
    static float[] XYZ(Vector3 v) => [v.X, v.Y, v.Z];

    void Visit(SceneNode node, int parent)
    {
        var q = node.LocalRotation;
        var item = new Node
        {
            name = node.Name, parent = parent, active = node.Active, layer = node.Layer, tag = node.Tag,
            position = XYZ(node.LocalPosition), scale = XYZ(node.LocalScale),
            rotation = [q.X, q.Y, q.Z, q.W], components = ["Transform"]
        };
        if (node.Components.Count != 0 || node.LinkedRendering != null || node.StaticFlags != 0)
            throw new NotSupportedException("Unsupported fixture component or static flags.");
        if (node.MeshId.Length != 0)
        {
            item.components = ["Transform", "MeshFilter", "MeshRenderer"];
            item.mesh = Snapshot.Intern(meshes, node.MeshId);
            item.material = Snapshot.Intern(materials, node.MaterialId);
        }
        int index = result.nodes.Count;
        result.nodes.Add(item);
        foreach (var child in node.Children) Visit(child, index);
    }

    Visit(root, -1);
    foreach (var id in meshes)
    {
        var mesh = scene.Meshes[id];
        result.meshes.Add(new Geometry { vertices = mesh.Vertices.SelectMany(XYZ).ToArray(),
            triangles = mesh.Triangles.ToArray() });
    }
    foreach (var id in materials)
        result.materials.Add(new Surface { shader = "Unlit/Color", color = [.. XYZ(scene.Materials[id].BaseColor), 1] });
    return result;
}
