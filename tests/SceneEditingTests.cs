// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.Yaml;
using Xunit;

public class SceneEditingTests
{
    [Fact]
    public void EditAndExportWithLocalReferences()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var script = Path.Combine(dir.FullName, "Follow.cs");
            File.WriteAllText(script + ".meta", "fileFormatVersion: 2\nguid: abcdef0123456789abcdef0123456789\n");
            var scene = new SceneDocument();
            var root = scene.CreateGameObject("Rig");
            var tip = root.CreateChild("Arm").CreateChild("Tip");
            tip.LocalPosition = Vector3.UnitY;
            var box = tip.AddBoxCollider(Vector3.One, isTrigger: true);
            root.AddScript(script, ("target", tip.TransformReference), ("hit", box.Reference));
            using var stream = new MemoryStream();
            ScenePackage.Write(stream, scene);
            stream.Position = 0;
            var copy = ScenePackage.Read(stream);
            var path = Path.Combine(dir.FullName, "Rig.prefab");
            copy.SavePrefab(path);
            Assert.Throws<IOException>(() => copy.SavePrefab(path));
            using var input = File.OpenRead(path);
            var edited = SceneYaml.Import(UnityYamlFile.Read(input)).Document;
            var rig = edited.Roots.Single();
            var child = rig.Find("Arm/Tip")!;
            var fields = rig.GetComponent("MonoBehaviour")!.Properties;
            Assert.Equal(child.TransformReference["fileID"].Scalar, fields["target"]["fileID"].Scalar);
            Assert.Equal(child.GetComponent("BoxCollider")!.Reference["fileID"].Scalar, fields["hit"]["fileID"].Scalar);
            child.SetParent(rig);
            Assert.Equal(Vector3.UnitY, rig.Find("Tip")!.LocalPosition);
            rig.CreateChild("Extra");
            edited.Validate();
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RejectsCyclesAndForeignObjects()
    {
        var a = new SceneDocument().CreateGameObject("A");
        var b = new SceneDocument().CreateGameObject("B");
        Assert.Throws<InvalidOperationException>(() => a.SetParent(a.CreateChild("Child")));
        Assert.Throws<ArgumentException>(() => a.SetParent(b));
        Assert.Throws<ArgumentException>(() => a.AddComponent(114, "MonoBehaviour",
            ("targets", ComponentValue.Sequence(b.GameObjectReference))));
        Assert.Empty(a.Components);
    }
}
