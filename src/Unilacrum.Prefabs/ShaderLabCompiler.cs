// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;

namespace Unilacrum.Prefabs;

// Project BRP ShaderLab properties and .mat values into the same snapshot
// contract as the public Editor adapter. Compilation is batched across materials.
internal sealed partial class ShaderLabCompiler(SceneDocument scene, Func<string, string> resolve,
    Func<V, string> texture, Action<string, int> compile, Func<V, string?>? renderTarget = null)
{
    sealed record Shader(string Key, string Source, F[] Properties, Pass[] Passes,
        SortedSet<string>? TextureFeatures = null, string? TagSource = null, string? AssetGuid = null);

    static IEnumerable<F> ShaderGuid(string? guid)
    {
        if (guid?.Length != 32 || !Guid.TryParseExact(guid, "N", out _)) yield break;
        // Unity displays the least significant nibble of each word first.
        yield return F.Group("m_AssetGUID", "GUID", Enumerable.Range(0, 4).Select(i =>
            UInt($"data[{i}]", Convert.ToUInt32(new string(guid.Substring(i * 8, 8).Reverse().ToArray()), 16))));
    }

    string? lilToonDirectory;
    readonly Dictionary<string, Shader> shaders = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> materialSources = new(StringComparer.OrdinalIgnoreCase);
    static F Text(string key, string value) => F.Scalar(key, "string", value);
    static F Int(string key, int n) => F.Scalar(key, "int", n);
    static F UInt(string key, uint n) => F.Scalar(key, "unsigned int", n);
    static F Float(string key, float n) => F.Scalar(key, "float", n);
    static F Flag(string key, bool value) => F.Scalar(key, "bool", value);
    static F List(string key, string type, IEnumerable<F> fields) => F.Group(key, "vector", fields, type);
    static F Row(string type, params F[] fields) => F.Group("data", type, fields);
    static F Pair(string key, F value) => Row("pair", Text("first", key), value);
    static float Real(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    static string Value(V v, string key, string fallback = "") => v.Values(key).SingleOrDefault()?.Scalar ?? fallback;
    static int Number(V v, string key, int fallback = 0) =>
        v.Values(key).SingleOrDefault() is { } n ? int.Parse(n.Scalar, CultureInfo.InvariantCulture) : fallback;

    static readonly Regex Property = new("""
        \G\s*(?<attrs>(?:\[[^\]]*\]\s*)*)(?<name>\w+)\s*\(\s*"(?<desc>(?:\\.|[^"\\])*)"\s*,\s*(?<type>\w+)\s*(?:\(\s*(?<min>[^,]+),\s*(?<max>[^)]+)\))?\s*\)\s*=\s*(?<default>"[^"]*"\s*\{[^{}]*\}|\([^)]*\)|[0-9eE+.-]+)
        """, RegexOptions.CultureInvariant);
    static IEnumerable<F> Properties(string source)
    {
        var block = Regex.Match(source, @"\bProperties\s*\{(.*?)\}\s*(?:CGINCLUDE|HLSLINCLUDE|Category|SubShader)\b", RegexOptions.Singleline);
        if (!block.Success) throw new InvalidDataException("Missing ShaderLab Properties.");
        string body = block.Groups[1].Value.Trim();
        for (int pos = 0; pos < body.Length;)
        {
            var match = Property.Match(body, pos);
            if (!match.Success) throw new NotSupportedException("Unsupported ShaderLab property declaration.");
            pos += match.Length;
            string Part(string group) => match.Groups[group].Value;
            string name = Part("name");
            if (name == "_DummyProperty") continue;
            var attributes = new List<F>();
            uint flags = 0;
            foreach (Match attribute in Regex.Matches(Part("attrs"), @"\[([^\]]+)\]"))
            {
                var label = attribute.Groups[1].Value;
                uint bit = label.ToLowerInvariant() switch {
                    "hideininspector" => 1, "perrendererdata" => 2, "noscaleoffset" => 4, "normal" => 8,
                    "hdr" => 16, "gamma" => 32, "nonmodifiabletexturedata" => 64, "maintexture" => 128, "maincolor" => 256, _ => 0
                };
                if (bit == 0) attributes.Add(Text("data", label));
                flags |= bit;
            }
            string kind = Part("type").ToLowerInvariant(), raw = Part("default").Trim(), tex = "";
            int type = kind switch {
                "color" => 0, "vector" => 1, "float" or "int" => 2, "range" => 3,
                "2d" or "cube" or "3d" or "2darray" or "cubearray" => 4, "integer" => 5,
                _ => throw new NotSupportedException("Unsupported ShaderLab property type.")
            };
            float[] values = new float[4];
            int dimension = 1;
            if (type == 4)
            {
                var texture = Regex.Match(raw, @"^""([^""]*)""\s*\{[^{}]*\}$");
                if (!texture.Success) throw new NotSupportedException("Expected a ShaderLab texture default.");
                tex = texture.Groups[1].Value;
                dimension = kind switch { "2d" => 2, "3d" => 3, "cube" => 4, "2darray" => 5, _ => 6 };
            }
            else if (type <= 1)
            {
                var parts = raw.Trim('(', ')').Split(',');
                if (parts.Length == 3) parts = [.. parts, "1"];
                if (parts.Length != 4) throw new InvalidDataException("Expected three or four shader property components.");
                values = parts.Select(Real).ToArray();
            }
            else
            {
                values[0] = Real(raw);
                if (type == 3) { values[1] = Real(Part("min")); values[2] = Real(Part("max")); }
            }
            yield return Row("SerializedProperty", Text("m_Name", name), Text("m_Description", Part("desc")),
                List("m_Attributes", "string", attributes), Int("m_Type", type), UInt("m_Flags", flags),
                Float("m_DefValue[0]", values[0]), Float("m_DefValue[1]", values[1]),
                Float("m_DefValue[2]", values[2]), Float("m_DefValue[3]", values[3]),
                F.Group("m_DefTexture", "SerializedTextureProperty", [Text("m_DefaultName", tex), Int("m_TexDim", dimension)]));
        }
    }

    // Use the same build-local source for the main asset, its selected
    // UsePass programs and their dependency snapshots. Keep project identity.
    internal Func<string, string?>? GeneratedShaderSource { get; set; }
    string ProgramSource(string file) => Source(file, GeneratedShaderSource?.Invoke(file));

    static string Source(string file, string? generated = null)
    {
        // ShaderLab labels can span lines and contain URLs and comment delimiters.
        return Regex.Replace(generated ?? File.ReadAllText(file), """"("(?:\\.|[^"\\])*")|/\*.*?\*/|//[^\n]*"""",
            m => m.Groups[1].Success ? m.Value : " ", RegexOptions.Singleline);
    }

    // The caller controls whether project programs are permitted.
    readonly HashSet<string> unsupportedShaders = new(StringComparer.Ordinal);

    internal bool TryAuthoredMaterial(string id, V mat, string guid, Action<string>? diagnostic = null)
        => TryAuthoredMaterial(id, mat, guid, out _, diagnostic);

    internal bool TryAuthoredMaterial(string id, V mat, string guid, out bool geometry, Action<string>? diagnostic = null)
    {
        geometry = false;
        if (unsupportedShaders.Contains(guid)) return false;
        var file = resolve(guid);
        if (!materialSources.TryGetValue(guid, out var source))
        {
            if (!file.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) return false;
            materialSources.Add(guid, source = ProgramSource(file));
        }
        bool surface = Regex.IsMatch(source, @"#pragma\s+surface\b");
        var package = LilToonDirectory(file);
        var directory = package ?? Path.GetDirectoryName(file)!;
        bool staged = package != null;
        bool multi = staged && Regex.IsMatch(source, @"(?m)^[ \t]*#define[ \t]+LIL_MULTI\b");
        string[] features = staged && !multi ? [] : ProgramFeatures(source, mat);
        if (multi) features = features.Where(k => k != "_EMISSION").ToArray();
        string key = "authored:" + guid + ":" + string.Join(" ", features);
        if (!shaders.TryGetValue(key, out var shader))
        {
            try
            {
                string? tags = null;
                var passes = surface ? SurfacePasses(source, directory, features) : ProgramPasses(source, directory, features, staged, out tags);
                if (passes == null)
                {
                    diagnostic?.Invoke(surface ? "Unsupported surface program." : "Unsupported pass layout or program.");
                    unsupportedShaders.Add(guid);
                    return false;
                }
                shader = new Shader($"AvatarShader.{shaders.Count}", source, Properties(source).ToArray(), passes,
                    staged && !multi ? new SortedSet<string>(StringComparer.Ordinal) : null, tags, guid);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidDataException or FormatException or OverflowException)
            {
                diagnostic?.Invoke(e.Message);
                unsupportedShaders.Add(guid);
                return false;
            }
            shaders.Add(key, shader);
        }
        if (staged)
        {
            // One batch shares a single include tree and its license notices.
            if (lilToonDirectory != null && lilToonDirectory != directory)
                throw new NotSupportedException("Cannot combine multiple lilToon installations in one shader batch.");
            lilToonDirectory = directory;
        }
        geometry = shader.Passes.Any(p => p.Geometry);
        AddMaterial(id, mat, shader);
        return true;
    }

    void AddMaterial(string id, V mat, Shader shader, string colorProperty = "_Color",
        IEnumerable<string>? retainedKeywords = null)
    {
        var saved = mat["m_SavedProperties"];
        var declared = shader.Properties.Select(p => p["m_Name"].GetValue<string>()).ToHashSet();
        IEnumerable<(string Key, V Value)> Entries(string key) =>
            (saved.Values(key).SingleOrDefault()?.Items ?? []).SelectMany(i => i.Entries)
                .Where(p => declared.Contains(p.Key.Scalar)).Select(p => (p.Key.Scalar, p.Value));
        var bindings = new List<SceneTextureBinding>();
        var slots = new List<F>();
        var targets = new List<F>();
        foreach (var (property, v) in Entries("m_TexEnvs"))
        {
            var pointer = v["m_Texture"];
            var scale = v["m_Scale"];
            var offset = v["m_Offset"];
            var uv = new Vector4(Real(scale["x"].Scalar), Real(scale["y"].Scalar), Real(offset["x"].Scalar), Real(offset["y"].Scalar));
            int builtin = Value(pointer, "guid") == "0000000000000000f000000000000000"
                ? pointer["fileID"].Scalar switch { "10300" => 10300, "10307" => 10307, _ => 0 } : 0;
            if (pointer["fileID"].Scalar != "0")
            {
                // Regular lilToon passes guard optional samples with LIL_FEATURE_<slot>.
                // Collect the union across materials sharing this shader, including
                // textures generated during the build. Multi uses its own keywords.
                if (shader.TextureFeatures != null && Regex.IsMatch(property, @"\A_[A-Za-z][A-Za-z0-9_]*\z"))
                    shader.TextureFeatures.Add("LIL_FEATURE" + property);
                if (renderTarget?.Invoke(pointer) is { } target)
                    targets.Add(Row("RenderTarget", Text("property", property),
                        F.Reference("texture", "PPtr<RenderTexture>", target),
                        Float("scaleX", uv.X), Float("scaleY", uv.Y), Float("offsetX", uv.Z), Float("offsetY", uv.W)));
                else if (builtin == 0)
                {
                    string image = texture(pointer);
                    bindings.Add(new(image, property, scene.Textures[image].Name, "",
                        new Matrix3x2(uv.X, 0, 0, uv.Y, uv.Z, uv.W), uv));
                }
            }
            // Keep the player resource pointer, without importing an image.
            slots.Add(Row("TextureSlot", [Text("property", property),
                .. builtin != 0 ? new[] { Int("builtinTextureId", builtin) } : Array.Empty<F>(),
                F.Group("m_Scale", "Vector2", [Float("x", uv.X), Float("y", uv.Y)]),
                F.Group("m_Offset", "Vector2", [Float("x", uv.Z), Float("y", uv.W)])]));
        }
        var colors = Entries("m_Colors").ToDictionary(p => p.Key, p => p.Value);
        var color = colors.GetValueOrDefault(colorProperty);
        float Channel(string c) => color == null ? 1 : Real(color[c].Scalar);
        scene.AddHdrMaterial(id, new(Channel("r"), Channel("g"), Channel("b")), bindings, Channel("a"));
        var tags = mat.Values("stringTagMap").SingleOrDefault()?.Entries.Select(p =>
            Pair(p.Key.Scalar, Text("second", p.Value.Scalar))) ?? [];
        var disabled = mat.Values("disabledShaderPasses").SingleOrDefault()?.Items.Select(p => Text("data", p.Scalar)) ?? [];
        var data = new ObjectSnapshot("AvatarMaterial." + id, "Material", [
            F.Reference("shader", "Shader", shader.Key), Text("name", Value(mat, "m_Name")),
            Int("queue", Number(mat, "m_CustomRenderQueue", -1)), Int("m_LightmapFlags", Number(mat, "m_LightmapFlags", 4)),
            Flag("m_EnableInstancingVariants", Number(mat, "m_EnableInstancingVariants") != 0),
            Flag("m_DoubleSidedGI", Number(mat, "m_DoubleSidedGI") != 0),
            List("stringTagMap", "pair", tags), List("disabledShaderPasses", "string", disabled),
            List("m_ValidKeywords", "string", ProgramFeatures(shader.Source, mat)
                .Intersect(retainedKeywords ?? shader.Passes.SelectMany(Dynamic)).Select(k => Text("data", k))),
            List("textureSlots", "TextureSlot", slots),
            .. targets.Count == 0 ? Array.Empty<F>() : [List("renderTargets", "RenderTarget", targets)],
            List("m_Floats", "pair", Entries("m_Floats").Select(p => Pair(p.Key, Float("second", Real(p.Value.Scalar))))),
            List("m_Ints", "pair", Entries("m_Ints").Select(p => Pair(p.Key, Int("second", int.Parse(p.Value.Scalar, CultureInfo.InvariantCulture))))),
            List("m_Colors", "pair", colors.Select(p => Pair(p.Key, F.Group("second", "ColorRGBA",
                "rgba".Select(c => Float(c.ToString(), Real(p.Value[c.ToString()].Scalar)))))))]);
        scene.Roots.Single().AddSnapshot(data);
    }
}
