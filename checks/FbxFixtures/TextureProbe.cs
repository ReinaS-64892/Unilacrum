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
        Debug.Log("TEXTURE_OK");
    }
}
