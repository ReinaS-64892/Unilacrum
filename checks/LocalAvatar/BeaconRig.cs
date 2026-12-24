using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using Unilacrum;
using Unilacrum.Editor;
using Unilacrum.Unity;

public static class BeaconRig
{
    public static void Capture()
    {
        BeaconSample.Write("UnilacrumBeacon.ulac");
        using var input = File.OpenRead("UnilacrumBeacon.ulac");
        var scene = ScenePackage.Read(input);
        using var instance = UnityScene.Export(scene);
        var rig = instance.Roots.Single().GetComponent<Animator>().avatar;
        if (!rig || !rig.isValid || rig.isHuman) throw new InvalidDataException("Invalid Generic rig.");
        scene.Roots.Single().AddSnapshot(SerializedObjectCapture.Capture(rig, "Animator.avatar",
            n => n is "m_Name" or "m_AvatarSize" or "m_Avatar" or "m_TOS" or "m_HumanDescription"));
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Beacon.shader");
        if (!shader || shader.name != "Unilacrum/Beacon")
            throw new InvalidDataException("Expected the sample's Beacon.shader.");
        var pass = ShaderUtil.GetShaderData(shader).GetSubshader(0).GetPass(0);
        SnapshotField Compile(ShaderType stage)
        {
            var result = pass.CompileVariant(stage, System.Array.Empty<string>(),
                ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
            if (!result.Success || result.ShaderData.Length == 0)
                throw new InvalidDataException("Cannot compile Beacon " + stage);
            return SnapshotField.Scalar(stage.ToString(), "D3D11", result.ShaderData);
        }
        scene.Roots.Single().AddSnapshot(new ObjectSnapshot("Unilacrum/Beacon", "Shader",
            new[] { Compile(ShaderType.Vertex), Compile(ShaderType.Fragment) }));
        using var output = File.Open("BeaconRig.ulac", FileMode.CreateNew);
        ScenePackage.Write(output, scene);
    }
}
