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
            var slots = renderer ? renderer.sharedMaterials.Select(m =>
                m ? Snapshot.Intern(materials, m) : -1).ToArray() : System.Array.Empty<int>();
            int index = result.nodes.Count;
            result.nodes.Add(new Node
            {
                parent = parent, name = go.name, tag = go.tag, layer = go.layer, active = go.activeSelf,
                position = XYZ(t.localPosition), scale = XYZ(t.localScale),
                rotation = new[] { q.x, q.y, q.z, q.w },
                components = go.GetComponents<Component>().Select(c => c ? c.GetType().Name : "<missing>").ToArray(),
                mesh = mesh ? Snapshot.Intern(meshes, mesh) : -1,
                rendererEnabled = renderer && renderer.enabled,
                slots = slots, material = slots.Length == 0 ? -1 : slots[0]
            });
            foreach (Transform child in t) Visit(child, index);
        }

        Visit(root.transform, -1);
        foreach (var mesh in meshes)
        {
            var geometry = new Geometry
            {
                vertices = mesh.vertices.SelectMany(XYZ).ToArray(), triangles = mesh.triangles,
                normals = mesh.normals.SelectMany(XYZ).ToArray(),
                tangents = mesh.tangents.SelectMany(v => new[] { v.x, v.y, v.z, v.w }).ToArray(),
                colors = mesh.colors.SelectMany(c => new[] { c.r, c.g, c.b, c.a }).ToArray(),
                indexCounts = Enumerable.Range(0, mesh.subMeshCount).Select(i => (int)mesh.GetIndexCount(i)).ToArray(),
                uvCounts = new int[8]
            };
            var uv = new List<float>();
            var channel = new List<Vector2>();
            for (int i = 0; i < 8; i++)
            {
                mesh.GetUVs(i, channel);
                geometry.uvCounts[i] = channel.Count;
                foreach (var pair in channel) { uv.Add(pair.x); uv.Add(pair.y); }
            }
            geometry.uv = uv.ToArray();
            result.meshes.Add(geometry);
        }
        foreach (var material in materials)
        {
            var color = RoomFixture.SavedColor(material);
            result.materials.Add(new Surface { shader = material.shader.name,
                color = new[] { color.r, color.g, color.b, color.a } });
        }
        return result;
    }
}
