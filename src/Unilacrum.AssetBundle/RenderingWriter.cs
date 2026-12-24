using System;
using System.IO;
using System.Numerics;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static void Collider(BinaryWriter w, NodeReferences item)
        {
            Reference(w, item.GameObject);
            Reference(w, 0); // Default physics material
            w.Write(0L); // Include and exclude layer masks
            w.Write(0); // Override priority
            w.Write(false); // Trigger
            w.Write(false); // Provide contacts
            Align(w, 4);
            w.Write(true); // Enabled
            Align(w, 4);
            w.Write(false); // Convex
            Align(w, 4);
            w.Write(30); // Default mesh cooking options
            Reference(w, item.FilterMesh != 0 ? item.FilterMesh : item.Mesh);
        }

        static void RendererBase(BinaryWriter w, NodeReferences item, bool enabled)
        {
            Reference(w, item.GameObject);
            w.Write(enabled);
            w.Write(new byte[] { 1, 1, 1, 0 }); // Shadows, receive, occlusion, static caster
            w.Write(new byte[] { 1, 1, 1 }); // Motion vectors, light and reflection probes
            w.Write(new byte[] { 2, 0, 0, 1 }); // Ray tracing mode and build options
            w.Write(true); // Small mesh culling
            Align(w, 4);
            w.Write(1); // Rendering layer mask
            w.Write(0); // Priority
            w.Write(-1); // Both lightmap indices unset
            for (int i = 0; i < 2; i++)
            {
                w.Write(1f); w.Write(1f); w.Write(0f); w.Write(0f);
            }
            w.Write(item.MaterialSlots.Count);
            foreach (var slot in item.MaterialSlots) Reference(w, slot);
            w.Write(0); // Static batch
            Reference(w, 0); Reference(w, 0); Reference(w, 0);
            w.Write(0L); // Sorting layer and order
        }

        static void Renderer(BinaryWriter w, NodeReferences item, bool enabled)
        {
            RendererBase(w, item, enabled);
            Reference(w, 0); Reference(w, 0);
        }

        static void Texture(BinaryWriter w, SceneTexture image)
        {
            Text(w, image.Name);
            w.Write(0); // Keep alpha
            w.Write(image.Width); w.Write(image.Height); w.Write(image.Rgba32.Length);
            w.Write(0); w.Write(4); w.Write(image.MipCount); // No stripped levels, RGBA32
            w.Write(true); w.Write(false); w.Write(true); Align(w, 4);
            Text(w, "");
            w.Write(0L); // No streaming
            w.Write(1); w.Write(2); // One 2D image
            w.Write((int)image.Filter); w.Write(image.Aniso); w.Write(image.MipBias);
            w.Write((int)image.WrapU); w.Write((int)image.WrapV); w.Write(0);
            w.Write(0); w.Write(image.Linear ? 0 : 1);
            w.Write(0); // No platform blob
            w.Write(image.Rgba32.Length); w.Write(image.Rgba32);
            w.Write(0L); w.Write(0); Text(w, "");
        }

        static void Material(BinaryWriter w, SceneMaterial material, PrefabPlan plan, long shaderId, bool diffuse)
        {
            Text(w, material.Id);
            bool textured = material.Textures.Count != 0;
            bool transparent = material.IsTransparent && !diffuse;
            bool standard = textured || transparent || material.EmissionColor != null || material.Smoothness.HasValue;
            if (shaderId != 0)
            {
                if (!diffuse && standard) throw new NotSupportedException("The Beacon shader supports only opaque solid colors.");
                if (diffuse && (material.EmissionColor != null || material.Smoothness.HasValue ||
                    (textured && (material.Textures.Count != 1 || material.Textures[0].Property != "DiffuseColor"))))
                    throw new NotSupportedException("AvatarDiffuse supports a single diffuse texture and a tint.");
                Reference(w, shaderId);
            }
            else
            {
                w.Write(1);
                w.Write(standard ? 46L : 10755L); // Built-in Standard or Unlit/Color
            }
            w.Write((transparent ? 1 : 0) + (material.EmitsLight ? 1 : 0) + (material.NormalScale.HasValue ? 1 : 0));
            if (transparent) Text(w, "_ALPHAPREMULTIPLY_ON");
            if (material.EmitsLight) Text(w, "_EMISSION");
            if (material.NormalScale.HasValue) Text(w, "_NORMALMAP");
            w.Write(0); // Invalid keywords
            w.Write(material.EmitsLight ? (int)material.EmissionMode : 4); // Realtime, baked, or black
            w.Write(0); // Instancing and double-sided GI
            w.Write(transparent ? 3000 : -1);
            w.Write(transparent ? 1 : 0);
            if (transparent) { Text(w, "RenderType"); Text(w, "Transparent"); }
            w.Write(0); // Disabled passes
            w.Write(material.Textures.Count);
            foreach (var binding in material.Textures)
            {
                Text(w, binding.IsNormalMap ? "_BumpMap" : binding.Property == "EmissiveColor" ? "_EmissionMap" : "_MainTex");
                Reference(w, plan.Textures[binding.Id]);
                var uv = binding.MaterialUVTransform;
                w.Write(uv.M11); w.Write(uv.M22); w.Write(uv.M31); w.Write(uv.M32);
            }
            w.Write(0); // Ints
            w.Write((transparent ? 4 : 0) + (material.Smoothness.HasValue ? 1 : 0) + (material.NormalScale.HasValue ? 1 : 0));
            if (material.NormalScale is float scale)
            {
                Text(w, "_BumpScale"); w.Write(scale);
            }
            if (material.Smoothness is float smoothness)
            {
                Text(w, "_Glossiness"); w.Write(smoothness);
            }
            if (transparent)
            {
                Text(w, "_DstBlend"); w.Write(10f);
                Text(w, "_Mode"); w.Write(3f);
                Text(w, "_SrcBlend"); w.Write(1f);
                Text(w, "_ZWrite"); w.Write(0f);
            }
            w.Write(material.EmissionColor != null ? 2 : 1);
            Text(w, "_Color");
            Vector(w, material.BaseColor);
            w.Write(material.Opacity);
            if (material.EmissionColor is { } e)
            {
                Text(w, "_EmissionColor");
                w.Write(e.X); w.Write(e.Y); w.Write(e.Z); w.Write(e.W);
            }
            w.Write(0); // Texture stacks
        }

        static void Mesh(BinaryWriter w, SceneMesh mesh, SceneDeformation? skin = null)
        {
            var vertices = mesh.Vertices;
            int width = mesh.Uses32BitIndices ? 4 : 2;
            void Bounds(Vector3 min, Vector3 max)
            {
                Vector(w, min * .5f + max * .5f);
                Vector(w, max * .5f - min * .5f);
            }
            Text(w, mesh.Name);
            w.Write(mesh.SubMeshIndexCounts.Count);
            int start = 0;
            foreach (int count in mesh.SubMeshIndexCounts)
            {
                int first = vertices.Count, last = -1;
                var min = new Vector3(float.MaxValue);
                var max = new Vector3(float.MinValue);
                for (int i = start; i < start + count; i++)
                {
                    int index = mesh.Triangles[i];
                    first = Math.Min(first, index);
                    last = Math.Max(last, index);
                    min = Vector3.Min(min, vertices[index]);
                    max = Vector3.Max(max, vertices[index]);
                }
                w.Write(checked(start * width)); w.Write(count);
                w.Write(0); w.Write(0); // Triangles, base vertex
                w.Write(count == 0 ? 0 : first);
                w.Write(count == 0 ? 0 : last - first + 1);
                if (count == 0) min = max = Vector3.Zero;
                Bounds(min, max);
                start += count;
            }
            var influences = WriteDeformation(w, mesh, skin);
            w.Write(new byte[] { 0, mesh.IsReadable ? (byte)1 : (byte)0, 1, 1 }); // Uncompressed
            w.Write(width == 4 ? 1 : 0);
            w.Write(checked(mesh.Triangles.Count * width));
            foreach (int index in mesh.Triangles)
                if (width == 4) w.Write(index); else w.Write((ushort)index);
            Align(w, 4);
            w.Write(vertices.Count);
            var channels = new byte[14];
            channels[0] = 3;
            if (mesh.Normals.Count > 0) channels[1] = 3;
            if (mesh.Tangents.Count > 0) channels[2] = 4;
            if (mesh.Colors.Count > 0) channels[3] = 4;
            for (int i = 0; i < 8; i++)
                if (mesh.GetUVs(i).Count > 0) channels[i + 4] = 2;
            if (influences != null) channels[12] = channels[13] = 4;
            w.Write(channels.Length);
            int stride = 0;
            for (int channel = 0; channel < channels.Length; channel++)
            {
                byte dimension = channels[channel];
                w.Write((byte)0); // One interleaved stream
                w.Write((byte)(dimension == 0 ? 0 : stride));
                w.Write((byte)(channel == 13 && dimension != 0 ? 10 : 0)); // UInt32 bone indices, Float32 otherwise
                w.Write(dimension);
                stride += 4 * dimension;
            }
            w.Write(checked(vertices.Count * stride));
            var low = vertices.Count == 0 ? Vector3.Zero : vertices[0];
            var high = low;
            void Four(Vector4 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.W); }
            for (int i = 0; i < vertices.Count; i++)
            {
                low = Vector3.Min(low, vertices[i]);
                high = Vector3.Max(high, vertices[i]);
                Vector(w, vertices[i]);
                if (channels[1] != 0) Vector(w, mesh.Normals[i]);
                if (channels[2] != 0) Four(mesh.Tangents[i]);
                if (channels[3] != 0) Four(mesh.Colors[i]);
                for (int j = 0; j < 8; j++)
                    if (channels[j + 4] != 0)
                    {
                        var uv = mesh.GetUVs(j)[i];
                        w.Write(uv.X); w.Write(uv.Y);
                    }
                if (influences != null)
                {
                    for (int j = 0; j < 4; j++) w.Write(influences[i * 4 + j].Weight);
                    for (int j = 0; j < 4; j++) w.Write(influences[i * 4 + j].Bone);
                }
            }
            w.Write(new byte[5 * 20 + 5 * 12 + 4]); // Empty packed channels and UV info
            if ((skin?.StaticMeshBounds ?? skin?.Renderer?.MeshBounds) is { } bounds)
            {
                Vector(w, bounds.Center);
                Vector(w, bounds.Extents);
            }
            else Bounds(low, high);
            w.Write(0); w.Write(30); // Usage and cooking options
            w.Write(0L); // No baked collision meshes
            w.Write(1f); w.Write(1f); // UV metrics
            w.Write(0L); w.Write(0); Text(w, ""); // No streamed vertex data
        }
    }
}
