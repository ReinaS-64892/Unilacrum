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
        using (var buffer = new MemoryStream())
        {
            ScenePackage.Write(buffer, scene);
            buffer.Position = 0;
            var copy = ScenePackage.Read(buffer);
            var lamp = copy.Nodes[1];
            if (lamp.ParentId != root.Id || lamp.LocalPosition != new Vector3(1, 2, 0))
                throw new InvalidDataException("Round-trip failed.");
            Console.WriteLine($"{copy.Nodes[0].Name}/{lamp.Name} {lamp.LocalPosition}");
            if (args.Length == 1)
                using (var output = File.Open(args[0], FileMode.CreateNew))
                    buffer.WriteTo(output);
        }
    }
}
