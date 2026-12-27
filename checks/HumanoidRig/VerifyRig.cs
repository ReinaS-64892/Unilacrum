// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Unity;
using UnityEngine;

public static class VerifyRig
{
    public static void Run()
    {
        foreach (string fixture in new[] { "straight", "rolled", "compact", "minimal", "scaled", "tailored" })
        {
            var bundle = AssetBundle.LoadFromFile(fixture + ".bundle");
            if (!bundle) throw new InvalidDataException("Cannot open test output.");
            try { Compare(bundle, fixture); }
            finally { bundle.Unload(true); }
        }
        Debug.Log("HUMANOID_RIG_OK");
    }

    static void Compare(AssetBundle bundle, string fixture)
    {
        using var file = File.OpenRead(fixture + ".ulac");
        var scene = ScenePackage.Read(file);
        using var reference = UnityScene.Export(scene);
        using var instance = UnityScene.Export(scene);
        var expected = reference.Roots.Single().GetComponent<Animator>();
        var actual = instance.Roots.Single().GetComponent<Animator>();
        var prefab = bundle.LoadAsset<GameObject>(bundle.GetAllAssetNames().Single());
        if (fixture == "straight" && File.Exists("AvatarShader.ulac"))
        {
            var renderer = prefab.GetComponentInChildren<SkinnedMeshRenderer>();
            var material = renderer.sharedMaterial;
            if (!renderer.sharedMesh || renderer.sharedMesh.vertexCount != 3 || !renderer.rootBone ||
                !material || !material.shader || material.shader.name != "Unilacrum/AvatarDiffuse" ||
                !material.GetTexture("_MainTex") || material.GetTexture("_MainTex").width != 2 ||
                material.GetTextureScale("_MainTex") != new Vector2(.5f, 1) ||
                material.GetTextureOffset("_MainTex") != new Vector2(.25f, 0) ||
                material.GetColor("_Color") != new Color(.25f, 1, .5f, 1))
                throw new InvalidDataException("Unexpected skinned mesh or D3D11 material bindings.");
            Debug.Log("DIFFUSE_MATERIAL_OK");
        }
        actual.avatar = prefab.GetComponent<Animator>().avatar;
        if (!actual.avatar || !actual.avatar.isHuman || !actual.avatar.isValid ||
            !expected.avatar || !expected.avatar.isHuman || !expected.avatar.isValid || expected.avatar == actual.avatar)
            throw new InvalidDataException("Expected two independent valid humanoids.");
        actual.Rebind();
        using var original = new HumanPoseHandler(expected.avatar, expected.transform);
        using var generated = new HumanPoseHandler(actual.avatar, actual.transform);
        var left = expected.GetComponentsInChildren<Transform>();
        var right = actual.GetComponentsInChildren<Transform>();
        if (left.Length != right.Length || left.Length < 16) throw new InvalidDataException("Incomplete hierarchy.");
        var neutral = new Vector3[left.Length];
        int count = HumanTrait.MuscleCount;
        var pose = new HumanPose { bodyPosition = Vector3.up, bodyRotation = Quaternion.identity, muscles = new float[count] };
        float maxPosition = 0, maxAngle = 0, motion = 0;
        string worst = "";
        // A neutral pose, each muscle in isolation in both directions and a combined pose.
        for (int sample = 0; sample <= count * 2 + 1; sample++)
        {
            if (sample == count * 2 + 1)
            {
                pose.bodyPosition = new Vector3(.075f, .93f, -.16f);
                pose.bodyRotation = Quaternion.Euler(-10, 24, 7);
            }
            for (int j = 0; j < count; j++)
                pose.muscles[j] = sample == count * 2 + 1 ? .45f * Mathf.Sin(j * .6f) :
                    sample == 2 * j + 1 ? .8f : sample == 2 * j + 2 ? -.8f : 0;
            original.SetHumanPose(ref pose);
            generated.SetHumanPose(ref pose);
            for (int i = 1; i < left.Length; i++)
            {
                float distance = Vector3.Distance(left[i].position, right[i].position);
                var delta = Quaternion.Inverse(left[i].rotation) * right[i].rotation;
                float angle = 2 * Mathf.Rad2Deg * Mathf.Atan2(new Vector3(delta.x, delta.y, delta.z).magnitude,
                    Mathf.Abs(delta.w));
                if (sample == 0) neutral[i] = right[i].position;
                else if (sample <= count * 2) motion = Mathf.Max(motion, Vector3.Distance(neutral[i], right[i].position));
                if (!float.IsFinite(distance) || !float.IsFinite(angle)) throw new InvalidDataException("Invalid motion.");
                if (distance > maxPosition || angle > maxAngle) worst = $"{sample}/{left[i].name}";
                maxPosition = Mathf.Max(maxPosition, distance);
                maxAngle = Mathf.Max(maxAngle, angle);
            }
        }
        Debug.Log($"RIG_MOTION {fixture} muscles={count} motion={motion:G6} positions={maxPosition:G6} angle={maxAngle:G6} worst={worst}");
        if (!(motion > .1f) || maxPosition > .0001f || maxAngle > .1f)
            throw new InvalidDataException("Humanoid pose differs from AvatarBuilder.");
    }
}
