// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Unilacrum.Prefabs;

if (args is not [var project]) throw new ArgumentException("Expected a disposable test project.");
var assets = Directory.CreateDirectory(Path.Combine(project, "Source", "Assets")).FullName;
string Source(string name) => Path.Combine(project, "Assets", name);
string Input(string name) => Path.Combine(assets, name);
foreach (var name in new[] { "Normal.mat", "Alternate.mat", "SampleBase.controller", "Seat.controller", "Switch.controller",
    "Rest.anim", "Bend.anim", "Options.asset", "Toggle.asset", "Parameters.asset", "Switch.png", "Partial.mask", "ControllerOnly.mask" }
    .Concat(Enumerable.Range(0, 8).Select(i => $"Stride{i}.anim")))
{
    File.Copy(Source(name), Input(name));
    File.Copy(Source(name + ".meta"), Input(name + ".meta"));
}
// Only the mesh and model avatar come from the test backend. All playback
// data, including the component file IDs, must come from the YAML documents.
const string guid = "00112233445566778899aabbccddeeff";
File.WriteAllText(Input("Sample.fbx"), "");
File.WriteAllText(Input("Sample.fbx.meta"), "guid: " + guid);
File.WriteAllText(Input("Playback.prefab"), File.ReadAllText(Source("Playback.prefab"))
    .Replace("m_Avatar: {fileID: 0}", $"m_Avatar: {{fileID: 9000000, guid: {guid}, type: 3}}")
    .Replace("m_Mesh: {fileID: 0}", $"m_Mesh: {{fileID: {ModelIds.Mesh("Triangle")}, guid: {guid}, type: 3}}"));
var result = AvatarPrefab.Import(assets, Input("Playback.prefab"), new Triangle(project), includePlayback: true);
if (result.OmittedScripts != 0) throw new InvalidDataException("Fixture omitted a script.");
var scene = result.Scene;
scene.Roots.Single().AddSnapshot(HumanoidRigBuilder.Build(scene));
using var package = File.Open(Path.Combine(project, "Playback.ulac"), FileMode.CreateNew);
ScenePackage.Write(package, scene);

sealed class Triangle(string project) : IModelImportBackend
{
    public string Name => "Synthetic";
    public IReadOnlyCollection<string> Extensions => [".fbx"];

    public SceneDocument Import(string path)
    {
        using var stream = File.OpenRead(Path.Combine(project, "straight.ulac"));
        var scene = ScenePackage.Read(stream);
        var hips = scene.Nodes.Single(n => n.Name == "Hips");
        var body = scene.AddNode("Body", "Body", scene.Roots.Single().Id);
        scene.AddMesh("mesh", [new(-.25f, .9f, 0), new(.25f, .9f, 0), new(0, 1.3f, 0)], [0, 1, 2],
            null, null, null, [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], null, null, null, true, false, "Triangle");
        scene.AddMaterial("material", Vector3.One);
        body.MeshId = "mesh";
        body.MaterialId = "material";
        var bounds = new SceneBounds(Vector3.UnitY, Vector3.One);
        body.SetDeformation([new SceneBone(hips.Id, Matrix4x4.CreateTranslation(-hips.LocalPosition))],
            Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)),
            [new SceneBlendFrame("Smile", 100, [Vector3.Zero, Vector3.Zero, Vector3.UnitY * .25f])],
            hips.Id, new SceneSkinnedRenderer(bounds, bounds, false));
        return scene;
    }
}
