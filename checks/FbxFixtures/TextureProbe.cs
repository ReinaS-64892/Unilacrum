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
        Debug.Log("TEXTURE_OK");
    }
}
