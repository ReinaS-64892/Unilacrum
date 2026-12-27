// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BundleCompatibility;
using UnityEngine;

static class BundleCapture
{
    public static Snapshot Textured(string asset, GameObject root, string fixture)
    {
        var material = root.GetComponentInChildren<MeshRenderer>().sharedMaterial;
        var shader = material.shader.name;
        // Resolving the imported map updates Unity’s lazy EmissiveIsBlack flag.
        if (fixture.StartsWith("Glow") && material.HasProperty("_EmissionMap"))
            _ = material.GetTexture("_EmissionMap");
        var copy = new Material(material);
        try
        {
            // Headless builds can omit shader property metadata.
            copy.shader = Shader.Find(shader);
            bool emission = fixture.StartsWith("Glow");
            bool normal = fixture.StartsWith("Bump");
            string property = normal ? "_BumpMap" : emission ? "_EmissionMap" : "_MainTex";
            if (normal && (!material.shaderKeywords.Contains("_NORMALMAP") || !copy.HasProperty("_BumpScale")))
                throw new InvalidDataException("Missing normal map settings in " + asset);
            var image = copy.GetTexture(property) as Texture2D;
            if (emission)
            {
                bool dual = fixture is "GlowDual" or "GlowLegacy";
                bool enabled = fixture != "GlowDark";
                int flags = fixture == "GlowLegacy" ? 2 : enabled ? 1 : 4;
                if (copy.mainTexture != (dual ? image : null) || copy.GetColor("_EmissionColor") != Color.white ||
                    (int)material.globalIlluminationFlags != flags || material.shaderKeywords.Contains("_EMISSION") != enabled)
                    throw new InvalidDataException($"Incorrect emission in {asset} main={copy.mainTexture?.name} map={image?.name} tint={copy.GetColor("_EmissionColor")} flags={material.globalIlluminationFlags} keywords={string.Join(",", material.shaderKeywords)}");
            }
            if (!image || !image.isReadable || image.width != 2 || image.height != 2)
                throw new InvalidDataException("Missing readable Grid texture in " + asset);
            var color = copy.color;
            var scale = copy.GetTextureScale(property);
            var offset = copy.GetTextureOffset(property);
            return new Snapshot
            {
                asset = asset, imageName = image.name,
                imageSettings = new[] { image.width, image.height, image.mipmapCount, image.isDataSRGB ? 1 : 0,
                    (int)image.wrapModeU, (int)image.wrapModeV, (int)image.filterMode, image.anisoLevel },
                pixels = image.GetPixels32().SelectMany(c => new[] { (int)c.r, c.g, c.b, c.a }).ToArray(),
                uvTransform = new[] { scale.x, scale.y, offset.x, offset.y, image.mipMapBias },
                hasNormalMap = normal,
                normalScale = normal ? copy.GetFloat("_BumpScale") : 0,
                materials = { new Surface { shader = shader, color = new[] { color.r, color.g, color.b, color.a } } }
            };
        }
        finally { Object.DestroyImmediate(copy); }
    }

    public static Snapshot Read(string asset, GameObject root, bool includeGeometry = true)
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
            var mesh = includeGeometry && filter ? filter.sharedMesh : null;
            var renderer = go.GetComponent<MeshRenderer>();
            var slots = includeGeometry && renderer ? renderer.sharedMaterials.Select(m =>
                m ? Snapshot.Intern(materials, m) : -1).ToArray() : System.Array.Empty<int>();
            int index = result.nodes.Count;
            var node = new Node
            {
                parent = parent, name = go.name, tag = go.tag, layer = go.layer, active = go.activeSelf,
                position = XYZ(t.localPosition), scale = XYZ(t.localScale),
                rotation = new[] { q.x, q.y, q.z, q.w },
                components = go.GetComponents<Component>().Select(c => c ? c.GetType().Name : "<missing>").ToArray(),
                mesh = mesh ? Snapshot.Intern(meshes, mesh) : -1,
                rendererEnabled = renderer && renderer.enabled,
                slots = slots, material = slots.Length == 0 ? -1 : slots[0]
            };
            var c = t.GetComponent<Camera>();
            var l = t.GetComponent<Light>();
            if (c)
            {
                node.cameraModes = new[] { c.enabled ? 1 : 0, c.orthographic ? 1 : 0, c.usePhysicalProperties ? 1 : 0, (int)c.gateFit };
                node.camera = new[] { c.nearClipPlane, c.farClipPlane, c.fieldOfView, c.orthographicSize,
                    c.focalLength, c.focusDistance, c.sensorSize.x, c.sensorSize.y, c.lensShift.x, c.lensShift.y };
            }
            if (l)
            {
                node.lightModes = new[] { l.enabled ? 1 : 0, (int)l.type, (int)l.shadows, (int)l.lightUnit, (int)l.lightmapBakeType };
                node.light = new[] { l.color.r, l.color.g, l.color.b, l.color.a, l.intensity, l.range,
                    l.spotAngle, l.innerSpotAngle, l.areaSize.x, l.areaSize.y };
            }
            result.nodes.Add(node);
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
