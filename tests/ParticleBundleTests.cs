// SPDX-License-Identifier: AGPL-3.0-or-later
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
    public void TriggerSlotsDistinguishTransformAndColliderInstancesOnTheSameNode()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Emitter");
        root.AddSnapshot(Component(0, false));
        foreach (string type in new[] { "BoxCollider", "SphereCollider", "CapsuleCollider" })
            root.AddSnapshot(new ObjectSnapshot("AvatarComponent." + type, type, [],
                "UnityEngine", "UnityEngine.PhysicsModule.dll"));
        var plan = Plan(scene);
        long Resolve(string id) => plan.Components.Resolve(plan, F.Reference("data", "PPtr<Component>", id));
        Assert.Equal(0, Resolve(""));
        Assert.Equal(plan.Nodes[root.Id].Transform, Resolve(root.Id));
        foreach (var collider in plan.Components.All.Skip(1))
            Assert.Equal(collider.Path, Resolve(collider.Snapshot.Key));
        Assert.Throws<InvalidDataException>(() => Resolve("missing"));
        Assert.Throws<InvalidDataException>(() => Resolve("AvatarComponent.0"));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(3, false, false)]
    public void EmitsOnlyTheActiveParticleCurveKeys(int mode, bool max, bool min)
    {
        var delay = ComponentLayout.Native(198).Fields.Single(f => f.Name == "startDelay");
        F Float(string name, float value) => F.Scalar(name, "float", value);
        F Int(string name) => F.Scalar(name, "int", 0);
        F Curve(string name, int count) => F.Group(name, "AnimationCurve", [
            F.Group("m_Curve", "vector", Enumerable.Range(0, count).Select(i => F.Group("data", "Keyframe", [
                Float("time", i), Float("value", i + 1), Float("inSlope", 0), Float("outSlope", 0),
                Int("weightedMode"), Float("inWeight", 0), Float("outWeight", 0)
            ])), "Keyframe"), Int("m_PreInfinity"), Int("m_PostInfinity"), Int("m_RotationOrder")
        ]);
        var source = F.Group("startDelay", "MinMaxCurve", [
            F.Scalar("minMaxState", "ushort", (ulong)mode), Float("scalar", 1), Float("minScalar", .5f),
            Curve("maxCurve", 2), Curve("minCurve", 1)
        ]);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        delay.Encode(writer, source);
        // Two curve headers (count + three settings) follow the mode and scalars.
        Assert.Equal(12 + 2 * 16 + 28 * ((max ? 2 : 0) + (min ? 1 : 0)), output.Length);
        Assert.Equal(2, source["maxCurve"]["m_Curve"].Children.Count);
        Assert.Single(source["minCurve"]["m_Curve"].Children);
    }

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

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    [InlineData(2, false, false)]
    [InlineData(3, true, true)]
    [InlineData(4, true, false)]
    public void ResetsOnlyInactiveParticleGradients(int mode, bool max, bool min)
    {
        var initial = ComponentLayout.Native(198).Fields.Single(f => f.Name == "InitialModule");
        var color = initial.Members.Single(f => f.Name == "startColor");
        F Color(string name, float value) => F.Group(name, "Color", "rgba".Select(c =>
            F.Scalar(c.ToString(), "float", value)));
        F Gradient(string name) => F.Group(name, "Gradient",
            Enumerable.Range(0, 8).Select(i => Color("key" + i, i < 2 ? .5f : .25f))
                .Concat(new[] { "ctime", "atime" }.SelectMany(prefix => Enumerable.Range(0, 8)
                    .Select(i => F.Scalar(prefix + i, "ushort", i == 1 ? 65535UL : 0UL))))
                .Concat([F.Scalar("m_Mode", "byte", 1UL), F.Scalar("m_ColorSpace", "sbyte", 1L),
                    F.Scalar("m_NumColorKeys", "byte", 2UL), F.Scalar("m_NumAlphaKeys", "byte", 2UL)]));
        var source = F.Group("startColor", "MinMaxGradient", [
            F.Scalar("minMaxState", "ushort", (ulong)mode), Color("minColor", .125f), Color("maxColor", .75f),
            Gradient("maxGradient"), Gradient("minGradient")
        ]);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        color.Encode(writer, source);
        var data = output.ToArray();
        const int gradientSize = 8 * 16 + 16 * 2 + 4;
        Assert.Equal(36 + 2 * gradientSize, data.Length);
        Assert.Equal(.125f, BitConverter.ToSingle(data, 4));
        Assert.Equal(.75f, BitConverter.ToSingle(data, 20));
        void Check(int offset, bool active)
        {
            Assert.Equal(active ? .5f : 1f, BitConverter.ToSingle(data, offset));
            Assert.Equal(active ? .25f : 0f, BitConverter.ToSingle(data, offset + 7 * 16));
            Assert.Equal(ushort.MaxValue, BitConverter.ToUInt16(data, offset + 8 * 16 + 2));
            Assert.Equal(active ? (byte)1 : byte.MaxValue, data[offset + gradientSize - 3]);
        }
        Check(36, max);
        Check(36 + gradientSize, min);
        Assert.Equal(.25f, source["maxGradient"]["key7"]["r"].GetValue<float>());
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
    public void ResolvesDefaultMeshesUsedOnlyByParticles()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Sparks");
        scene.AddMesh("sphere", [], []);
        var mesh = F.Reference("m_Mesh", "PPtr<Mesh>", "sphere");
        root.AddSnapshot(new ObjectSnapshot("AvatarMesh.sphere", "Mesh",
            [F.Scalar("defaultResourceId", "long", 10207L)]));
        root.AddSnapshot(Component(0, false, F.Group("ShapeModule", "ShapeModule", [mesh])));
        root.AddSnapshot(Component(1, true, mesh));
        var plan = Plan(scene);
        Assert.Empty(plan.Meshes);
        Assert.Empty(plan.ComponentMeshes);
        Assert.Equal(10207L, Assert.Single(plan.DefaultMeshIds));
        var link = plan.ComponentReference(mesh);
        Assert.Equal(1, link.File);
        Assert.Equal(10207L, link.Path);
        Assert.Equal(0, plan.ComponentReference(F.Reference("m_Mesh", "PPtr<Mesh>", "")).File);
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
