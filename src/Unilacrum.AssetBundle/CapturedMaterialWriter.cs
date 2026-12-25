using System;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static int ShaderInt(SnapshotField field) => field.Value is long n && n >= int.MinValue && n <= int.MaxValue
            ? (int)n : throw new InvalidDataException($"Invalid integer at {field.Name}.");

        static float ShaderFloat(SnapshotField field)
        {
            float value = field.GetValue<float>();
            return float.IsFinite(value) ? value : throw new InvalidDataException($"Non-finite {field.Name}.");
        }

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

        static void CapturedMaterial(BinaryWriter w, SceneMaterial material, PrefabPlan plan,
            ObjectSnapshot data, long shader)
        {
            Text(w, material.Id);
            Reference(w, shader);
            w.Write(0); w.Write(0); // One compiled variant, no keywords
            w.Write(4); w.Write(0); // GI and instancing
            w.Write(ShaderInt(data["queue"]));
            ShaderTags(w, data["stringTagMap"]);
            var disabled = data["disabledShaderPasses"].Children;
            w.Write(disabled.Count);
            foreach (var pass in disabled) Text(w, pass.GetValue<string>());
            // Earlier captures store only sampled Texture2D resources.
            var targets = data.Fields.SingleOrDefault(f => f.Name == "renderTargets");
            if (targets != null && targets.ElementType != "RenderTarget")
                throw new InvalidDataException("Expected render target bindings.");
            w.Write(material.Textures.Count + (targets?.Children.Count ?? 0));
            foreach (var binding in material.Textures)
            {
                Text(w, binding.Property);
                Reference(w, plan.Textures[binding.Id]);
                var uv = binding.MaterialUVTransform;
                w.Write(uv.M11); w.Write(uv.M22); w.Write(uv.M31); w.Write(uv.M32);
            }
            if (targets != null)
            {
                var names = material.Textures.Select(t => t.Property).ToHashSet(StringComparer.Ordinal);
                foreach (var entry in targets.Children)
                {
                    string property = entry["property"].GetValue<string>();
                    if (string.IsNullOrEmpty(property) || !names.Add(property) ||
                        entry["texture"] is not { IsReference: true, TypeName: "PPtr<RenderTexture>" } texture ||
                        !plan.RenderTargets.TryGetValue(texture.GetValue<string>(), out var target))
                        throw new InvalidDataException("Invalid or duplicate render target binding.");
                    Text(w, property);
                    Reference(w, target.Path);
                    w.Write(ShaderFloat(entry["scaleX"])); w.Write(ShaderFloat(entry["scaleY"]));
                    w.Write(ShaderFloat(entry["offsetX"])); w.Write(ShaderFloat(entry["offsetY"]));
                }
            }
            void Values(string key, Action<SnapshotField> write)
            {
                var pairs = data[key].Children;
                w.Write(pairs.Count);
                foreach (var pair in pairs)
                {
                    Text(w, pair["first"].GetValue<string>());
                    write(pair["second"]);
                }
            }
            Values("m_Ints", v => w.Write(ShaderInt(v)));
            Values("m_Floats", v => w.Write(ShaderFloat(v)));
            Values("m_Colors", v =>
            {
                foreach (string component in new[] { "r", "g", "b", "a" }) w.Write(ShaderFloat(v[component]));
            });
            w.Write(0); // Texture stacks
        }
    }
}
