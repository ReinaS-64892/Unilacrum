// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Synthetic FBX models with exactly one triangle per material slot.
internal static class TriangleFixture
{
    public static void VerifyCollider(GameObject model, bool expected)
    {
        var colliders = model.GetComponentsInChildren<Collider>(true);
        if (colliders.Length != (expected ? 1 : 0))
            throw new InvalidDataException($"Unexpected collider count for {model.name}.");
        if (!expected) return;
        var mesh = model.GetComponentInChildren<MeshFilter>(true);
        if (colliders[0] is not MeshCollider c || c.gameObject != mesh.gameObject ||
            !c.sharedMesh || c.sharedMesh != mesh.sharedMesh || !c.enabled || c.convex || c.isTrigger ||
            c.providesContacts || c.layerOverridePriority != 0 || c.includeLayers.value != 0 || c.excludeLayers.value != 0 ||
            c.sharedMaterial || (int)c.cookingOptions != 30)
            throw new InvalidDataException($"MeshCollider mismatch for {model.name}.");
    }

    static void CheckEmission(string name, Material original, Material result)
    {
        bool enabled = original.IsKeywordEnabled("_EMISSION");
        if (System.Array.Exists(result.shaderKeywords, keyword => keyword == "_EMISSION") != enabled)
            throw new InvalidDataException($"{name} emission keyword differs.");
        if (name.StartsWith("MatMode1")) return;
        if (result.shader.name != original.shader.name ||
            result.globalIlluminationFlags != original.globalIlluminationFlags)
            throw new InvalidDataException($"{name} shader or emission flags differ.");
        var copy = new Material(result);
        try
        {
            if (!copy.HasProperty("_EmissionColor")) copy.shader = Shader.Find(result.shader.name);
            var expected = original.GetColor("_EmissionColor");
            var actual = copy.GetColor("_EmissionColor");
            if (NumericChecks.Differs(Vector4.Distance(actual, expected), .0001f))
                throw new InvalidDataException($"{name} emission {expected} vs {actual}.");
        }
        finally { Object.DestroyImmediate(copy); }
    }

    public static void CheckTransparent(string name, Material original, Material result)
    {
        var copy = new Material(result);
        try
        {
            // Headless bundle loads can omit shader metadata. Rebind on a copy
            // before reading the serialized float properties.
            if (!copy.HasProperty("_Mode")) copy.shader = Shader.Find(result.shader.name);
            if (original.shader.name != "Standard" || result.shader.name != original.shader.name ||
                result.renderQueue != original.renderQueue ||
                result.GetTag("RenderType", false) != original.GetTag("RenderType", false) ||
                !System.Array.Exists(result.shaderKeywords, keyword => keyword == "_ALPHAPREMULTIPLY_ON"))
                throw new InvalidDataException($"{name} transparency mismatch {result.shader.name} queue={result.renderQueue} tag={result.GetTag("RenderType", false)} keywords={string.Join(",", result.shaderKeywords)}.");
            foreach (string property in new[] { "_Mode", "_SrcBlend", "_DstBlend", "_ZWrite" })
                if (copy.GetFloat(property) != original.GetFloat(property))
                    throw new InvalidDataException($"{name} {property} differs.");
        }
        finally { Object.DestroyImmediate(copy); }
    }

