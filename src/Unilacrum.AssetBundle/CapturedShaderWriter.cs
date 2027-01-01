// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // A UsePass source need not be referenced by any material. Resolve
        // only complete named passes and never guess between specializations.
        internal static string? PassSource(IReadOnlyDictionary<string, ObjectSnapshot> assets,
            ObjectSnapshot shader, SnapshotField use)
        {
            string name = use["m_UseName"].GetValue<string>();
            var guid = use["m_AssetGUID"].Children.Select(f => f.GetValue<ulong>()).ToArray();
            if (guid.Length != 4 || CapturedInt(use["m_Type"]) != 1 || name.LastIndexOf('/') <= 0)
                throw new InvalidDataException("Invalid UsePass reference.");
            if (guid.All(n => n == 0)) return null;
            string? result = null;
            foreach (var candidate in assets.Values)
            {
                if (candidate == shader || candidate.TypeName != "Shader" ||
                    !candidate.Key.StartsWith("AvatarShader.", StringComparison.Ordinal) ||
                    candidate.Fields.SingleOrDefault(f => f.Name == "m_AssetGUID") is not { } id ||
                    !id.Children.Select(f => f.GetValue<ulong>()).SequenceEqual(guid)) continue;
                string prefix = candidate["name"].GetValue<string>() + "/";
                if (!candidate["passes"].Children.Any(p => !p.Children.Any(f => f.Name == "usePass") &&
                    p.Children.Any(f => f.Name == "Vertex") && p.Children.Any(f => f.Name == "Fragment") &&
                    prefix + p["m_State"]["m_Name"].GetValue<string>() == name)) continue;
                if (result != null) return null;
                result = candidate.Key;
            }
            return result;
        }

        static string? FallbackSource(IReadOnlyDictionary<string, ObjectSnapshot> assets, ObjectSnapshot shader)
        {
            string? name = shader.Fields.SingleOrDefault(f => f.Name == "m_FallbackName")?.GetValue<string>();
            if (string.IsNullOrEmpty(name)) return null;
            string? key = null;
            foreach (var candidate in assets.Values)
            {
                if (candidate.TypeName != "Shader" || !candidate.Key.StartsWith("AvatarShader.", StringComparison.Ordinal))
                    continue;
                string? label = candidate.Fields.SingleOrDefault(f => f.Name == "name")?.GetValue<string>();
                if (label != name && !(name == "VertexLit" && label == "Legacy Shaders/VertexLit")) continue;
                if (candidate == shader || key != null) return null;
                key = candidate.Key;
            }
            return key;
        }

        internal static IEnumerable<string> ShaderDependencies(IReadOnlyDictionary<string, ObjectSnapshot> assets,
            IEnumerable<string> roots)
        {
            var seen = new HashSet<string>(roots);
            var pending = new Queue<string>(seen);
            while (pending.Count != 0)
            {
                var shader = assets[pending.Dequeue()];
                if (FallbackSource(assets, shader) is { } fallback && seen.Add(fallback))
                {
                    pending.Enqueue(fallback);
                    yield return fallback;
                }
                foreach (var pass in shader["passes"].Children)
                    if (pass.Children.SingleOrDefault(f => f.Name == "usePass") is { } use &&
                        PassSource(assets, shader, use) is { } key && seen.Add(key))
                    {
                        pending.Enqueue(key);
                        yield return key;
                    }
            }
        }

        static void CapturedShader(BinaryWriter w, ObjectSnapshot shader,
            IReadOnlyDictionary<string, ObjectSnapshot> assets, IReadOnlyDictionary<string, long> shaderIds, AndroidShader? android = null, MetalStage[]? metal = null)
        {
            SnapshotField? Optional(string name) => shader.Fields.SingleOrDefault(f => f.Name == name);
            var keywords = Optional("m_KeywordNames")?.Children.Select(f => f.GetValue<string>()).ToArray() ?? Array.Empty<string>();
            var flags = Optional("m_KeywordFlags")?.Children ?? Array.Empty<SnapshotField>();
            if (keywords.Length != flags.Count || keywords.Length > ushort.MaxValue + 1)
                throw new InvalidDataException("Invalid shader keyword table.");
            var passes = shader["passes"].Children;
            if ((passes.Count == 0) != (android != null) || passes.Count > 32) throw new InvalidDataException("Invalid shader pass count.");
            Text(w, "");
            var properties = shader["m_PropInfo"]["m_Props"].Children;
            w.Write(properties.Count);
            foreach (var property in properties)
            {
                Text(w, property["m_Name"].GetValue<string>());
                Text(w, property["m_Description"].GetValue<string>());
                var attributes = property["m_Attributes"].Children;
                w.Write(attributes.Count);
                foreach (var attribute in attributes) Text(w, attribute.GetValue<string>());
                w.Write(CapturedInt(property["m_Type"]));
                w.Write(checked((uint)property["m_Flags"].GetValue<ulong>()));
                for (int i = 0; i < 4; i++) w.Write(CapturedFloat(property[$"m_DefValue[{i}]"]));
                var texture = property["m_DefTexture"];
                Text(w, texture["m_DefaultName"].GetValue<string>());
                w.Write(CapturedInt(texture["m_TexDim"]));
            }

            var programs = new ShaderProgramTable();
            var dependencies = new List<long>();
            if (android != null)
                dependencies.AddRange(android.Dependencies().Select(s => shaderIds[s.Key]));
            else if (FallbackSource(assets, shader) is { } fallback && shaderIds.TryGetValue(fallback, out long id))
                dependencies.Add(id);
            // Only link a pass if the exact source asset and its named pass
            // survived profile selection. Otherwise use the compiled fallback.
            bool LinkPass(SnapshotField use)
            {
                var key = PassSource(assets, shader, use);
                if (key == null || !shaderIds.TryGetValue(key, out long path)) return false;
                if (!dependencies.Contains(path)) dependencies.Add(path);
                return true;
            }
            int count = 0;
            w.Write(1); // First subshader
            w.Write(metal != null ? 1 : passes.Count);
            var metalPrograms = metal != null ? MetalPass(w, metal) : null;
            foreach (var pass in passes)
            {
                var names = new Dictionary<string, int>(StringComparer.Ordinal);
                var grab = pass.Children.SingleOrDefault(f => f.Name == "m_TextureName");
                var use = pass.Children.SingleOrDefault(f => f.Name == "usePass");
                if (grab != null || use != null && LinkPass(use))
                {
                    if (grab != null && (use != null || CapturedInt(pass["m_Type"]) != 2))
                        throw new InvalidDataException("Invalid GrabPass.");
                    w.Write(0); // no name indices or GPU programs
                    w.Write(grab != null ? 2 : 1);
                    CapturedPassState(w, (use ?? pass)["m_State"]);
                    w.Write(0);
                    w.Write(new byte[6 * 12 * 4]);
                    w.Write(0);
                    Text(w, use?["m_UseName"].GetValue<string>() ?? "");
                    Text(w, ""); Text(w, grab?.GetValue<string>() ?? "");
                    ShaderTags(w, pass["m_Tags"]["tags"]);
                    continue;
                }
                var geometry = pass.Children.SingleOrDefault(s => s.Name == "Geometry");
                var hull = pass.Children.SingleOrDefault(s => s.Name == "Hull");
                var domain = pass.Children.SingleOrDefault(s => s.Name == "Domain");
                if ((hull == null) != (domain == null))
                    throw new InvalidDataException("Tessellation requires both hull and domain programs.");
                bool tessellation = hull != null;
                var stages = new[] { pass["Vertex"], pass["Fragment"], geometry, hull, domain }
                    .Select(stage => stage == null ? null : new D3D11Stage(stage, names, keywords, tessellation)).ToArray();
                w.Write(names.Count);
                foreach (var entry in names.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    Text(w, entry.Key);
                    w.Write(entry.Value);
                }
                w.Write(0); // Normal pass
                CapturedPassState(w, pass["m_State"]);
                count = Math.Max(count, stages.Count(stage => stage != null));
                w.Write(6 | (geometry == null ? 0 : 8) | (tessellation ? 48 : 0));
                // Unity 6000.0, D3D11 target 5.0 with tesshw and tessellation.
                long requirements = (tessellation ? 0x13cfeb : 0xfeb) | (geometry == null ? 0 : 0x1000);
                // Program slots are positional even when geometry is absent.
                foreach (var stage in stages)
                    if (stage == null) w.Write(new byte[12 * 4]);
                    else stage.Write(w, programs, requirements);
                w.Write(new byte[12 * 4]); // Ray tracing
                w.Write(0);
                Text(w, ""); Text(w, ""); Text(w, "");
                ShaderTags(w, pass["m_Tags"]["tags"]);
            }
            ShaderTags(w, shader["m_Tags"]["tags"]);
            w.Write(CapturedInt(shader["m_LOD"]));
            w.Write(keywords.Length);
            foreach (var keyword in keywords) Text(w, keyword);
            w.Write(flags.Count);
            foreach (var flag in flags) w.Write(checked((byte)flag.GetValue<ulong>()));
            Align(w, 4);
            Text(w, shader["name"].GetValue<string>());
            Text(w, Optional("m_CustomEditorName")?.GetValue<string>() ?? "");
            Text(w, Optional("m_FallbackName")?.GetValue<string>() ?? "");
            w.Write(0); w.Write(0); // Dependencies and pipeline-specific editors
            w.Write(Optional("m_DisableNoSubshadersMessage")?.GetValue<bool>() ?? false);
            Align(w, 4);
            // A stripped GLES3 shader still has one segment with an empty program table.
            WriteShaderPrograms(w, metalPrograms ?? programs.ToArray(), metal != null ? 2 : android == null ? count : 1, shader["name"].GetValue<string>(),
                Optional("m_AssetGUID"), dependencies, metal != null ? 14 : android == null ? 4 : 9);
        }

        static void CapturedPassState(BinaryWriter w, SnapshotField state)
        {
            void Value(SnapshotField field)
            {
                w.Write(CapturedFloat(field["val"]));
                Text(w, field["name"].GetValue<string>());
            }
            Text(w, state["m_Name"].GetValue<string>());
            for (int i = 0; i < 8; i++)
            {
                var blend = state["rtBlend" + i];
                Value(blend["srcBlend"]); Value(blend["destBlend"]);
                Value(blend["srcBlendAlpha"]); Value(blend["destBlendAlpha"]);
                Value(blend["blendOp"]); Value(blend["blendOpAlpha"]); Value(blend["colMask"]);
            }
            w.Write(state["rtSeparateBlend"].GetValue<bool>()); Align(w, 4);
            Value(state["zClip"]); Value(state["zTest"]); Value(state["zWrite"]); Value(state["culling"]);
            Value(state["conservative"]); Value(state["offsetFactor"]); Value(state["offsetUnits"]);
            Value(state["alphaToMask"]);
            foreach (string op in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
            {
                var stencil = state[op];
                Value(stencil["pass"]); Value(stencil["fail"]); Value(stencil["zFail"]); Value(stencil["comp"]);
            }
            Value(state["stencilReadMask"]); Value(state["stencilWriteMask"]); Value(state["stencilRef"]);
            Value(state["fogStart"]); Value(state["fogEnd"]); Value(state["fogDensity"]);
            var fog = state["fogColor"];
            Value(fog["x"]); Value(fog["y"]); Value(fog["z"]); Value(fog["w"]);
            Text(w, fog["name"].GetValue<string>());
            w.Write(CapturedInt(state["fogMode"]));
            var program = state.Children.SingleOrDefault(f => f.Name == "gpuProgramID");
            w.Write(program == null ? 0 : CapturedInt(program));
            ShaderTags(w, state["m_Tags"]["tags"]);
            w.Write(CapturedInt(state["m_LOD"]));
            w.Write(state["lighting"].GetValue<bool>()); Align(w, 4);
        }
    }
}
