// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using Unilacrum;
using Unilacrum.Editor;
using Field = Unilacrum.SnapshotField;

// Opt-in Win64 profile. Store the pass settings and compiler's public binding
// information alongside opaque, locally compiled programs. Never read a bundle.
public sealed class LocalShaderCapture
{
    readonly SceneNode owner;
    readonly string particleShaderPath;
    readonly bool sample;
    readonly bool project;
    readonly Dictionary<Shader, string> shaders = new Dictionary<Shader, string>();
    internal IReadOnlyDictionary<Shader, string> Shaders => shaders;

    LocalShaderCapture(SceneNode owner, string particleShaderPath, bool sample, bool project = false)
    {
        this.owner = owner;
        this.particleShaderPath = particleShaderPath;
        this.sample = sample;
        this.project = project;
    }

    public static LocalShaderCapture Create(SceneNode owner, string profile, string particleShaderPath)
    {
        switch (profile)
        {
            case null: case "": return null;
            case "lilToon": return new LocalShaderCapture(owner, particleShaderPath, false);
            case "project": return new LocalShaderCapture(owner, particleShaderPath, false, true);
            case "sample": return new LocalShaderCapture(owner, particleShaderPath, true);
            default: throw new InvalidDataException("Unknown ULAC_SHADER_PROFILE.");
        }
    }

    void CheckSource(Shader shader)
    {
        string path = AssetDatabase.GetAssetPath(shader);
        bool allowed = path == particleShaderPath || (sample
            ? path is "Assets/AvatarDiffuse.shader" or "Assets/AvatarLayers.shader"
            : (project && path.StartsWith("Assets/", StringComparison.Ordinal)) ||
              !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(
                  Path.GetDirectoryName(path)?.Replace('\\', '/') + "/Includes/lil_pipeline_brp.hlsl")));
        if (!allowed || !path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Shader outside the selected local shader profile.");
    }

    static Field Number(string name, int value) => Field.Scalar(name, "int", value);
    static Field Text(string name, string value) => Field.Scalar(name, "string", value);
    static Field List(string name, string element, IEnumerable<Field> fields) =>
        Field.Group(name, "vector", fields, element);

