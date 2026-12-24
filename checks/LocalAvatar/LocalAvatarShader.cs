using System.IO;
using UnityEditor;
using UnityEditor.Rendering;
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
        var pass = ShaderUtil.GetShaderData(shader).GetSubshader(0).GetPass(0);
        SnapshotField CompileStage(ShaderType stage)
        {
            var result = pass.CompileVariant(stage, System.Array.Empty<string>(),
                ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
            if (!result.Success || result.ShaderData.Length == 0)
                throw new InvalidDataException($"Cannot compile {name} {stage}.");
            return SnapshotField.Scalar(stage.ToString(), "D3D11", result.ShaderData);
        }
        return new ObjectSnapshot(shader.name, "Shader",
            new[] { CompileStage(ShaderType.Vertex), CompileStage(ShaderType.Fragment) });
    }
}
