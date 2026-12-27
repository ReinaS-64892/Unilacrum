// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Unity;
using UnityEditor;
using UnityEngine;

public static class TextureProbe
{
    public static void Verify()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Textured.fbx");
        var reference = source.GetComponentInChildren<MeshRenderer>().sharedMaterial;
        var grid = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Grid.png");
        if (!grid || reference.mainTexture != grid)
            throw new InvalidDataException("Expected Unity to resolve the synthetic diffuse texture.");
        using var stream = File.OpenRead("Textured.ulac");
        var scene = ScenePackage.Read(stream);
        var link = scene.Materials.Values.Single().Textures.Single();
        if (link.FileName != "Grid.png" || link.Property != "DiffuseColor" || link.UVSet != "UVMap" ||
            !link.ClampU || link.ClampV || link.Embedded || !link.UVToTexture.IsIdentity)
            throw new InvalidDataException("Texture binding mismatch.");
        using (var result = UnityScene.Export(scene, null, reference.shader, null, null,
            (material, binding) => material.mainTexture = binding.FileName == "Grid.png" ? grid : null))
        {
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            if (copy.mainTexture != reference.mainTexture ||
                copy.mainTextureOffset != reference.mainTextureOffset ||
                copy.mainTextureScale != reference.mainTextureScale)
                throw new InvalidDataException("Diffuse texture or UV transform differs.");
        }
        if (!grid) throw new InvalidDataException("Destroyed borrowed texture.");
        var importer = (TextureImporter)AssetImporter.GetAtPath("Assets/Grid.png");
        importer.isReadable = true;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.mipmapEnabled = true;
        importer.wrapModeU = TextureWrapMode.Clamp;
        importer.wrapModeV = TextureWrapMode.Repeat;
        importer.filterMode = FilterMode.Trilinear;
        importer.SaveAndReimport();
        grid = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Grid.png");
        reference = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Textured.fbx")
            .GetComponentInChildren<MeshRenderer>().sharedMaterial;
        UnityScene.CaptureTexture(scene, link.Id, grid);
        using var bytes = new MemoryStream();
        ScenePackage.Write(bytes, scene);
        bytes.Position = 0;
        Texture2D restored;
        using (var result = UnityScene.Export(ScenePackage.Read(bytes), null, reference.shader))
        {
            var material = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            restored = (Texture2D)material.mainTexture;
            if (!restored || restored == grid || restored.mipmapCount != 2 || restored.isDataSRGB != grid.isDataSRGB ||
                restored.filterMode != grid.filterMode || restored.wrapModeU != grid.wrapModeU ||
                restored.wrapModeV != grid.wrapModeV || material.color != reference.color)
                throw new InvalidDataException("Embedded texture or tint differs.");
            for (int mip = 0; mip < grid.mipmapCount; mip++)
                if (!restored.GetPixels32(mip).SequenceEqual(grid.GetPixels32(mip)))
                    throw new InvalidDataException("Embedded mip differs.");
        }
        if (restored || !grid) throw new InvalidDataException("Incorrect texture lifetime.");
        foreach (string name in new[] { "GlowMap", "GlowDual", "GlowDark", "GlowLegacy" })
        {
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var links = mapped.Materials.Values.Single().Textures;
            var id = links.Select(t => t.Id).Distinct().Single();
            UnityScene.CaptureTexture(mapped, id, grid);
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            var image = (Texture2D)copy.GetTexture("_EmissionMap");
            if (original.GetTexture("_EmissionMap") != grid || !image || image == grid ||
                !image.GetPixels32().SequenceEqual(grid.GetPixels32()) ||
                copy.mainTexture != (original.mainTexture ? image : null) ||
                copy.color != original.color || copy.GetColor("_EmissionColor") != original.GetColor("_EmissionColor") ||
                copy.globalIlluminationFlags != original.globalIlluminationFlags ||
                copy.IsKeywordEnabled("_EMISSION") != original.IsKeywordEnabled("_EMISSION"))
                throw new InvalidDataException($"Emission map differs for {name}.");
            Debug.Log("EMISSION_MAP_OK " + name);
        }
        foreach (string name in new[] { "TileDiffuse", "TileMirror", "TileZero", "GlowTile", "BumpNormal", "BumpZero", "BumpBoth", "BumpLegacy" })
        {
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var binding = mapped.Materials.Values.Single().Textures.Single();
            if (name == "TileDiffuse" && binding.UVToTexture.M12 == 0)
                throw new InvalidDataException("Lost the source texture rotation.");
            UnityScene.CaptureTexture(mapped, binding.Id, grid);
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            bool normal = name.StartsWith("Bump");
            if (normal && (!binding.IsNormalMap || !copy.IsKeywordEnabled("_NORMALMAP") ||
                copy.GetFloat("_BumpScale") != original.GetFloat("_BumpScale")))
                throw new InvalidDataException($"Normal map strength differs for {name}.");
            var property = normal ? "_BumpMap" : name == "GlowTile" ? "_EmissionMap" : "_MainTex";
            if (!copy.GetTexture(property) || original.GetTexture(property) != grid ||
                copy.GetTextureOffset(property) != original.GetTextureOffset(property) ||
                copy.GetTextureScale(property) != original.GetTextureScale(property))
                throw new InvalidDataException($"Material UV transform differs for {name}.");
            Debug.Log("UV_TRANSFORM_OK " + name);
        }
        var upperImporter = (TextureImporter)AssetImporter.GetAtPath("Assets/Upper.png");
        upperImporter.isReadable = true;
        upperImporter.textureCompression = TextureImporterCompression.Uncompressed;
        upperImporter.SaveAndReimport();
        var upper = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Upper.png");
        foreach (string name in new[] { "Layered10", "Layered11", "Layered20", "Layered21",
            "LayeredEmissiveColor", "LayeredNormalMap", "LayeredBump" })
        {
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var links = mapped.Materials.Values.Single().Textures;
            var extra = name == "LayeredEmissiveColor" ? "_EmissionMap" :
                name is "LayeredNormalMap" or "LayeredBump" ? "_BumpMap" : null;
            if (links.Count != (extra == null ? 1 : 2) ||
                original.mainTexture != (name.EndsWith("1") ? upper : grid) ||
                (extra != null && original.GetTexture(extra) != upper))
                throw new InvalidDataException($"Unexpected layer selection for {name}.");
            foreach (var linkInfo in links)
            {
                var slot = linkInfo.Property == "DiffuseColor" ? "_MainTex" : extra;
                var image = (Texture2D)original.GetTexture(slot);
                if (linkInfo.FileName != image.name + ".png" || linkInfo.UVToTexture.M12 == 0)
                    throw new InvalidDataException($"Layer binding differs for {name}.");
                UnityScene.CaptureTexture(mapped, linkInfo.Id, image);
            }
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            if (copy.color != original.color || copy.GetColor("_EmissionColor") != original.GetColor("_EmissionColor"))
                throw new InvalidDataException($"Layer tint differs for {name}.");
            foreach (var slot in new[] { "_MainTex", "_EmissionMap", "_BumpMap" })
                if ((bool)copy.GetTexture(slot) != (bool)original.GetTexture(slot) ||
                    copy.GetTextureScale(slot) != original.GetTextureScale(slot) ||
                    copy.GetTextureOffset(slot) != original.GetTextureOffset(slot))
                    throw new InvalidDataException($"Layer transform differs for {name} {slot}.");
            Debug.Log("LAYERED_OK " + name);
        }
        foreach (string property in new[] { "DiffuseColor", "EmissiveColor", "NormalMap", "Bump" })
        foreach (int mode in new[] { 1, 2 })
        foreach (int reverse in new[] { 0, 1 })
        {
            string name = $"Direct{property}{mode}{reverse}";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            string slot = property == "DiffuseColor" ? "_MainTex" :
                property == "EmissiveColor" ? "_EmissionMap" : "_BumpMap";
            var image = reverse == 0 ? grid : upper;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var binding = mapped.Materials.Values.Single().Textures.Single();
            if (original.GetTexture(slot) != image || binding.FileName != image.name + ".png" ||
                binding.Property != property)
                throw new InvalidDataException($"Texture selection differs for {name}.");
            UnityScene.CaptureTexture(mapped, binding.Id, image);
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            if (!copy.GetTexture(slot) || copy.GetTextureScale(slot) != original.GetTextureScale(slot) ||
                copy.GetTextureOffset(slot) != original.GetTextureOffset(slot) || copy.color != original.color)
                throw new InvalidDataException($"Direct binding differs for {name}.");
            Debug.Log("DIRECT_OK " + name);
        }
        foreach (var prop in new[] { "SpecularColor", "SpecularFactor", "Shininess", "ShininessExponent",
            "ReflectionColor", "ReflectionFactor", "TransparentColor", "TransparencyFactor", "Opacity",
            "AmbientColor", "AmbientFactor", "DiffuseFactor", "EmissiveFactor", "DisplacementColor",
            "VectorDisplacementColor" })
        foreach (int mode in new[] { 1, 2 })
        {
            string name = $"TexSlot{mode}{prop}";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var material = mapped.Materials.Values.Single();
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            if (material.Textures.Count != 0 || material.IsTransparent != (prop == "TransparentColor") ||
                original.GetTexturePropertyNames().Any(slot => original.GetTexture(slot) || copy.GetTexture(slot)) ||
                original.IsKeywordEnabled("_ALPHAPREMULTIPLY_ON") != material.IsTransparent ||
                original.color != copy.color || copy.color.a != 1 || copy.renderQueue != original.renderQueue)
                throw new InvalidDataException($"Unexpected Standard texture or blending for {name}.");
            if (material.IsTransparent) TriangleFixture.CheckTransparent(name, original, copy);
            Debug.Log("TEX_SLOT_OK " + name);
        }
        foreach (string kind in new[] { "First", "Last", "Empty", "EmptyGlow", "EmptyDirect" })
        foreach (int mode in new[] { 1, 2 })
        {
            string name = $"MixedMap{kind}{mode}";
            var original = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/{name}.fbx")
                .GetComponentInChildren<MeshRenderer>().sharedMaterial;
            using var input = File.OpenRead(name + ".ulac");
            var mapped = ScenePackage.Read(input);
            var links = mapped.Materials.Values.Single().Textures;
            bool direct = kind is not ("Empty" or "EmptyGlow");
            if (original.mainTexture != (direct ? upper : null) || links.Count != (direct ? 1 : 0))
                throw new InvalidDataException($"Unexpected binding count or source image for {name}.");
            if (direct)
            {
                var binding = links.Single();
                if (binding.FileName != "Upper.png" || binding.Property != "DiffuseColor")
                    throw new InvalidDataException($"Expected direct file in {name}.");
                UnityScene.CaptureTexture(mapped, binding.Id, upper);
            }
            using var result = UnityScene.Export(mapped, null, original.shader);
            var copy = result.Roots.Single().GetComponentInChildren<MeshRenderer>().sharedMaterial;
            if ((bool)copy.mainTexture != direct || copy.mainTextureScale != original.mainTextureScale ||
                copy.mainTextureOffset != original.mainTextureOffset || copy.color != original.color ||
                copy.GetColor("_EmissionColor") != original.GetColor("_EmissionColor") ||
                copy.IsKeywordEnabled("_EMISSION") != original.IsKeywordEnabled("_EMISSION"))
                throw new InvalidDataException($"Mixed texture material differs for {name}.");
            Debug.Log("MIXED_MAP_OK " + name);
        }
        Debug.Log("TEXTURE_OK");
    }
}
