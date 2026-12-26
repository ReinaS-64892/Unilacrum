using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class ParticleBundleTests
{
    static ObjectSnapshot Component(int i, bool renderer, params F[] fields) =>
        new("AvatarComponent." + i, renderer ? "ParticleSystemRenderer" : "ParticleSystem", fields,
            "UnityEngine", "UnityEngine.ParticleSystemModule.dll");

    static PrefabPlan Plan(SceneDocument scene) => new(scene, BundleTarget.StandaloneWindows64, true);

    [Fact]
    public void OmitsOnlyInspectorLabelsFromCustomParticleData()
    {
        var module = ComponentLayout.Native(198)!.Fields.Single(f => f.Name == "CustomDataModule");
        F Data(TypeTree.PlayerField field)
        {
            if (field.Element != null) return F.Group(field.Name, field.Source, [], field.Element.Source);
            if (field.Members.Length != 0) return F.Group(field.Name, field.Source, field.Members.Select(Data));
            object value = field.Source switch
            {
                "bool" => true, "int" or "sbyte" => 1L, "byte" or "ushort" => 2UL, "float" => .75f,
                _ => throw new InvalidDataException(field.Name)
            };
            return F.Scalar(field.Name, field.Source, value);
        }
        byte[] Encode(IEnumerable<F> fields)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            module.Encode(writer, F.Group(module.Name, module.Source, fields));
            return buffer.ToArray();
        }
        var player = module.Members.Select(Data).ToArray();
        var editor = new List<F>();
        foreach (var field in player)
        {
            editor.Add(field);
            if (field.Name.StartsWith("color") || field.Name.StartsWith("vector") && field.Name.Contains('_'))
            {
                string label = field.Name.Replace("color", "colorLabel").Replace("vector", "vectorLabel");
                editor.Add(F.Scalar(label, "string", "Inspector caption"));
            }
        }
        Assert.Equal(15, player.Length);
        Assert.Equal(25, editor.Count);
        Assert.Equal(Encode(player), Encode(editor));
        Assert.Throws<InvalidDataException>(() => Encode(editor.SkipLast(1)));
        editor[^1] = F.Reference("vectorLabel1_3", "string", "other");
        Assert.Throws<InvalidDataException>(() => Encode(editor));
        editor[^1] = F.Scalar("unknown", "string", "");
        Assert.Throws<InvalidDataException>(() => Encode(editor));
    }

    [Fact]
    public void IncludesResourcesUsedOnlyByParticleSystemsAndSharesThemAcrossEmitters()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        var child = root.CreateChild("Sparks");
        scene.AddMaterial("sheet", Vector3.One);
        scene.AddMesh("triangle", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        var mesh = F.Reference("m_Mesh", "PPtr<Mesh>", "triangle");
        var slot = F.Reference("data", "PPtr<Material>", "sheet");
        var slots = F.Group("m_Materials", "vector", [slot, F.Reference("data", slot.TypeName, "")], slot.TypeName);
        root.AddSnapshot(Component(0, false, F.Group("ShapeModule", "ShapeModule", [mesh])));
        root.AddSnapshot(Component(1, true, slots));
        child.AddSnapshot(Component(2, false));
        child.AddSnapshot(Component(3, true, slots, mesh));
        var plan = Plan(scene);
        var components = plan.Components;
        Assert.Empty(components.Scripts);
        Assert.Equal(4, components.All.Count());
        Assert.Equal(4, components.All.Select(c => c.Path).Distinct().Count());
        Assert.Equal(Assert.Single(plan.Materials).Value, components.Resolve(plan, slot));
        Assert.Equal(Assert.Single(plan.Meshes).Value, components.Resolve(plan, mesh));
        Assert.Equal(components.ByOwner[plan.Nodes[child.Id].GameObject].First().Path,
            components.Resolve(plan, F.Reference("emitter", "PPtr<ParticleSystem>", "AvatarComponent.2")));
        Assert.Throws<InvalidDataException>(() =>
            components.Resolve(plan, F.Reference("emitter", "PPtr<ParticleSystem>", "AvatarComponent.3")));
    }

    [Fact]
    public void SharesAnUnambiguousDeformedMeshButNeverSelectsBetweenDifferentSkins()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Rig");
        scene.AddMesh("shared", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        scene.AddMaterial("white", Vector3.One);
        var mesh = F.Reference("m_Mesh", "PPtr<Mesh>", "shared");
        root.AddSnapshot(Component(0, false, F.Group("ShapeModule", "ShapeModule", [mesh])));
        root.AddSnapshot(Component(1, true, mesh));
        SceneNode Skin(string name, Vector3 delta)
        {
            var node = root.CreateChild(name);
            node.MeshId = "shared";
            node.MaterialId = "white";
            node.SetDeformation([], [], [new SceneBlendFrame("Shape", 100, [delta, Vector3.Zero, Vector3.Zero])]);
            return node;
        }
        var first = Skin("First", Vector3.UnitX);
        var plan = Plan(scene);
        Assert.Empty(plan.Meshes);
        Assert.Equal(plan.Nodes[first.Id].Mesh, plan.Components.Resolve(plan, mesh));
        var second = Skin("Second", Vector3.UnitY);
        plan = Plan(scene);
        var plain = plan.Components.Resolve(plan, mesh);
        Assert.Equal(Assert.Single(plan.Meshes).Value, plain);
        Assert.NotEqual(plan.Nodes[first.Id].Mesh, plain);
        Assert.NotEqual(plan.Nodes[second.Id].Mesh, plain);
    }

    [Fact]
    public void ReservesTheLastParticleOnlyMeshBeforeAvatarScripts()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sparks");
        scene.AddMesh("spark", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]);
        root.AddSnapshot(Component(0, false));
        root.AddSnapshot(Component(1, true, F.Reference("m_Mesh", "PPtr<Mesh>", "spark")));
        var plan = Plan(scene);
        var mesh = Assert.Single(plan.Meshes).Value;
        Assert.Equal(0, plan.Nodes[root.Id].Mesh);
        Assert.Equal(plan.Components.All.Max(c => c.Path) + 1, mesh);
        Assert.Equal(mesh + 1, plan.NextPath);
    }

    [Fact]
    public void RejectsOrphanRenderersDuplicateEmittersAndMissingResources()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sample");
        root.AddSnapshot(Component(1, true, F.Reference("m_Mesh", "PPtr<Mesh>", "missing")));
        Assert.Contains("particle system", Assert.Throws<InvalidDataException>(() => Plan(scene)).Message);
        root.AddSnapshot(Component(0, false));
        Assert.Contains("resource", Assert.Throws<InvalidDataException>(() => Plan(scene)).Message);
        root.AddSnapshot(Component(2, false));
        Assert.Contains("particle system", Assert.Throws<InvalidDataException>(() => Plan(scene)).Message);
    }
}
