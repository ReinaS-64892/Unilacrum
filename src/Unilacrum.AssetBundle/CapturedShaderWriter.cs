using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        static void CapturedShader(BinaryWriter w, ObjectSnapshot shader)
        {
            var passes = shader["passes"].Children;
            if (passes.Count == 0 || passes.Count > 32) throw new InvalidDataException("Invalid shader pass count.");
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
                w.Write(ShaderInt(property["m_Type"]));
                w.Write(checked((uint)property["m_Flags"].GetValue<ulong>()));
                for (int i = 0; i < 4; i++) w.Write(ShaderFloat(property[$"m_DefValue[{i}]"]));
                var texture = property["m_DefTexture"];
                Text(w, texture["m_DefaultName"].GetValue<string>());
                w.Write(ShaderInt(texture["m_TexDim"]));
            }

            var programs = new ShaderProgramTable();
            int count = 0;
            w.Write(1); // First subshader, with UsePass entries resolved at capture time
            w.Write(passes.Count);
            foreach (var pass in passes)
            {
                var names = new Dictionary<string, int>(StringComparer.Ordinal);
                var grab = pass.Children.SingleOrDefault(f => f.Name == "m_TextureName");
                if (grab != null)
                {
                    int type = ShaderInt(pass["m_Type"]);
                    if (type != 2) throw new InvalidDataException($"Unexpected GrabPass type {type}.");
                    w.Write(0); // no name indices or GPU programs
                    w.Write(type);
                    CapturedPassState(w, pass["m_State"]);
                    w.Write(0);
                    w.Write(new byte[6 * 12 * 4]);
                    w.Write(0);
                    Text(w, ""); Text(w, ""); Text(w, grab.GetValue<string>());
                    ShaderTags(w, pass["m_Tags"]["tags"]);
                    continue;
                }
                var vertex = new D3D11Stage(pass["Vertex"], names);
                var fragment = new D3D11Stage(pass["Fragment"], names);
                var geometry = pass.Children.SingleOrDefault(s => s.Name == "Geometry");
                var extra = geometry == null ? null : new D3D11Stage(geometry, names);
                w.Write(names.Count);
                foreach (var entry in names.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    Text(w, entry.Key);
                    w.Write(entry.Value);
                }
                w.Write(0); // Normal pass
                CapturedPassState(w, pass["m_State"]);
                int stages = extra == null ? 2 : 3;
                count += stages;
                w.Write(extra == null ? 6 : 14); // vertex, fragment and optional geometry
                long requirements = extra == null ? 0xfeb : 0x1feb;
                vertex.Write(w, programs, requirements);
                fragment.Write(w, programs, requirements);
                extra?.Write(w, programs, requirements);
                for (int i = stages; i < 6; i++) w.Write(new byte[12 * 4]);
                w.Write(0);
                Text(w, ""); Text(w, ""); Text(w, "");
                ShaderTags(w, pass["m_Tags"]["tags"]);
            }
            ShaderTags(w, shader["m_Tags"]["tags"]);
            w.Write(ShaderInt(shader["m_LOD"]));
            w.Write(0); w.Write(0); // Single variant per pass
            Text(w, shader["name"].GetValue<string>());
            Text(w, ""); Text(w, "");
            w.Write(0); w.Write(0); w.Write(0);
            WriteShaderPrograms(w, programs.ToArray(), count);
        }

        static void CapturedPassState(BinaryWriter w, SnapshotField state)
        {
            void Value(SnapshotField field)
            {
                w.Write(ShaderFloat(field["val"]));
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
            w.Write(ShaderInt(state["fogMode"]));
            w.Write(0); // No editor program ID
            ShaderTags(w, state["m_Tags"]["tags"]);
            w.Write(ShaderInt(state["m_LOD"]));
            w.Write(state["lighting"].GetValue<bool>()); Align(w, 4);
        }
    }
}