    static Field Compile(ShaderData.Pass pass, SerializedProperty rawPass, ShaderType type,
        string[] keywords, Field keywordNames)
    {
        var mask = Read(rawPass, $"prog{type}.m_SerializedKeywordStateMask");
        var indices = mask.Children.Select(f => checked((int)f.GetValue<ulong>())).OrderBy(i => i).ToArray();
        string Name(int index) => keywordNames.Children[index].GetValue<string>();
        bool Uses(string name) => indices.Any(i => Name(i) == name);
        IEnumerable<string[]> Options()
        {
            var lighting = new List<string[]> { keywords };
            if (keywords.Contains("SHADOWS_DEPTH") && Uses("SHADOWS_DEPTH") && Uses("SHADOWS_CUBE"))
                lighting.Add(keywords.Select(k => k == "SHADOWS_DEPTH" ? "SHADOWS_CUBE" : k).ToArray());
            foreach (var set in lighting)
            {
                yield return set;
                foreach (string stereo in new[] { "STEREO_INSTANCING_ON", "UNITY_SINGLE_PASS_STEREO" })
                    if (Uses(stereo)) yield return set.Append(stereo).ToArray();
            }
        }

        Field Constant(ShaderData.ConstantInfo field)
        {
            if (field.StructSize != 0) throw new NotSupportedException("Structured shader constant.");
            return Field.Group("data", "Constant", new[] {
                Text("name", field.Name), Number("offset", field.Index), Number("size", field.ArraySize),
                Number("type", (int)field.DataType), Number("rows", field.Rows), Number("columns", field.Columns),
                Text("kind", field.ConstantType.ToString())
            });
        }

        Field[] Bindings(ShaderData.VariantCompileInfo result) => new[] {
            List("attributes", "int", result.Attributes.Select(a => Number("data", (int)a))),
            List("buffers", "Buffer", result.ConstantBuffers.Select(b =>
                Field.Group("data", "Buffer", new[] {
                    Text("name", b.Name), Number("size", b.Size), List("fields", "Constant", b.Fields.Select(Constant))
                }))),
            List("textures", "Texture", result.TextureBindings.Select(t =>
                Field.Group("data", "Texture", new[] {
                    Text("name", t.Name), Number("index", t.Index), Number("sampler", t.SamplerIndex),
                    Number("dimension", (int)t.Dim), Field.Scalar("ms", "bool", t.Multisampled)
                })))
        };
        bool Same(Field a, Field b) => a.Name == b.Name && a.TypeName == b.TypeName &&
            Equals(a.Value, b.Value) && a.Children.Count == b.Children.Count &&
            a.Children.Zip(b.Children, Same).All(equal => equal);

        // The first program supplies the stage defaults. A keyword can change
        // the vertex inputs, active constants or even the resource slots.
        var fields = new List<Field> { mask };
        var variants = new List<Field>();
        Field[] layout = null;
        byte[] program = null;
        foreach (var set in Options())
        {
            var result = pass.CompileVariant(type, set, ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
            if (!result.Success || result.ShaderData.Length == 0)
                throw new InvalidDataException($"Cannot compile {pass.Name} {type} for D3D11 ({string.Join(", ", set)}).");
            var bindings = Bindings(result);
            if (layout == null)
            {
                layout = bindings;
                program = result.ShaderData;
                fields.Add(Field.Scalar("program", "bytes", program));
                fields.AddRange(layout);
            }
            var variant = new List<Field> {
                List("keywords", "int", indices.Where(i => set.Contains(Name(i))).Select(i => Number("data", i)))
            };
            for (int i = 0; i < layout.Length; i++)
                if (!Same(layout[i], bindings[i])) variant.Add(bindings[i]);
            if (!program.SequenceEqual(result.ShaderData)) variant.Add(Field.Scalar("program", "bytes", result.ShaderData));
            variants.Add(Field.Group("data", "Variant", variant));
        }
        fields.Add(List("variants", "Variant", variants));
        return Field.Group(type.ToString(), "D3D11", fields);
    }

    static Field Read(SerializedProperty parent, string name)
    {
        using var property = parent.FindPropertyRelative(name);
        if (property == null) throw new InvalidDataException($"Missing shader property {name}.");
        return SerializedObjectCapture.CaptureProperty(property);
    }

    // Keep the actual UsePass when its shader is in the bundle. Also capture
    // the resolved state for profiles that only export the consuming shader.
    static Field RenderState(SerializedProperty pass, Action<Shader> checkDependency, out Field usePass)
    {
        usePass = null;
        using var use = pass.FindPropertyRelative("m_UseName");
        string reference = use.stringValue;
        if (reference.Length == 0) return Read(pass, "m_State");
        int separator = reference.LastIndexOf('/');
        if (separator <= 0) throw new InvalidDataException("Invalid UsePass name.");
        var dependency = Shader.Find(reference.Substring(0, separator));
        if (!dependency) throw new InvalidDataException("Missing UsePass shader.");
        checkDependency(dependency);
        using var source = new SerializedObject(dependency);
        using var guid = source.FindProperty("m_AssetGUID");
        usePass = Field.Group("usePass", "UsePass", new[] {
            SerializedObjectCapture.CaptureProperty(guid), Read(pass, "m_Type"),
            Read(pass, "m_UseName"), Read(pass, "m_State")
        });
        using var passes = source.FindProperty("m_ParsedForm.m_SubShaders.Array.data[0].m_Passes");
        for (int i = 0; i < passes.arraySize; i++)
        {
            using var candidate = passes.GetArrayElementAtIndex(i);
            using var name = candidate.FindPropertyRelative("m_State.m_Name");
            if (name.stringValue == reference.Substring(separator + 1)) return Read(candidate, "m_State");
        }
        throw new InvalidDataException("Cannot resolve the requested UsePass.");
    }

    string ShaderKey(Shader shader)
    {
        if (shaders.TryGetValue(shader, out string found)) return found;
        CheckSource(shader);
        string key = "AvatarShader." + shaders.Count;
        owner.AddSnapshot(CaptureShader(shader, key, CheckSource));
        shaders.Add(shader, key);
        return key;
    }

    internal static ObjectSnapshot Standalone(Shader shader)
    {
        if (AssetDatabase.GetAssetPath(shader) is not ("Assets/Beacon.shader" or "Assets/AvatarDiffuse.shader"))
            throw new InvalidDataException("Unknown standalone shader.");
        return CaptureShader(shader, shader.name, _ => throw new NotSupportedException("Expected a standalone shader."));
    }

    static ObjectSnapshot CaptureShader(Shader shader, string key, Action<Shader> checkDependency)
    {
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && !shader.isSupported)
            throw new NotSupportedException($"The host {SystemInfo.graphicsDeviceType} cannot resolve this shader.");
        using var source = new SerializedObject(shader);
        using var parsed = source.FindProperty("m_ParsedForm");
        using var guid = source.FindProperty("m_AssetGUID");
        var keywordNames = Read(parsed, "m_KeywordNames");
        using var sub = parsed.FindPropertyRelative("m_SubShaders.Array.data[0]");
        using var passes = sub.FindPropertyRelative("m_Passes");
        var data = ShaderUtil.GetShaderData(shader).GetSubshader(0);
        if (data.PassCount != passes.arraySize)
            throw new NotSupportedException($"Expected {passes.arraySize} shader passes, resolved {data.PassCount}.");
        var captured = new List<Field>();
        for (int i = 0; i < data.PassCount; i++)
        {
            var pass = data.GetPass(i);
            string mode = (pass.FindTagValue(new ShaderTagId("LightMode")).name ?? "").ToUpperInvariant();
            if (mode is "META" or "NEVER" or "DEFERRED") continue;
            using var rawPass = passes.GetArrayElementAtIndex(i);
            if (pass.IsGrabPass)
            {
                captured.Add(Field.Group("data", "Pass", new[] {
                    Read(rawPass, "m_Type"), Read(rawPass, "m_TextureName"),
                    Read(rawPass, "m_State"), Read(rawPass, "m_Tags")
                }));
                continue;
            }
            if (mode is not ("" or "FORWARDBASE" or "FORWARDADD" or "SHADOWCASTER") ||
                !pass.HasShaderStage(ShaderType.Vertex) || !pass.HasShaderStage(ShaderType.Fragment) ||
                pass.HasShaderStage(ShaderType.Hull) != pass.HasShaderStage(ShaderType.Domain))
                throw new NotSupportedException($"Unsupported pass {pass.Name}.");
            // Explicit shadow passes may declare the pass macro itself as a
            // required multi_compile option. Select it for every shader stage.
            string[] keywords = mode switch {
                "" => Array.Empty<string>(),
                "SHADOWCASTER" => new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" },
                _ => new[] { "DIRECTIONAL" }
            };
            var stages = new List<Field> {
                RenderState(rawPass, checkDependency, out var usePass), Read(rawPass, "m_Tags"),
                Compile(pass, rawPass, ShaderType.Vertex, keywords, keywordNames),
                Compile(pass, rawPass, ShaderType.Fragment, keywords, keywordNames)
            };
            if (usePass != null) stages.Add(usePass);
            if (pass.HasShaderStage(ShaderType.Geometry))
                stages.Add(Compile(pass, rawPass, ShaderType.Geometry, keywords, keywordNames));
            if (pass.HasShaderStage(ShaderType.Hull))
            {
                stages.Add(Compile(pass, rawPass, ShaderType.Hull, keywords, keywordNames));
                stages.Add(Compile(pass, rawPass, ShaderType.Domain, keywords, keywordNames));
            }
            captured.Add(Field.Group("data", "Pass", stages));
        }
        if (!captured.Any(p => p.Children.Any(f => f.Name == "Vertex"))) throw new InvalidDataException("No supported shader passes.");
        if (Application.isBatchMode)
            Debug.Log($"ULAC_SHADER key={key} passes={captured.Count} properties={shader.GetPropertyCount()}");
        return new ObjectSnapshot(key, "Shader", new[] {
            Text("name", shader.name), Read(parsed, "m_PropInfo"), Read(sub, "m_Tags"), Read(sub, "m_LOD"),
            keywordNames, Read(parsed, "m_KeywordFlags"),
            SerializedObjectCapture.CaptureProperty(guid), Read(parsed, "m_CustomEditorName"),
            Read(parsed, "m_FallbackName"), Read(parsed, "m_DisableNoSubshadersMessage"),
            List("passes", "Pass", captured)
        });
    }

