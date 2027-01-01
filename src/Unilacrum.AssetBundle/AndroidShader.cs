// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Unilacrum.AssetBundle
{
    // Android avatar builds retain the full fallback chain even with every pass stripped.
    // Use stable keys so another material can reference the same dependency directly.
    internal sealed class AndroidShader
    {
        internal readonly string Guid, Name;
        internal readonly string? File;
        internal readonly AndroidShader? Fallback;
        internal string FallbackName => this == MobileDiffuse ? "Diffuse" : Fallback?.Name ?? "";
        internal string Key => "AvatarShader.Android." + Guid;

        AndroidShader(string guid, string name, string? file, AndroidShader? fallback)
        {
            Guid = guid;
            Name = name;
            File = file;
            Fallback = fallback;
        }

        internal static readonly AndroidShader VertexLit = new("e9091a529d116aaa1100e9994ea86742",
            "Legacy Shaders/VertexLit", null, null);
        internal static readonly AndroidShader Diffuse = new("a3150e489d11e07b1100e6bb4ea86742",
            "Legacy Shaders/Diffuse", null, VertexLit);
        internal static readonly AndroidShader MobileDiffuse = new("2dcd9e0568e0a6f45b92c60ba2eb16a0",
            "VRChat/Mobile/Diffuse", "Diffuse", Diffuse);
        internal static readonly AndroidShader StandardLite = new("0b7113dea2069fc4e8943843eff19f70",
            "VRChat/Mobile/Standard Lite", "StandardLite", MobileDiffuse);
        internal static readonly AndroidShader ToonStandard = new("e765db0afa7ecfc44ade2e4e2491f65a",
            "VRChat/Mobile/Toon Standard", "ToonStandard", MobileDiffuse);
        internal string RelativeFile => this == ToonStandard ? "ToonStandard/ToonStandard.shader" : $"VRChat-Mobile-{File}.shader";
        static readonly AndroidShader[] Supported =
        {
            MobileDiffuse, StandardLite, ToonStandard,
            new("affc81f3d164d734d8f13053effb1c5c", "VRChat/Mobile/Toon Lit", "ToonLit", MobileDiffuse),
            new("3ad043b7f9839cb48a75a9238d433dec", "VRChat/Mobile/MatCap Lit", "MatCapLit", MobileDiffuse),
            new("f8c1f8ac363df824899534a0b30eef00", "VRChat/Mobile/Bumped Diffuse", "BumpedDiffuse", MobileDiffuse)
        };

        internal static AndroidShader ForName(string name) => Supported.Single(s => s.Name == name);

        internal static AndroidShader ForMaterial(string guid)
        {
            foreach (var shader in Supported)
                if (shader.Guid == guid) return shader;
            throw new System.NotSupportedException($"Unsupported Android avatar shader GUID '{guid}'. Expected a supported VRCSDK Mobile shader.");
        }

        internal IEnumerable<AndroidShader> Dependencies()
        {
            for (var next = Fallback; next != null; next = next.Fallback) yield return next;
        }

        internal static Dictionary<string, AndroidShader> Plan(IReadOnlyDictionary<string, ObjectSnapshot> snapshots,
            IEnumerable<string> materials)
        {
            var result = new Dictionary<string, AndroidShader>();
            foreach (var key in materials)
            {
                var direct = Supported.SingleOrDefault(s => s.Key == key)
                    ?? throw new System.NotSupportedException("Android requires stripped VRCSDK Mobile shader snapshots.");
                result[key] = direct;
                foreach (var dependency in direct.Dependencies()) result[dependency.Key] = dependency;
            }
            foreach (var asset in result.Values)
            {
                if (!snapshots.TryGetValue(asset.Key, out var shader) || shader.TypeName != "Shader" ||
                    shader["guid"].GetValue<string>() != asset.Guid || shader["name"].GetValue<string>() != asset.Name ||
                    shader["passes"].Children.Count != 0 || shader["m_FallbackName"].GetValue<string>() != asset.FallbackName)
                    throw new InvalidDataException($"Missing or invalid stripped Android shader {asset.Name}.");
                var guid = shader["m_AssetGUID"];
                for (int i = 0; i < 4; i++)
                {
                    var word = new string(asset.Guid.Substring(i * 8, 8).Reverse().ToArray());
                    if (guid[$"data[{i}]"].GetValue<ulong>() != System.Convert.ToUInt32(word, 16))
                        throw new InvalidDataException($"Mismatched Android shader GUID for {asset.Name}.");
                }
            }
            return result;
        }
    }
}
