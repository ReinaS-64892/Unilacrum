using System;
using System.IO;
using System.Linq;
using Unilacrum;
using Unilacrum.Unity;
using UnityEditor;
using UnityEngine;

public static class AnimatedProbe
{
    private const string SourcePath = "Assets/Animated.fbx";
    private const float TransformTolerance = 0.0001f;
    private const float RotationTolerance = 0.05f;
    private const float WeightTolerance = 0.001f;

    public static void Verify()
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(SourcePath);
        if (!source) throw new InvalidDataException($"Could not load {SourcePath}.");
        var clip = AssetDatabase.LoadAllAssetsAtPath(SourcePath).OfType<AnimationClip>()
            .Single(asset => !asset.name.StartsWith("__preview__", StringComparison.Ordinal));
        if (clip.name != "Motion") throw new InvalidDataException($"Expected Motion, got '{clip.name}'.");
        Check(clip.length, 1, TransformTolerance, "source clip duration");
        Check(clip.frameRate, 30, TransformTolerance, "source clip frame rate");

        using var stream = File.OpenRead("Animated.ulac");
        using var result = UnityScene.Export(ScenePackage.Read(stream));
        var motion = result.Animations.Single();
        if (motion.Name != clip.name) throw new InvalidDataException($"Expected {clip.name}, got '{motion.Name}'.");
        Check(motion.StartTime, 0, TransformTolerance, "clip start time");
        Check(motion.Duration, clip.length, TransformTolerance, "clip duration");
        Check(motion.FrameRate, clip.frameRate, TransformTolerance, "clip frame rate");
        if (motion.SampleCount != 31 || motion.Transforms.Count == 0 || motion.BlendShapes.Count != 1)
            throw new InvalidDataException("Expected 31 samples, transform tracks, and one blend shape track.");

        var clone = UnityEngine.Object.Instantiate(source);
        try
        {
            var (sourceArm, sourceSkin, sourceShape) = FindTargets(clone);
            var (actualArm, actualSkin, actualShape) = FindTargets(result.Roots.Single());
            clip.SampleAnimation(clone, 0);
            Vector3 startPosition = sourceArm.localPosition;
            Quaternion startRotation = sourceArm.localRotation;
            Vector3 startScale = sourceArm.localScale;
            foreach (float time in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                clip.SampleAnimation(clone, time);
                result.SampleAnimation(motion, time);
                string sample = $"at {time} s";
                float sourceWeight = sourceSkin.GetBlendShapeWeight(sourceShape);
                Check(Mathf.Abs(sourceArm.localPosition.x - startPosition.x), time, TransformTolerance, $"source Arm X travel {sample}");
                Check(Quaternion.Angle(startRotation, sourceArm.localRotation), 30 * time, RotationTolerance, $"source Arm rotation {sample}");
                Check(sourceArm.localScale.y - startScale.y, time, TransformTolerance, $"source Arm Y scale change {sample}");
                Check(sourceWeight, 100 * time, WeightTolerance, $"source Raise weight {sample}");
                Check(Vector3.Distance(sourceArm.localPosition, actualArm.localPosition), 0, TransformTolerance, $"Arm position {sample}");
                Check(Quaternion.Angle(sourceArm.localRotation, actualArm.localRotation), 0, RotationTolerance, $"Arm rotation {sample}");
                Check(Vector3.Distance(sourceArm.localScale, actualArm.localScale), 0, TransformTolerance, $"Arm scale {sample}");
                Check(actualSkin.GetBlendShapeWeight(actualShape), sourceWeight, WeightTolerance, $"Raise weight {sample}");
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(clone);
        }
        NumericChecks.Report("animation");
        Debug.Log("ANIMATION_OK");
    }

    private static (Transform Arm, SkinnedMeshRenderer Skin, int Shape) FindTargets(GameObject root)
    {
        var arm = root.GetComponentsInChildren<Transform>(true).Single(node => node.name == "Arm");
        var skin = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Single();
        if (!skin.sharedMesh) throw new InvalidDataException("Missing animated mesh.");
        int shape = skin.sharedMesh.GetBlendShapeIndex("Raise");
        if (shape < 0) throw new InvalidDataException("Missing Raise blend shape.");
        return (arm, skin, shape);
    }

    private static void Check(double actual, double expected, float tolerance, string field)
    {
        if (NumericChecks.Differs(Math.Abs(actual - expected), tolerance))
            throw new InvalidDataException($"Mismatched {field}: expected {expected}, got {actual}.");
    }
}
