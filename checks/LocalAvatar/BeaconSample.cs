// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using Unilacrum;
using V = System.Numerics.Vector3;

public static class BeaconSample
{
    public static void Write(string path)
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("root", "UnilacrumBeacon");
        root.GenericAvatar = new SceneGenericAvatar("Beacon");
        var mesh = scene.AddMesh("diamond", new[] {
            V.UnitY, V.UnitX, V.UnitZ, -V.UnitX, -V.UnitZ, -V.UnitY
        }, new[] { 0, 2, 1, 0, 3, 2, 0, 4, 3, 0, 1, 4, 5, 1, 2, 5, 2, 3, 5, 3, 4, 5, 4, 1 });
        var body = scene.AddNode("body", "Body", root.Id);
        body.LocalPosition = new V(0, .75f, 0);
        body.LocalScale = new V(.4f, .75f, .3f);
        body.MeshId = mesh.Id;
        body.MaterialId = scene.AddMaterial("Teal", new V(.05f, .8f, .7f)).Id;
        using var stream = File.Open(path, FileMode.CreateNew);
        ScenePackage.Write(stream, scene);
    }
}
