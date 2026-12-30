// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static string CapturedShaderKey(SceneNode root, string material)
        {
            if (!root.Snapshots.TryGetValue("AvatarMaterial." + material, out var data) || data.TypeName != "Material" ||
                data.Fields.SingleOrDefault(f => f.Name == "shader") is not { IsReference: true, TypeName: "Shader" } link ||
                link.Value is not string key || !key.StartsWith("AvatarShader.", StringComparison.Ordinal) ||
                !root.Snapshots.TryGetValue(key, out var shader) || shader.TypeName != "Shader")
                throw new InvalidDataException($"Missing shader reference on '{material}'.");
            return key;
        }

        static void ShaderTags(BinaryWriter w, SnapshotField tags)
        {
            var entries = tags.Children;
            w.Write(entries.Count);
            foreach (var tag in entries)
            {
                Text(w, tag["first"].GetValue<string>());
                Text(w, tag["second"].GetValue<string>());
            }
        }

        static void CapturedMaterialHeader(BinaryWriter w, SceneMaterial material, PrefabPlan plan,
            ObjectSnapshot data, long shader, bool diffuse)
        {
            if (data.TypeName != "Material") throw new InvalidDataException("Expected material settings.");
            SnapshotField? Optional(string name) => data.Fields.SingleOrDefault(f => f.Name == name);
            Text(w, Optional("name")?.GetValue<string>() ?? material.Id);
            Reference(w, shader);
            var keywords = diffuse ? null : Optional("m_ValidKeywords")?.Children;
            w.Write(keywords?.Count ?? 0);
            if (keywords != null)
                foreach (var keyword in keywords) Text(w, keyword.GetValue<string>());
            w.Write(0); // m_InvalidKeywords
            w.Write(Optional("m_LightmapFlags") is { } flags ? CapturedInt(flags) : 4);
            w.Write(Optional("m_EnableInstancingVariants")?.GetValue<bool>() ?? false);
            w.Write(Optional("m_DoubleSidedGI")?.GetValue<bool>() ?? false);
            Align(w, 4);
            w.Write(CapturedInt(data["queue"]));
            ShaderTags(w, data["stringTagMap"]);
            var disabled = data["disabledShaderPasses"].Children;
            w.Write(disabled.Count);
            foreach (var pass in disabled) Text(w, pass.GetValue<string>());
            MaterialTextures(w, material, plan, diffuse ? null : Optional("renderTargets"), Optional("textureSlots"), diffuse);
        }

        static void CapturedMaterial(BinaryWriter w, SceneMaterial material, PrefabPlan plan,
            ObjectSnapshot data, long shader)
        {
            CapturedMaterialHeader(w, material, plan, data, shader, diffuse: false);
            void Values(string key, Action<string, SnapshotField> write)
            {
                var pairs = data[key].Children;
                w.Write(pairs.Count);
                foreach (var pair in pairs)
                {
                    string name = pair["first"].GetValue<string>();
                    Text(w, name);
                    write(name, pair["second"]);
                }
            }
            Values("m_Ints", (_, v) => w.Write(CapturedInt(v)));
            Values("m_Floats", (_, v) => w.Write(CapturedFloat(v)));
            Values("m_Colors", (name, v) =>
            {
                foreach (string component in new[] { "r", "g", "b", "a" })
                {
                    // Disabled particle fades can store 1 / 0 in the reciprocal range.
                    var channel = v[component];
                    if (name == "_CameraFadeParams" && component == "g" && float.IsPositiveInfinity(channel.GetValue<float>()))
                        w.Write(float.PositiveInfinity);
                    else w.Write(CapturedFloat(channel));
                }
            });
            w.Write(0); // Texture stacks
        }

        internal static void MaterialTextures(BinaryWriter w, SceneMaterial material, PrefabPlan plan,
            SnapshotField? targets, SnapshotField? slots, bool diffuse)
        {
            var bindings = new Dictionary<string, (PlayerReference Path, Vector4 UV)>(StringComparer.Ordinal);
            foreach (var binding in material.Textures)
            {
                var uv = binding.MaterialUVTransform;
                string property = diffuse ? "_MainTex" : binding.Property;
                if (!bindings.TryAdd(property, (plan.Textures[binding.Id], new Vector4(uv.M11, uv.M22, uv.M31, uv.M32))))
                    throw new InvalidDataException("Duplicate material texture binding.");
            }
            if (targets != null)
            {
                if (targets.ElementType != "RenderTarget") throw new InvalidDataException("Expected render target bindings.");
                foreach (var entry in targets.Children)
                {
                    string property = entry["property"].GetValue<string>();
                    if (string.IsNullOrEmpty(property) || bindings.ContainsKey(property) ||
                        entry["texture"] is not { IsReference: true, TypeName: "PPtr<RenderTexture>" } texture ||
                        !plan.RenderTargets.TryGetValue(texture.GetValue<string>(), out var target))
                        throw new InvalidDataException("Invalid or duplicate render target binding.");
                    bindings.Add(property, (target.Path, new Vector4(CapturedFloat(entry["scaleX"]), CapturedFloat(entry["scaleY"]),
                        CapturedFloat(entry["offsetX"]), CapturedFloat(entry["offsetY"]))));
                }
            }

            var order = new List<string>();
            if (slots != null)
            {
                if (slots.ElementType != "TextureSlot") throw new InvalidDataException("Expected material texture slots.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var slot in slots.Children)
                {
                    string name = slot["property"].GetValue<string>();
                    if (name.Length == 0 || diffuse && name != "_MainTex" || !seen.Add(name))
                        throw new InvalidDataException("Invalid or duplicate texture slot.");
                    if (!bindings.ContainsKey(name))
                    {
                        if (slot.Children.Count == 1) continue; // A previously bound texture was removed.
                        var scale = slot["m_Scale"];
                        var offset = slot["m_Offset"];
                        const string scalePath = "Material.m_TexEnvs.m_Scale", offsetPath = "Material.m_TexEnvs.m_Offset";
                        PlayerReference reference = default;
                        if (slot.Children.SingleOrDefault(f => f.Name == "builtinTextureId") is { } builtin)
                        {
                            int id = CapturedInt(builtin);
                            if (id is not (10300 or 10307)) throw new InvalidDataException("Unsupported built-in texture ID.");
                            reference = new PlayerReference(id, plan.BuiltinExtraFile);
                            if (w is RecordWriter body) body.UsesBuiltinTextures = true;
                        }
                        bindings.Add(name, (reference, new Vector4(CapturedFloat(scale["x"], scalePath), CapturedFloat(scale["y"], scalePath),
                            CapturedFloat(offset["x"], offsetPath), CapturedFloat(offset["y"], offsetPath))));
                    }
                    order.Add(name);
                }
            }
            // Older packages have no slot table. Also keep newly assigned textures.
            w.Write(bindings.Count);
            foreach (string name in order.Concat(bindings.Keys.Except(order, StringComparer.Ordinal)))
            {
                var (path, uv) = bindings[name];
                Text(w, name);
                Reference(w, path);
                w.Write(uv.X); w.Write(uv.Y); w.Write(uv.Z); w.Write(uv.W);
            }
        }
    }
}