    public static void Compare(string name, GameObject source, GameObject result,
        System.Func<Material, Color> savedColor)
    {
        var original = source.GetComponentInChildren<MeshFilter>();
        var copy = result.GetComponentInChildren<MeshFilter>();
        var mesh = copy.sharedMesh;
        var reference = original.sharedMesh;
        var colors = original.GetComponent<MeshRenderer>().sharedMaterials;
        var materials = copy.GetComponent<MeshRenderer>().sharedMaterials;
        bool multi = name.StartsWith("MatMode") || name is "Multi" or "SwapMulti" or "ColliderMulti" or "ExtraUV";
        bool colored = name.StartsWith("TexSlot") || name is "Colored" or "Layers" or "SwapColored" or "Baked_Colored";
        int slots = multi ? 2 : 1;
        if (!mesh || !reference || mesh.subMeshCount != slots || reference.subMeshCount != slots ||
            materials.Length != slots || colors.Length != slots)
            throw new InvalidDataException($"Unexpected resources or slot count for {name}.");

        if (name == "MatMode0None" && (colors[0] != colors[1] || materials[0] != materials[1]))
            throw new InvalidDataException("Disabled material import should reuse one default material.");
        int count = slots * 3;
        int uvCount = multi ? 8 : colored ? 1 : 0;
        if (mesh.vertexCount != count || mesh.normals.Length != count || mesh.tangents.Length != count ||
            mesh.colors.Length != reference.colors.Length || mesh.colors.Length != (colored ? count : 0))
            throw new InvalidDataException($"{name} vertex channel count mismatch.");

        for (int slot = 0; slot < slots; slot++)
        {
            if (NumericChecks.Differs(Vector4.Distance(colors[slot].color, savedColor(materials[slot])), .0001f))
                throw new InvalidDataException($"{name} slot {slot}: {colors[slot].color} vs {savedColor(materials[slot])}");
            if (name.Contains("Phong") || name.Contains("Shine") || name.StartsWith("MatMode2") &&
                (colors[slot].color.a < 1 || colors[slot].IsKeywordEnabled("_EMISSION")))
            {
                var saved = new Material(materials[slot]);
                try
                {
                    if (!saved.HasProperty("_Glossiness")) saved.shader = Shader.Find(materials[slot].shader.name);
                    if (!saved.HasProperty("_Glossiness") || NumericChecks.Differs(
                            Mathf.Abs(colors[slot].GetFloat("_Glossiness") - saved.GetFloat("_Glossiness")), .0001f))
                        throw new InvalidDataException($"{name} slot {slot} smoothness differs.");
                }
                finally { Object.DestroyImmediate(saved); }
            }
            if (name.Contains("Glow")) CheckEmission(name, colors[slot], materials[slot]);
            if (colors[slot].color.a < 1 || name.EndsWith("TransparentColor")) CheckTransparent(name, colors[slot], materials[slot]);
            int[] a = reference.GetTriangles(slot), b = mesh.GetTriangles(slot);
            if (a.Length != 3 || b.Length != 3) throw new InvalidDataException("Expected one triangle per slot.");
            // A cyclic shift of the first corner is harmless. Reversing winding is not.
            int shift = System.Array.FindIndex(b, index =>
                Vector3.Distance(reference.vertices[a[0]], mesh.vertices[index]) < .0001f);
            if (shift < 0) throw new InvalidDataException($"{name} slot {slot} missing first corner.");
            for (int i = 0; i < 3; i++)
            {
                int src = a[i], dst = b[(shift + i) % 3];
                if (NumericChecks.Differs(Vector3.Distance(reference.vertices[src], mesh.vertices[dst]), .0001f) ||
                    NumericChecks.Differs(Vector3.Distance(reference.normals[src], mesh.normals[dst]), .0001f) ||
                    NumericChecks.Differs(Vector4.Distance(reference.tangents[src], mesh.tangents[dst]), .0001f) ||
                    (mesh.colors.Length != 0 && NumericChecks.Differs(Vector4.Distance(reference.colors[src], mesh.colors[dst]), .0001f)))
                    throw new InvalidDataException($"{name} slot {slot} corner {i} geometry, winding or attributes differ.");
                for (int channel = 0; channel < 8; channel++)
                {
                    var left = new List<Vector2>();
                    var right = new List<Vector2>();
                    reference.GetUVs(channel, left);
                    mesh.GetUVs(channel, right);
                    if (left.Count != right.Count || left.Count != (channel < uvCount ? count : 0) ||
                        (left.Count > 0 && NumericChecks.Differs(Vector2.Distance(left[src], right[dst]), .0001f)))
                        throw new InvalidDataException($"{name} slot {slot} corner {i} UV{channel} mismatch.");
                }
            }
        }
        Debug.Log($"FBX_COMPARE {name} vertices={count} submeshes={slots} uvSets={uvCount} colors={mesh.colors.Length}");
    }
}

internal static class NumericChecks
{
    static readonly Dictionary<double, (int Count, int Nonzero, double Max)> errors = new();

    public static bool Differs(double error, double limit)
    {
        if (!(error >= 0 && error <= limit)) return true;
        errors.TryGetValue(limit, out var stats);
        errors[limit] = (stats.Count + 1, stats.Nonzero + (error == 0 ? 0 : 1), System.Math.Max(error, stats.Max));
        return false;
    }

    public static void Report(string group)
    {
        foreach (var pair in errors)
        {
            var s = pair.Value;
            Debug.Log($"FBX_NUMERIC {group} limit={pair.Key:G7} max={s.Max:G7} exact={s.Count-s.Nonzero} withinTolerance={s.Nonzero}");
        }
        errors.Clear();
    }
}
