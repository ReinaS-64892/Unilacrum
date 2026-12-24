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
            w.Write(material.Textures.Count);
            foreach (var binding in material.Textures)
            {
                Text(w, binding.Property);
                Reference(w, plan.Textures[binding.Id]);
                var uv = binding.MaterialUVTransform;
                w.Write(uv.M11); w.Write(uv.M22); w.Write(uv.M31); w.Write(uv.M32);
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
