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
            : path.StartsWith("Packages/jp.lilxyzw.liltoon/", StringComparison.Ordinal) ||
              path.StartsWith(project ? "Assets/" : "Assets/lilToon/", StringComparison.Ordinal));
        if (!allowed || !path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Shader outside the selected local shader profile.");
    }

    static Field Number(string name, int value) => Field.Scalar(name, "int", value);
    static Field Text(string name, string value) => Field.Scalar(name, "string", value);
    static Field List(string name, string element, IEnumerable<Field> fields) =>
        Field.Group(name, "vector", fields, element);

    static Field Compile(ShaderData.Pass pass, ShaderType type, string[] keywords)
    {
        var result = pass.CompileVariant(type, keywords, ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
        if (!result.Success || result.ShaderData.Length == 0)
            throw new InvalidDataException($"Cannot compile {pass.Name} {type} for D3D11.");

        Field Constant(ShaderData.ConstantInfo field)
        {
            if (field.StructSize != 0) throw new NotSupportedException("Structured shader constant.");
            return Field.Group("data", "Constant", new[] {
                Text("name", field.Name), Number("offset", field.Index), Number("size", field.ArraySize),
                Number("type", (int)field.DataType), Number("rows", field.Rows), Number("columns", field.Columns),
                Text("kind", field.ConstantType.ToString())
            });
        }

        return Field.Group(type.ToString(), "D3D11", new[] {
            Field.Scalar("program", "bytes", result.ShaderData),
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
        });
    }

    static Field Read(SerializedProperty parent, string name)
    {
        using var property = parent.FindPropertyRelative(name);
        if (property == null) throw new InvalidDataException($"Missing shader property {name}.");
        return SerializedObjectCapture.CaptureProperty(property);
    }

    // ShaderData exposes the resolved passes. SerializedObject also exposes
    // the UsePass references, which are needed to find their render states.
    Field RenderState(SerializedProperty pass)
    {
        using var use = pass.FindPropertyRelative("m_UseName");
        string reference = use.stringValue;
        if (reference.Length == 0) return Read(pass, "m_State");
        int separator = reference.LastIndexOf('/');
        if (separator <= 0) throw new InvalidDataException("Invalid UsePass name.");
        var dependency = Shader.Find(reference.Substring(0, separator));
        if (!dependency) throw new InvalidDataException("Missing UsePass shader.");
        CheckSource(dependency);
        using var source = new SerializedObject(dependency);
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
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && !shader.isSupported)
            throw new NotSupportedException($"The host {SystemInfo.graphicsDeviceType} cannot resolve this shader.");
        using var source = new SerializedObject(shader);
        using var parsed = source.FindProperty("m_ParsedForm");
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
                pass.HasShaderStage(ShaderType.Hull) ||
                pass.HasShaderStage(ShaderType.Domain))
                throw new NotSupportedException($"Unsupported pass {pass.Name}.");
            // Explicit shadow passes may declare the pass macro itself as a
            // required multi_compile option. Select it for every shader stage.
            string[] keywords = mode switch {
                "" => Array.Empty<string>(),
                "SHADOWCASTER" => new[] { "SHADOWS_DEPTH", "UNITY_PASS_SHADOWCASTER" },
                _ => new[] { "DIRECTIONAL" }
            };
            var stages = new List<Field> {
                RenderState(rawPass), Read(rawPass, "m_Tags"),
                Compile(pass, ShaderType.Vertex, keywords), Compile(pass, ShaderType.Fragment, keywords)
            };
            if (pass.HasShaderStage(ShaderType.Geometry)) stages.Add(Compile(pass, ShaderType.Geometry, keywords));
            captured.Add(Field.Group("data", "Pass", stages));
        }
        if (!captured.Any(p => p.Children.Any(f => f.Name == "Vertex"))) throw new InvalidDataException("No supported shader passes.");
        string key = "AvatarShader." + shaders.Count;
        owner.AddSnapshot(new ObjectSnapshot(key, "Shader", new[] {
            Text("name", shader.name), Read(parsed, "m_PropInfo"), Read(sub, "m_Tags"), Read(sub, "m_LOD"),
            List("passes", "Pass", captured)
        }));
        shaders.Add(shader, key);
        AvatarCapture.Detail($"ULAC_SHADER key={key} passes={captured.Count} properties={shader.GetPropertyCount()}");
        return key;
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
        bool billboard = selected.name == "Unilacrum/AvatarParticles";
        var targets = new List<Field>();
        foreach (string name in material.GetTexturePropertyNames())
        {
            if (billboard && selected.FindPropertyIndex(name) < 0) continue;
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
        using var tags = source.FindProperty("stringTagMap");
        using var disabled = source.FindProperty("disabledShaderPasses");
        Field Values(string name)
        {
            var saved = Read(properties, name);
            if (!billboard) return saved;
            // Only transfer properties declared by the replacement pass. Cached
            // parameters of the source shader can contain 1/0 for disabled fades.
            return Field.Group(saved.Name, saved.TypeName, saved.Children.Where(pair =>
                selected.FindPropertyIndex(pair["first"].GetValue<string>()) >= 0), saved.ElementType);
        }
        owner.AddSnapshot(new ObjectSnapshot("AvatarMaterial." + id, "Material", new[] {
            Field.Reference("shader", "Shader", shader), Number("queue", material.renderQueue),
            List("renderTargets", "RenderTarget", targets),
            Values("m_Ints"), Values("m_Floats"), Values("m_Colors"),
            SerializedObjectCapture.CaptureProperty(tags), SerializedObjectCapture.CaptureProperty(disabled)
        }));
    }
}
