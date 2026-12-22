using System.Collections.Generic;
using System.IO;
using System.Linq;
using BundleCompatibility;
using UnityEngine;

static class BundleCapture
{
    public static Snapshot Read(string asset, GameObject root)
    {
        if (!root) throw new InvalidDataException("Missing GameObject: " + asset);
        var result = new Snapshot { asset = asset };
        var meshes = new List<Mesh>();
        var materials = new List<Material>();
        float[] XYZ(Vector3 v) => new[] { v.x, v.y, v.z };

        void Visit(Transform t, int parent)
        {
            var go = t.gameObject;
            var q = t.localRotation;
            var filter = go.GetComponent<MeshFilter>();
            var mesh = filter ? filter.sharedMesh : null;
            var renderer = go.GetComponent<MeshRenderer>();
            if (renderer && renderer.sharedMaterials.Length != 1)
                throw new InvalidDataException("Expected one material slot: " + go.name);
            var material = renderer ? renderer.sharedMaterial : null;
            int index = result.nodes.Count;
            result.nodes.Add(new Node
            {
                parent = parent, name = go.name, tag = go.tag, layer = go.layer, active = go.activeSelf,
                position = XYZ(t.localPosition), scale = XYZ(t.localScale),
                rotation = new[] { q.x, q.y, q.z, q.w },
                components = go.GetComponents<Component>().Select(c => c ? c.GetType().Name : "<missing>").ToArray(),
                mesh = mesh ? Snapshot.Intern(meshes, mesh) : -1,
                material = material ? Snapshot.Intern(materials, material) : -1
            });
            foreach (Transform child in t) Visit(child, index);
        }

        Visit(root.transform, -1);
        foreach (var mesh in meshes)
            result.meshes.Add(new Geometry { vertices = mesh.vertices.SelectMany(XYZ).ToArray(),
                triangles = mesh.triangles });
        foreach (var material in materials)
        {
            var color = RoomFixture.SavedColor(material);
            result.materials.Add(new Surface { shader = material.shader.name,
                color = new[] { color.r, color.g, color.b, color.a } });
        }
        return result;
    }
}