    public void Capture(Material material, string id, Action<string, Texture2D> bind,
        Func<RenderTexture, string> targetId, bool particle = false)
    {
        if (!material || !material.shader) throw new InvalidDataException("Missing material shader.");
        var selected = material.shader;
        if ((particle || selected.name == "Particles/Standard Unlit") && material.HasProperty("_ColorMode") && material.HasProperty("_FlipbookMode") &&
            material.HasProperty("_SrcBlend") && material.HasProperty("_DstBlend"))
        {
            // Compile our own billboard pass. Read only the material settings of
            // Standard Unlit particles, never the built-in shader program.
            selected = AssetDatabase.LoadAssetAtPath<Shader>(particleShaderPath);
            if (!selected || selected.name != "Unilacrum/AvatarParticles")
                throw new InvalidDataException("Cannot find the Unilacrum particle shader.");
            if (material.GetFloat("_FlipbookMode") != 0 || material.shaderKeywords.Any(k =>
                k is not ("_ALPHATEST_ON" or "_ALPHABLEND_ON" or "_COLORCOLOR_ON" or "_EMISSION" or "_FADING_ON")))
                throw new NotSupportedException("Unsupported particle shader variant.");
        }
        else if (material.shaderKeywords.Length != 0)
            throw new NotSupportedException("Expected a material without local shader keywords.");
        string shader = ShaderKey(selected);
        bool replacement = selected != material.shader;
        // GetTexturePropertyNames also reports slots left behind by a previous
        // shader. Player builds omit these slots, even when they hold an image.
        bool TextureSlot(string name)
        {
            int index = selected.FindPropertyIndex(name);
            return index >= 0 && selected.GetPropertyType(index) == ShaderPropertyType.Texture;
        }
        var targets = new List<Field>();
        foreach (string name in material.GetTexturePropertyNames())
        {
            if (!TextureSlot(name)) continue;
            var texture = material.GetTexture(name);
            if (!texture) continue;
            if (texture is RenderTexture surface)
            {
                var scale = material.GetTextureScale(name);
                var offset = material.GetTextureOffset(name);
                targets.Add(Field.Group("data", "RenderTarget", new[] {
                    Text("property", name), Field.Reference("texture", "PPtr<RenderTexture>", targetId(surface)),
                    Field.Scalar("scaleX", "float", scale.x), Field.Scalar("scaleY", "float", scale.y),
                    Field.Scalar("offsetX", "float", offset.x), Field.Scalar("offsetY", "float", offset.y)
                }));
                continue;
            }
            if (!(texture is Texture2D image))
                throw new NotSupportedException($"Unsupported texture dimension for {name}.");
            string path = AssetDatabase.GetAssetPath(image);
            if (path.Length != 0 && !path.StartsWith("Assets/", StringComparison.Ordinal) &&
                !path.StartsWith("Packages/", StringComparison.Ordinal))
                throw new NotSupportedException($"External texture on {name}.");
            bind(name, image);
        }
        using var source = new SerializedObject(material);
        using var properties = source.FindProperty("m_SavedProperties");
        Field Values(string name)
        {
            var saved = Read(properties, name);
            if (!replacement) return saved;
            // Only transfer properties declared by the replacement pass. Cached
            // parameters of the source shader can contain 1/0 for disabled fades.
            return Field.Group(saved.Name, saved.TypeName, saved.Children.Where(pair =>
                selected.FindPropertyIndex(pair["first"].GetValue<string>()) >= 0), saved.ElementType);
        }
        var fields = MaterialFields(material, source, TextureSlot);
        fields.Add(Field.Reference("shader", "Shader", shader));
        fields.Add(List("renderTargets", "RenderTarget", targets));
        fields.AddRange(new[] { Values("m_Ints"), Values("m_Floats"), Values("m_Colors") });
        owner.AddSnapshot(new ObjectSnapshot("AvatarMaterial." + id, "Material", fields));
    }

