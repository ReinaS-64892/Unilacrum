// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using UnityEditor;
using UnityEngine;
using Unilacrum;

public static class LocalAvatarShader
{
    public static void Prepare()
    {
        var source = new SceneDocument();
        source.AddNode("shader", "AvatarDiffuse").AddSnapshot(Compile("AvatarDiffuse"));
        using var file = File.Open("AvatarShader.ulac", FileMode.CreateNew);
        ScenePackage.Write(file, source);
    }

    // Compile only the shaders authored for these checks, never a source material's shader.
    public static ObjectSnapshot Compile(string name)
    {
        if (name != "Beacon" && name != "AvatarDiffuse")
            throw new InvalidDataException("Unknown Local Test shader.");
        var shader = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/{name}.shader");
        if (!shader || shader.name != "Unilacrum/" + name || ShaderUtil.ShaderHasError(shader))
            throw new InvalidDataException($"Expected the sample's {name}.shader.");
        return LocalShaderCapture.Standalone(shader);
    }
}
