// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
            Reference(w, item.FilterMesh != 0 ? item.FilterReference : item.MeshReference);
        }

        static void RendererBase(BinaryWriter w, NodeReferences item, SceneNode node, PrefabPlan plan)
        {
            Reference(w, item.GameObject);
            w.Write(node.RendererEnabled);
            void Materials()
            {
                w.Write(item.MaterialSlots.Count);
                foreach (var slot in item.MaterialSlots) Reference(w, slot);
            }
            if (plan.IsAvatar && node.Snapshots.TryGetValue("Renderer.settings", out var settings))
            {
                string type = item.SkinnedMeshRenderer != 0 ? "SkinnedMeshRenderer" : "MeshRenderer";
                if (settings.TypeName != type || settings.Fields.Count != TypeTree.RendererFields.Length - 2)
                    throw new InvalidDataException($"Invalid {type} settings.");
                int index = 0;
                foreach (var field in TypeTree.RendererFields)
                {
                    if (field.Name == "m_Enabled") continue;
                    if (field.Name == "m_Materials") Materials();
                    else field.Encode(w, settings.Fields[index++], value => plan.Components.Resolve(plan, value), type);
                }
                return;
            }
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
            Materials();
            w.Write(0); // Static batch
            Reference(w, 0); Reference(w, 0); Reference(w, 0);
            w.Write(0L); // Sorting layer and order
        }

        static void Renderer(BinaryWriter w, NodeReferences item, SceneNode node, PrefabPlan plan)
        {
            RendererBase(w, item, node, plan);
            Reference(w, 0); Reference(w, 0);
        }

        internal static int Texture(BinaryWriter w, SceneTexture image, ObjectSnapshot? settings, PackedTexture packed, bool deferPixels = false)
        {
            bool cube = settings?.TypeName == "Cubemap";
            if (cube && packed.Data == null) throw new InvalidDataException("Missing cubemap faces.");
            if (!cube && settings != null && settings.TypeName != "Texture2D")
                throw new InvalidDataException("Invalid avatar texture settings.");
            SnapshotField? Optional(string name) => settings?.Fields.SingleOrDefault(f => f.Name == name);
            bool Flag(string name, bool fallback = false) => Optional(name)?.GetValue<bool>() ?? fallback;
            int Number(string name) => Optional(name) is { } field ? CapturedInt(field) : 0;
            int wrap = Number("m_WrapW");
            if ((uint)wrap > (uint)TextureWrap.MirrorOnce)
                throw new InvalidDataException("Invalid W texture wrap mode.");
            Text(w, image.Name);
            w.Write(Flag("m_IsAlphaChannelOptional")); Align(w, 4);
            ReadOnlySpan<byte> pixels = packed.Data == null ? image.Rgba32 : packed.Data;
            int count = cube ? 6 : 1;
            int levels = cube ? CubeLevels(image) : image.MipCount;
            w.Write(cube ? image.Height : image.Width); w.Write(image.Height); w.Write(pixels.Length / count);
            w.Write(0); w.Write(packed.Half ? 17 : packed.Format == 0 ? 4 : (int)packed.Format); w.Write(levels);
            w.Write(Flag("m_IsReadable", true)); w.Write(false);
            w.Write(Flag("m_IgnoreMipmapLimit", true)); Align(w, 4);
            Text(w, Optional("m_MipmapLimitGroupName")?.GetValue<string>() ?? "");
            w.Write(levels > 1 && Flag("m_StreamingMipmaps")); Align(w, 4);
            w.Write(Number("m_StreamingMipmapsPriority"));
            w.Write(count); w.Write(cube ? 4 : 2);
            w.Write((int)image.Filter); w.Write(image.Aniso); w.Write(image.MipBias);
            w.Write((int)image.WrapU); w.Write((int)image.WrapV); w.Write(wrap);
            w.Write(Number("m_LightmapFormat")); w.Write(image.Linear ? 0 : 1);
            w.Write(0); // No platform blob
            w.Write(pixels.Length);
            int split = deferPixels ? checked((int)w.BaseStream.Position) : 0;
            if (!deferPixels) w.Write(pixels);
            w.Write(0L); w.Write(0); Text(w, "");
            if (cube) w.Write(0); // No source texture references in the player.
            return split;
        }

        static void Material(BinaryWriter w, SceneMaterial material, PrefabPlan plan, long shaderId, bool diffuse,
            ObjectSnapshot? settings)
        {
            bool textured = material.Textures.Count != 0;
            bool transparent = material.IsTransparent && !diffuse;
            bool standard = textured || transparent || material.EmissionColor != null || material.Smoothness.HasValue;
            if (diffuse && (material.EmissionColor != null || material.Smoothness.HasValue ||
                (textured && (material.Textures.Count != 1 || material.Textures[0].Property != "DiffuseColor"))))
                throw new NotSupportedException("AvatarDiffuse supports a single diffuse texture and a tint.");
            if (diffuse && settings != null)
            {
                CapturedMaterialHeader(w, material, plan, settings, shaderId, diffuse: true);
                w.Write(0); w.Write(0); // No int or float parameters
                w.Write(1); Text(w, "_Color");
                Vector(w, material.BaseColor); w.Write(material.Opacity);
                w.Write(0); // Texture stacks
                return;
            }
            Text(w, material.Id);
            if (shaderId != 0)
            {
                if (!diffuse && standard) throw new NotSupportedException("The Beacon shader supports only opaque solid colors.");
                Reference(w, shaderId);
            }
            else
            {
                Reference(w, new PlayerReference(standard ? 46L : 10755L, plan.BuiltinExtraFile));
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

        // Only remove a channel when the captured player setting allows it and
        // none of the compiled vertex stages for this mesh declare that input.
        // Keep inputs needed after a material swap, or by a second renderer.
        internal static Dictionary<long, int> MeshVertexInputs(SceneNode root, PrefabPlan plan)
        {
            var stages = new Dictionary<string, int>();
            int Inputs(string material)
            {
                string key = CapturedShaderKey(root, material);
                if (stages.TryGetValue(key, out int cached)) return cached;
                int mask = 0;
                foreach (var pass in root.Snapshots[key]["passes"].Children)
                {
                    var vertex = pass.Children.SingleOrDefault(field => field.Name == "Vertex");
                    if (vertex == null) continue; // GrabPass
                    void Include(SnapshotField attributes)
                    {
                        foreach (var input in attributes.Children)
                        {
                            int attribute = CapturedInt(input);
                            if ((uint)attribute >= 12) throw new InvalidDataException("Invalid mesh vertex input.");
                            mask |= 1 << attribute;
                        }
                    }
                    Include(vertex["attributes"]);
                    if (vertex.Children.SingleOrDefault(f => f.Name == "variants") is { } variants)
                        foreach (var variant in variants.Children)
                            if (variant.Children.SingleOrDefault(f => f.Name == "attributes") is { } inputs)
                                Include(inputs);
                }
                return stages[key] = (mask & 1) != 0 ? mask : -1;
            }
            var slots = plan.Materials.ToDictionary(pair => pair.Value, pair => Inputs(pair.Key));
            var result = new Dictionary<long, int>();
            foreach (var node in plan.Nodes.Values)
            {
                if (node.Mesh == 0 || node.MeshReference.File != 0) continue;
                result.TryGetValue(node.Mesh, out int mask);
                foreach (long path in node.MaterialSlots)
                    mask |= slots.TryGetValue(path, out var inputs) ? inputs : -1;
                result[node.Mesh] = node.MaterialSlots.Count == 0 ? -1 : mask;
            }
            // A slot curve only affects renderers at its binding path. Include
            // all matching siblings and let shared meshes accumulate inputs.
            var animated = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var curve in plan.Playback.AnimatedMaterialCurves())
            {
                string path = curve["path"].GetValue<string>();
                animated.TryGetValue(path, out int mask);
                foreach (var frame in curve["frames"].Children)
                    if (frame["material"].GetValue<string>() is { Length: > 0 } id) mask |= Inputs(id);
                animated[path] = mask;
            }
            if (animated.Count == 0) return result;
            var children = root.Scene.Nodes.ToLookup(node => (node.ParentId, node.Name));
            int unresolved = 0;
            foreach (var (path, inputs) in animated)
            {
                var targets = new[] { root };
                if (path.Length > 0)
                    foreach (string name in path.Split('/'))
                    {
                        targets = targets.SelectMany(node => children[(node.Id, name)]).ToArray();
                        if (targets.Length == 0) break;
                    }
                if (targets.Length == 0) unresolved |= inputs;
                foreach (var target in targets)
                {
                    var node = plan.Nodes[target.Id];
                    if (node.Mesh != 0 && node.MeshReference.File == 0) result[node.Mesh] |= inputs;
                }
            }
            // A controller may be used outside the avatar's root hierarchy.
            if (unresolved != 0)
                foreach (long mesh in result.Keys.ToArray()) result[mesh] |= unresolved;
            return result;
        }

        static void Mesh(BinaryWriter w, SceneMesh mesh, SceneDeformation? skin, ObjectSnapshot? settings,
            bool componentMesh, int inputs)
        {
            if (settings != null && settings.TypeName != "Mesh")
                throw new InvalidDataException("Invalid avatar mesh settings.");
            SnapshotField? Optional(string name) => settings?.Fields.SingleOrDefault(f => f.Name == name);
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
            var influences = WriteDeformation(w, mesh, skin, Optional("shapes"), Optional("m_BonesAABB"));
            w.Write((byte)0); // Uncompressed
            w.Write(mesh.IsReadable);
            w.Write(Optional("m_KeepVertices")?.GetValue<bool>() ?? true);
            w.Write(Optional("m_KeepIndices")?.GetValue<bool>() ?? true);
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
            if (Optional("stripUnusedMeshComponents")?.GetValue<bool>() == true)
                for (int i = 1; i < 12; i++)
                    if ((inputs & (1 << i)) == 0) channels[i] = 0;
            if (influences != null)
            {
                channels[12] = channels[13] = 4;
                if (Optional("dimensions") is { } captured)
                {
                    var dims = captured.GetValue<ReadOnlyMemory<byte>>().Span;
                    if (dims.Length != channels.Length || dims[12] > 4 || dims[13] > 4 ||
                        dims[12] != dims[13] && !(dims[12] == 0 && dims[13] == 1))
                        throw new InvalidDataException("Invalid captured bone channels.");
                    // A single bone can use an implicit weight of one. Promote
                    // to four channels if edited influences no longer fit.
                    int count = dims[13];
                    if (count != 0 && !influences.Where((v, i) => i % 4 >= count).Any(v => v.Weight != 0) &&
                        (dims[12] != 0 || influences.Where((v, i) => i % 4 == 0).All(v => v.Weight == 1)))
                    {
                        channels[12] = dims[12];
                        channels[13] = dims[13];
                    }
                }
            }
            w.Write(channels.Length);
            var streams = Optional("streams")?.GetValue<ReadOnlyMemory<byte>>().ToArray() ?? new byte[channels.Length];
            if (streams.Length != channels.Length || streams.Any(stream => stream >= 4))
                throw new InvalidDataException("Expected a mesh stream index from 0 to 3 for each vertex channel.");
            var strides = new int[4];
            for (int channel = 0; channel < channels.Length; channel++)
            {
                byte dimension = channels[channel];
                int stream = dimension == 0 ? 0 : streams[channel];
                w.Write((byte)stream);
                w.Write((byte)(dimension == 0 ? 0 : strides[stream]));
                w.Write((byte)(channel == 13 && dimension != 0 ? 10 : 0)); // UInt32 bone indices, Float32 otherwise
                w.Write(dimension);
                strides[stream] += 4 * dimension;
            }
            // Each stream starts at a 16-byte boundary relative to the vertex buffer.
            int size = 0;
            foreach (int stride in strides)
                if (stride != 0) size = checked(((size + 15) & ~15) + vertices.Count * stride);
            w.Write(size);
            long buffer = w.BaseStream.Position;
            var low = vertices.Count == 0 ? Vector3.Zero : vertices[0];
            var high = low;
            void Four(Vector4 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.W); }
            for (int stream = 0; stream < strides.Length; stream++)
            {
                if (strides[stream] == 0) continue;
                while ((w.BaseStream.Position - buffer) % 16 != 0) w.Write((byte)0);
                bool Has(int channel) => channels[channel] != 0 && streams[channel] == stream;
                for (int i = 0; i < vertices.Count; i++)
                {
                    if (Has(0))
                    {
                        low = Vector3.Min(low, vertices[i]);
                        high = Vector3.Max(high, vertices[i]);
                        Vector(w, vertices[i]);
                    }
                    if (Has(1)) Vector(w, mesh.Normals[i]);
                    if (Has(2)) Four(mesh.Tangents[i]);
                    if (Has(3)) Four(mesh.Colors[i]);
                    for (int j = 0; j < 8; j++)
                        if (Has(j + 4))
                        {
                            var uv = mesh.GetUVs(j)[i];
                            w.Write(uv.X); w.Write(uv.Y);
                        }
                    if (Has(12))
                        for (int j = 0; j < channels[12]; j++) w.Write(influences![i * 4 + j].Weight);
                    if (Has(13))
                        for (int j = 0; j < channels[13]; j++) w.Write(influences![i * 4 + j].Bone);
                }
            }
            w.Write(new byte[5 * 20 + 5 * 12 + 4]); // Empty packed channels and UV info
            if ((skin?.StaticMeshBounds ?? skin?.Renderer?.MeshBounds) is { } bounds)
            {
                Vector(w, bounds.Center);
                Vector(w, bounds.Extents);
            }
            else Bounds(low, high);
            int usage = Optional("m_MeshUsageFlags") is { } flags ? CapturedInt(flags) : 0;
            if (settings != null)
            {
                if (skin is { StaticMeshBounds: null }) usage |= 1;
                if (componentMesh) usage |= 4; // Also referenced by a particle system
            }
            w.Write(usage);
            w.Write(Optional("m_CookingOptions") is { } cooking ? CapturedInt(cooking) : 30);
            w.Write(0L); // No baked collision meshes
            for (int i = 0; i < 2; i++)
                w.Write(Optional($"m_MeshMetrics[{i}]") is { } metric ? CapturedFloat(metric) : 1f);
            w.Write(0L); w.Write(0); Text(w, ""); // No streamed vertex data
        }
    }
}
