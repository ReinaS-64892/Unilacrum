// SPDX-License-Identifier: AGPL-3.0-or-later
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
var staticShape = new SceneDocument();
var face = staticShape.CreateGameObject("StaticShape");
face.MeshId = staticShape.AddMesh("face", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
face.MaterialId = staticShape.AddMaterial("white", Vector3.One).Id;
face.SetStaticBlendShapes([new SceneBlendFrame("Raise", 100, [Vector3.Zero, Vector3.UnitZ, Vector3.Zero])],
    new SceneBounds(new Vector3(.5f), new Vector3(.5f)));
var dual = face.CreateChild("Dual");
dual.MeshId = face.MeshId;
dual.MaterialId = face.MaterialId;
dual.RetainedMeshFilterId = staticShape.AddMesh("retained", [Vector3.Zero, Vector3.UnitX * 2, Vector3.UnitY], [0, 1, 2]).Id;
dual.SetDeformation([new SceneBone(dual.Id, Matrix4x4.Identity)],
    Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)), []);
var morph = face.CreateChild("Morph");
morph.MeshId = face.MeshId;
morph.MaterialId = face.MaterialId;
morph.SetDeformation([], [], face.Deformation!.Frames);
face.MeshCollider = dual.MeshCollider = morph.MeshCollider = true;
var constraints = new SceneDocument();
var driven = constraints.CreateGameObject("Constraints");
var sourceA = driven.CreateChild("First");
var sourceB = driven.CreateChild("Second");
sourceA.LocalPosition = Vector3.UnitX;
sourceB.LocalPosition = Vector3.UnitY;
var sources = new[] { (sourceA.Id, .25f), (sourceB.Id, .75f) };
foreach (var kind in Enum.GetValues<ConstraintKind>())
{
    var node = driven.CreateChild(kind.ToString());
    node.SetConstraints([new SceneConstraint(kind, ConstraintAxes.X | ConstraintAxes.Z, true, .625f,
        Vector3.UnitX, kind == ConstraintKind.Parent ? Vector3.Zero : Vector3.UnitY, sources,
        kind == ConstraintKind.Parent ? new ParentSettings(ConstraintAxes.Y, Vector3.UnitZ,
            [(Vector3.UnitX, Vector3.Zero), (Vector3.UnitY, Vector3.UnitZ)]) : null,
        kind == ConstraintKind.Aim ? new AimSettings(Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX,
            ConstraintWorldUp.ObjectRotationUp, sourceB.Id) : null)]);
}
driven.CreateChild("Look").LookAt = new SceneLookAt(sourceA.Id, sourceB.Id, 17);
var scenes = new List<SceneDocument> { minimal, moved, hierarchy, ScenePackage.Read(stream), staticShape, constraints };
if (File.Exists(Path.Combine(work, "input.ulac")))
{
    using var model = File.OpenRead(Path.Combine(work, "input.ulac"));
    var stand = ScenePackage.Read(model);
    if (stand.Roots.Single().Name != "Stand" || stand.Nodes.Count != 5)
        throw new InvalidDataException("Missing FBX transform hierarchy.");
    scenes.Add(stand);
    foreach (string fixture in Fixtures.TransparentMaps)
    {
        using var file = File.OpenRead(Path.Combine(work, fixture + ".input.ulac"));
        var imported = ScenePackage.Read(file);
        var material = imported.Materials.Values.Single();
        if (!material.IsTransparent || material.Opacity != 1 || material.Textures.Count != 0)
            throw new InvalidDataException("Expected transparent rendering at full opacity: " + fixture);
        scenes.Add(imported);
    }
    foreach (string fixture in Fixtures.Textured)
    {
        using var texFile = File.OpenRead(Path.Combine(work, fixture + ".input.ulac"));
        var textured = ScenePackage.Read(texFile);
        var links = textured.Materials.Values.Single().Textures;
        if (links.Any(t => t.FileName != "Grid.png")) throw new InvalidDataException("Unexpected texture binding.");
        var id = links.Select(t => t.Id).Distinct().Single();
        // Explicit bottom-up pixels of the four-color image in textured.py.
        textured.AddTexture(id, "Grid", 2, 2, Convert.FromHexString("0000FFFFFFFFFFFFFF0000FF00FF00FF"));
        scenes.Add(textured);
    }
    foreach (string fixture in new[] { "Cam", "SimpleCam", "Lamp", "LampLimits" })
    {
        using var file = File.OpenRead(Path.Combine(work, fixture + ".input.ulac"));
        var imported = ScenePackage.Read(file);
        if (imported.Roots.Single().Name != fixture ||
            imported.Nodes.Count(n => fixture is "Lamp" or "LampLimits" ? n.Light != null : n.Camera != null) != 5)
            throw new InvalidDataException("Missing camera or light: " + fixture);
        scenes.Add(imported);
    }
    foreach (string fixture in new[] { "Colored", "Multi", "MatMode2Hdr", "MatMode2Opacity", "MatMode2Zero", "MatMode2Glow", "MatMode2GlowGlass", "MatMode2GlowOff", "MatMode2Phong", "MatMode2PhongHigh", "MatMode2PhongGlass", "ColliderMulti" })
    {
        using var file = File.OpenRead(Path.Combine(work, fixture + ".input.ulac"));
        var imported = ScenePackage.Read(file);
        var mesh = imported.Meshes.Values.Single();
        if (imported.Roots.Single().Name != fixture || mesh.Normals.Count == 0 || mesh.Tangents.Count == 0 ||
            (fixture == "Colored" ? mesh.Colors.Count == 0 : mesh.SubMeshIndexCounts.Count != 2 || mesh.GetUVs(7).Count == 0))
            throw new InvalidDataException("Missing FBX rendering data: " + fixture);
        if (imported.Nodes.Count(n => n.MeshCollider) != (fixture == "ColliderMulti" ? 1 : 0))
            throw new InvalidDataException("Incorrect generated collider count: " + fixture);
        scenes.Add(imported);
    }
    foreach (string fixture in Fixtures.Skinned)
    {
        using var file = File.OpenRead(Path.Combine(work, fixture + ".input.ulac"));
        var imported = ScenePackage.Read(file);
        var skin = imported.Nodes.Single(n => n.Deformation != null).Deformation!;
        int expected = fixture switch
        {
            "VisibilityOnlyShape" or "NoCluster0" or "NoCluster2" => 0,
            "ExtraBone10" => 1, "Weights" => 6, _ => 2
        };
        if (imported.Roots.Single().Name != fixture || skin.Frames.Count != (fixture == "Inbetween" ? 2 : Fixtures.ShapeCount(fixture)) ||
            skin.Influences.GroupBy(i => i.Vertex).Select(g => g.Count()).DefaultIfEmpty().Max() != expected)
            throw new InvalidDataException("Missing deformation data: " + fixture);
        scenes.Add(imported);
    }
}
foreach (var scene in scenes)
{
    var name = scene.Roots.Single().Name;

    var plan = new PrefabPlan(scene, target);
    File.WriteAllText(Path.Combine(work, name + ".plan.json"),
        JsonSerializer.Serialize(plan, new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
    using (var output = File.Open(Path.Combine(work, name + ".ulac"), FileMode.CreateNew))
        ScenePackage.Write(output, scene);
    using (var input = File.OpenRead(Path.Combine(work, name + ".ulac")))
    {
        var source = ScenePackage.Read(input);
        var key = name.ToLowerInvariant();
        foreach (var mode in new[] { BundleCompression.None, BundleCompression.Lz4, BundleCompression.Lzma })
        {
            var builder = "unilacrum-" + mode.ToString().ToLowerInvariant();
            var folder = Directory.CreateDirectory(Path.Combine(work, "Bundles", name, builder));
            using var bundle = File.Open(Path.Combine(folder.FullName, key), FileMode.CreateNew);
            PrefabBundleWriter.Write(bundle, source, key, target, mode);
        }
    }
    if (scene == constraints) continue; // Checked on an instantiated prefab in BundleSmoke.
    // These fixtures use the FBX itself as the reference for pose and mesh observations.
    if (scene.Textures.Count != 0 || scene.Materials.Values.Any(m => m.IsTransparent || m.EmissionColor != null || m.Smoothness.HasValue) || scene.Nodes.Any(n => n.Deformation != null || n.Camera != null || n.Light != null)) continue;
    var snapshot = Expected(scene);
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
            item.components = node.MeshCollider ? ["Transform", "MeshFilter", "MeshRenderer", "MeshCollider"]
                : ["Transform", "MeshFilter", "MeshRenderer"];
            item.mesh = Snapshot.Intern(meshes, node.MeshId);
            item.rendererEnabled = node.RendererEnabled;
            item.slots = node.MaterialIds.Select(id => Snapshot.Intern(materials, id)).ToArray();
            item.material = item.slots[0];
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
            normals = mesh.Normals.SelectMany(XYZ).ToArray(),
            tangents = mesh.Tangents.SelectMany(v => new[] { v.X, v.Y, v.Z, v.W }).ToArray(),
            colors = mesh.Colors.SelectMany(v => new[] { v.X, v.Y, v.Z, v.W }).ToArray(),
            uvCounts = Enumerable.Range(0, 8).Select(i => mesh.GetUVs(i).Count).ToArray(),
            uv = Enumerable.Range(0, 8).SelectMany(mesh.GetUVs).SelectMany(v => new[] { v.X, v.Y }).ToArray(),
            indexCounts = mesh.SubMeshIndexCounts.ToArray(), triangles = mesh.Triangles.ToArray() });
    }
    foreach (var id in materials)
        result.materials.Add(new Surface { shader = "Unlit/Color", color = [.. XYZ(scene.Materials[id].BaseColor), 1] });
    return result;
}
