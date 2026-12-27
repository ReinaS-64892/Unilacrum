// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.IO;
using System.Numerics;
using Unilacrum;

class Exchange
{
    static void Main(string[] args)
    {
        var scene = new SceneDocument();
        var root = scene.AddNode("room", "Room");
        scene.AddNode("lamp", "Lamp", root.Id).LocalPosition = new Vector3(1, 2, 0);
        var mesh = scene.AddMesh("tetra", new[]
        {
            new Vector3(0, 1, 0), new Vector3(-1, -1, -1),
            new Vector3(1, -1, -1), new Vector3(0, -1, 1)
        }, new[] { 0, 2, 1, 0, 3, 2, 0, 1, 3, 1, 2, 3 });
        var mat = scene.AddMaterial("coral", new Vector3(1, .25f, .125f));
        foreach (int side in new[] { -1, 1 })
        {
            var node = scene.AddNode(side < 0 ? "left" : "right", "Tetrahedron", root.Id);
            node.LocalPosition = new Vector3(side * 1.5f, 0, 0);
            node.MeshId = mesh.Id;
            node.MaterialId = mat.Id;
        }
        using (var buffer = new MemoryStream())
        {
            ScenePackage.Write(buffer, scene);
            buffer.Position = 0;
            var copy = ScenePackage.Read(buffer);
            var lamp = copy.Nodes[1];
            if (lamp.ParentId != root.Id || lamp.LocalPosition != new Vector3(1, 2, 0))
                throw new InvalidDataException("Round-trip failed.");
            Console.WriteLine($"{copy.Nodes[0].Name}/{lamp.Name} {lamp.LocalPosition}");
            if (copy.Meshes["tetra"].Triangles.Count != 12 || copy.Materials["coral"].BaseColor != mat.BaseColor)
                throw new InvalidDataException("Resource round-trip failed.");
            Console.WriteLine("Two tetrahedra sharing one mesh and one material.");
            if (args.Length == 1)
                using (var output = File.Open(args[0], FileMode.CreateNew))
                    buffer.WriteTo(output);
        }
    }
}
