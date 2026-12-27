// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using Field = Unilacrum.SnapshotField;

public class CapturedShaderTests
{
    const string Key = "AvatarShader.0";
    static readonly AvatarProfile Profile = new(new("Example.dll", "Example", "Descriptor"),
        new("Example.dll", "Example", "Pipeline"), new Vector3(0, 1.4f, .2f));

    static SceneDocument Sample(Field shader)
    {
        var scene = new SceneDocument();
        var node = scene.AddNode("root", "Sample");
        node.MeshId = scene.AddMesh("triangle", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
        scene.AddTexture("pixel", "Shared", 1, 1, [32, 64, 96, 255]);
        node.MaterialId = scene.AddMaterial("paint", Vector3.One, [
            new SceneTextureBinding("pixel", "_MainTex", "", "UV0", Matrix3x2.Identity, embedded: true),
            new SceneTextureBinding("pixel", "_Mask", "", "UV0", Matrix3x2.CreateScale(.5f), embedded: true)
        ]).Id;
        node.AddSnapshot(new ObjectSnapshot("AvatarMaterial.paint", "Material", [shader]));
        return scene;
    }

    static SceneDocument Sample() => Sample(Field.Reference("shader", "Shader", Key));

    [Fact]
    public void KeepsAllVertexInputsForSharedMeshesAcrossRenderersPassesAndVariants()
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        Field Inputs(params int[] indices) => Field.Group("attributes", "vector",
            indices.Select(i => Field.Scalar("data", "int", i)), "int");
        Field Pass(int attribute, params int[] extra) => Field.Group("data", "Pass", [
            Field.Group("Vertex", "D3D11", [
                Inputs(0, attribute), Field.Group("variants", "vector", extra.Select(input =>
                    Field.Group("data", "Variant", [Inputs(0, input)])), "Variant")
            ])
        ]);
        root.AddSnapshot(new ObjectSnapshot(Key, "Shader", [
            Field.Group("passes", "vector", [Pass(1, 2, 5), Pass(4)], "Pass")
        ]));
        var other = root.CreateChild("Second");
        other.MeshId = root.MeshId;
        other.MaterialId = scene.AddMaterial("tinted", Vector3.One).Id;
        root.AddSnapshot(new ObjectSnapshot("AvatarMaterial.tinted", "Material",
            [Field.Reference("shader", "Shader", "AvatarShader.1")]));
        root.AddSnapshot(new ObjectSnapshot("AvatarShader.1", "Shader", [
            Field.Group("passes", "vector", [Pass(3)], "Pass")
        ]));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        var mask = Assert.Single(PrefabBundleWriter.MeshVertexInputs(root, plan));
        Assert.Equal(plan.Nodes[root.Id].Mesh, mask.Key);
        Assert.Equal(0b11_1111, mask.Value);
    }

    [Fact]
    public void LimitsAnimatedVertexInputsToMatchingRenderersAndSharedMeshes()
    {
        var scene = Sample();
        var root = scene.Roots.Single();
        void Shader(string key, params int[] attributes) =>
            root.AddSnapshot(new ObjectSnapshot(key, "Shader", [
                Field.Group("passes", "vector", [Field.Group("data", "Pass", [
                    Field.Group("Vertex", "D3D11", [Field.Group("attributes", "vector",
                        attributes.Select(i => Field.Scalar("data", "int", i)), "int")])
                ])], "Pass")
            ]));
        Shader(Key, 0);
        var parent = root.CreateChild("Body");
        SceneNode Part(string id)
        {
            var part = parent.CreateChild("Part");
            part.MeshId = scene.AddMesh(id, [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [0, 1, 2]).Id;
            part.MaterialId = root.MaterialId;
            return part;
        }
        var first = Part("a");
        var second = Part("b");
        var shared = root.CreateChild("AlsoUsedHere");
        shared.MeshId = first.MeshId;
        shared.MaterialId = root.MaterialId;
        Field Swap(string path, string id, int input)
        {
            scene.AddMaterial(id, Vector3.One);
            string key = "AvatarShader." + id;
            Shader(key, 0, input);
            root.AddSnapshot(new ObjectSnapshot("AvatarMaterial." + id, "Material",
                [Field.Reference("shader", "Shader", key)]));
            return Field.Group("data", "MaterialCurve", [
                Field.Scalar("path", "string", path),
                Field.Group("frames", "vector", [Field.Group("data", "MaterialKey",
                    [Field.Reference("material", "PPtr<Material>", id)])], "MaterialKey")
            ]);
        }
        root.AddSnapshot(new ObjectSnapshot("AvatarPlayback", "PlayableLayers", []));
        root.AddSnapshot(new ObjectSnapshot("AvatarClip.0", "AnimationClip", [
            Field.Group("materialCurves", "vector", [
                Swap("", "rootColor", 3), Swap("Body/Part", "tangent", 2),
                Swap("AlsoUsedHere", "normal", 1), Swap("Missing", "unknown", 4)
            ], "MaterialCurve")
        ]));
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, true);
        var masks = PrefabBundleWriter.MeshVertexInputs(root, plan);
        int common = 1 | 1 << 4;
        Assert.Equal(common | 1 << 3, masks[plan.Nodes[root.Id].Mesh]);
        Assert.Equal(common | 1 << 2 | 1 << 1, masks[plan.Nodes[first.Id].Mesh]);
        Assert.Equal(common | 1 << 2, masks[plan.Nodes[second.Id].Mesh]);
    }

    [Fact]
    public void KeepsNamedBindingsAndSharesImageStorageOnlyForAvatars()
    {
        using var file = new MemoryStream();
        ScenePackage.Write(file, Sample());
        file.Position = 0;
        var scene = ScenePackage.Read(file);
        var material = scene.Materials["paint"];
        Assert.Equal(new[] { "_MainTex", "_Mask" }, material.Textures.Select(b => b.Property));
        Assert.Equal(.5f, material.Textures[1].MaterialUVTransform.M11);
        var plan = new PrefabPlan(scene, BundleTarget.StandaloneWindows64, allowAvatarRoot: true);
        Assert.Equal("pixel", Assert.Single(plan.Textures).Key);
        Assert.Throws<NotSupportedException>(() => new PrefabPlan(scene, BundleTarget.StandaloneWindows64));
    }

    static void Rejects<T>(SceneDocument scene, BundleTarget target = BundleTarget.StandaloneWindows64)
        where T : Exception
    {
        using var output = new MemoryStream();
        Assert.Throws<T>(() => PrefabBundleWriter.Write(output, scene, "sample", target,
            BundleCompression.Lz4HC, Profile));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void RejectsInvalidShaderReferencesBeforePublishing()
    {
        Rejects<InvalidDataException>(Sample());
        foreach (var link in new[] {
            Field.Reference("shader", "Texture2D", Key),
            Field.Reference("shader", "Shader", "AvatarShader.1"),
            Field.Scalar("shader", "Shader", Key)
        })
        {
            var scene = Sample(link);
            scene.Roots.Single().AddSnapshot(new ObjectSnapshot(Key, "Shader", []));
            Rejects<InvalidDataException>(scene);
        }
        var wrongType = Sample();
        wrongType.Roots.Single().AddSnapshot(new ObjectSnapshot(Key, "Material", []));
        Rejects<InvalidDataException>(wrongType);
    }

    [Fact]
    public void RequiresWin64AndRejectsConflictingProfiles()
    {
        var scene = Sample();
        Rejects<NotSupportedException>(scene, BundleTarget.StandaloneLinux64);
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("Unilacrum/AvatarDiffuse", "Shader", []));
        Rejects<InvalidDataException>(scene);
    }
}
