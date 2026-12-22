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
        Debug.Log("TEXTURE_OK");
    }
}
