// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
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
        var root = scene.Roots.Single();
        SerializedObjectCapture.CaptureAvatar(root, instance.Roots.Single().GetComponent<Animator>());
        root.AddSnapshot(LocalAvatarShader.Compile("Beacon"));
        using var output = File.Open("BeaconRig.ulac", FileMode.CreateNew);
        ScenePackage.Write(output, scene);
    }
}