    public static ObjectSnapshot DiffuseSettings(Material material, string id, ref Color tint)
    {
        using var source = new SerializedObject(material);
        // GetColor can convert color spaces and round the stored components.
        using var colors = source.FindProperty("m_SavedProperties.m_Colors");
        if (material.HasProperty("_Color"))
            for (int i = 0; i < colors.arraySize; i++)
            {
                using var pair = colors.GetArrayElementAtIndex(i);
                using var name = pair.FindPropertyRelative("first");
                if (name.stringValue != "_Color") continue;
                using var value = pair.FindPropertyRelative("second");
                tint = value.colorValue;
                break;
            }
        return new ObjectSnapshot("AvatarMaterialSettings." + id, "Material",
            MaterialFields(material, source, name => name == "_MainTex"));
    }

    static List<Field> MaterialFields(Material material, SerializedObject source, Func<string, bool> include)
    {
        using var tags = source.FindProperty("stringTagMap");
        using var disabled = source.FindProperty("disabledShaderPasses");
        using var queue = source.FindProperty("m_CustomRenderQueue");
        using var textures = source.FindProperty("m_SavedProperties.m_TexEnvs");
        // Material.Textures and renderTargets hold the live references and UVs.
        // Keep the saved order and the scale/offset of unassigned slots too.
        var slots = new List<Field>();
        for (int i = 0; i < textures.arraySize; i++)
        {
            using var pair = textures.GetArrayElementAtIndex(i);
            using var key = pair.FindPropertyRelative("first");
            string property = key.stringValue;
            if (!include(property)) continue;
            using var env = pair.FindPropertyRelative("second");
            using var texture = env.FindPropertyRelative("m_Texture");
            var slot = new List<Field> { Text("property", property) };
            if (!texture.objectReferenceValue)
            {
                slot.Add(Read(env, "m_Scale"));
                slot.Add(Read(env, "m_Offset"));
            }
            slots.Add(Field.Group("data", "TextureSlot", slot));
        }
        return new List<Field> {
            Text("name", material.name), Number("queue", queue.intValue),
            Number("m_LightmapFlags", (int)material.globalIlluminationFlags),
            Field.Scalar("m_EnableInstancingVariants", "bool", material.enableInstancing),
            Field.Scalar("m_DoubleSidedGI", "bool", material.doubleSidedGI),
            List("textureSlots", "TextureSlot", slots),
            SerializedObjectCapture.CaptureProperty(tags), SerializedObjectCapture.CaptureProperty(disabled)
        };
    }
}
