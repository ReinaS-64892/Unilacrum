// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using VRC.Core;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;
using AvatarBuilder = Unilacrum.VRChat.AvatarBuilder;
using AvatarOutput = Unilacrum.VRChat.AvatarOutput;

// Installed only by verify.sh in its disposable, self-authored project.
// Both bundle paths must come from this build. No external file argument,
// downloaded asset, account API or upload action is part of this comparison.
public sealed class CompareBuild : IVRCSDKPreprocessAvatarCallback
{
    [Serializable]
    sealed class Observation
    {
        public string stage;
        public long bytes;
        public bool crcChecked;
        public string bundleName, container, rootName;
        public string[] rootComponents, componentCounts, pipeline, descriptor, layers, network;
        [NonSerialized] public string[] hierarchy;
        [NonSerialized] public ScriptFields fields;
        public int scriptProperties;
        public int transforms, missing, renderers, vertices, blendShapes, materialSlots, materials,
            shaders, cookieTextures, clips, channels, audioFrames, cameras, renderTextures, lights, joints,
            externalRoots, externalTransforms, menuControls, expressionParameters;
        public bool human, valid, visemeMesh, cameraTarget, sharedParticleMesh;
    }

    [Serializable]
    sealed class Comparison
    {
        public string editor = Application.unityVersion;
        public string sdk = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(
            "Packages/com.vrchat.avatars/package.json").version;
        public Observation input, processed, sdkBundle, writerBundle;
        public string[] sdkOnlyHierarchy, writerOnlyHierarchy;
        public string[] sdkChangesAfterPreprocess, writerChangesAfterPreprocess, differentScriptProperties;
        public string[] pipelineOnOriginalAfterBuild;
    }

    static Comparison current;
    static string expected;
    public int callbackOrder => int.MaxValue - 1;

    public bool OnPreprocessAvatar(GameObject clone)
    {
        if (current == null) return true;
        if (current.processed != null || !AvatarBuilder.Matches(clone.GetComponent<PipelineManager>(), expected))
            throw new InvalidDataException("Unexpected avatar during fixture comparison.");
        current.processed = Observe(clone, "preprocess");
        return true;
    }

    // The installed SDK sees its current schema even when a serialized field
    // is absent on disk. This records runtime values, not the on-disk schema.
    static string[] Fields(Component component, params string[] fields)
    {
        using var source = new SerializedObject(component);
        return fields.Select(name =>
        {
            using var value = source.FindProperty(name);
            if (value == null) return name + "=<absent>";
            if (name == "blueprintId")
                return name + (value.stringValue == expected ? "=fixture" : value.stringValue.Length == 0 ? "=empty" : "=other");
            return name + "=" + (value.propertyType switch
            {
                SerializedPropertyType.Boolean => value.boolValue.ToString(),
                SerializedPropertyType.Enum or SerializedPropertyType.Integer => value.intValue.ToString(),
                SerializedPropertyType.String => value.stringValue,
                _ when value.isArray => value.arraySize.ToString(),
                _ => value.propertyType.ToString()
            });
        }).ToArray();
    }

    static string[] Network(VRCAvatarDescriptor descriptor)
    {
        using var source = new SerializedObject(descriptor);
        using var ids = source.FindProperty("networkIDs");
        return Enumerable.Range(0, ids.arraySize).Select(i =>
        {
            using var pair = ids.GetArrayElementAtIndex(i);
            using var owner = pair.FindPropertyRelative("gameObject");
            using var id = pair.FindPropertyRelative("ID");
            var obj = owner.objectReferenceValue as GameObject;
            string path = obj ? AnimationUtility.CalculateTransformPath(obj.transform, descriptor.transform) : "<missing>";
            return $"{path}={id.intValue}";
        }).ToArray();
    }

    static Observation Observe(GameObject root, string stage)
    {
        var transforms = root.GetComponentsInChildren<Transform>(true);
        var all = root.GetComponentsInChildren<Component>(true).Where(c => c).ToArray();
        var skin = all.OfType<SkinnedMeshRenderer>().Single();
        var avatar = root.GetComponent<Animator>().avatar;
        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        var materials = all.OfType<Renderer>().SelectMany(r => r.sharedMaterials).Where(m => m).ToArray();
        var clips = all.OfType<AudioSource>().Select(s => s.clip).Where(c => c).Distinct().ToArray();
        var cameras = all.OfType<Camera>().ToArray();
        var lights = all.OfType<Light>().ToArray();
        var external = all.OfType<ParentConstraint>().SelectMany(c =>
                Enumerable.Range(0, c.sourceCount).Select(i => c.GetSource(i).sourceTransform))
            .Where(t => t && !t.IsChildOf(root.transform)).Select(t => t.root).Distinct().ToArray();
        var particles = all.OfType<ParticleSystemRenderer>().SingleOrDefault(r => r.renderMode == ParticleSystemRenderMode.Mesh);
        var properties = new ScriptFields(root);
        return new Observation
        {
            stage = stage, rootName = root.name,
            fields = properties, scriptProperties = properties.Count,
            hierarchy = transforms.Select(t => AnimationUtility.CalculateTransformPath(t, root.transform) +
                " " + string.Join(",", t.GetComponents<Component>().Select(c => c ? c.GetType().FullName : "missing")))
                .ToArray(),
            transforms = transforms.Length, missing = transforms.Sum(t =>
                GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject)),
            rootComponents = root.GetComponents<Component>().Where(c => c).Select(c => c.GetType().Name).ToArray(),
            componentCounts = all.GroupBy(c => c.GetType().FullName).Select(g => g.Key + "=" + g.Count())
                .OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            pipeline = Fields(root.GetComponent<PipelineManager>(), "blueprintId", "assetBundleUnityVersion",
                "contentType", "fallbackStatus", "launchedFromSDKPipeline", "completedSDKPipeline"),
            descriptor = Fields(descriptor, "unityVersion", "sdkVersion", "networkIDs", "animationHashSet", "baseAnimationLayers",
                "specialAnimationLayers", "customExpressions", "customizeAnimationLayers", "enableEyeLook",
                "autoFootsteps", "autoLocomotion", "enableFaceTracking"),
            network = Network(descriptor),
            human = avatar && avatar.isHuman, valid = avatar && avatar.isValid,
            layers = descriptor.baseAnimationLayers.Concat(descriptor.specialAnimationLayers)
                .Select(l => $"{l.type} default={l.isDefault} controller={(bool)l.animatorController} mask={(bool)l.mask}").ToArray(),
            menuControls = descriptor.expressionsMenu ? descriptor.expressionsMenu.controls.Count : 0,
            expressionParameters = descriptor.expressionParameters ? descriptor.expressionParameters.parameters.Length : 0,
            renderers = all.OfType<Renderer>().Count(), visemeMesh = descriptor.VisemeSkinnedMesh == skin,
            vertices = skin.sharedMesh.vertexCount, blendShapes = skin.sharedMesh.blendShapeCount,
            sharedParticleMesh = particles && particles.mesh == skin.sharedMesh,
            externalRoots = external.Length,
            externalTransforms = external.Sum(t => t.GetComponentsInChildren<Transform>(true).Length),
            materialSlots = materials.Length, materials = materials.Distinct().Count(),
            shaders = materials.Select(m => m.shader).Where(s => s).Distinct().Count(),
            cookieTextures = lights.Select(l => l.cookie).Where(t => t is Texture2D).Distinct().Count(),
            clips = clips.Length, channels = clips.Sum(c => c.channels), audioFrames = clips.Sum(c => c.samples),
            cameras = cameras.Length, renderTextures = cameras.Select(c => c.targetTexture).Where(t => t).Distinct().Count(),
            cameraTarget = cameras.Any(c => c.targetTexture), lights = lights.Length, joints = all.OfType<Joint>().Count()
        };
    }

    static async Task<Observation> CheckLoad(string path, string stage, bool checkContents = false)
    {
        int error = 0;
        void OnLog(string message, string stack, LogType type)
        {
            if (type is LogType.Error or LogType.Assert or LogType.Exception)
                Interlocked.Exchange(ref error, 1);
        }
        Observation result;
        Application.logMessageReceivedThreaded += OnLog;
        try
        {
            bool checkCrc = BuildPipeline.GetCRCForAssetBundle(path, out uint crc) && crc != 0;
            var bundle = AssetBundle.LoadFromFile(path, checkCrc ? crc : 0);
            if (!bundle) throw new InvalidDataException("Could not load " + stage);
            try
            {
                string asset = bundle.GetAllAssetNames().Single();
                var root = bundle.LoadAsset<GameObject>(asset);
                if (!root || bundle.isStreamedSceneAssetBundle ||
                    !Regex.IsMatch(root.name, @"\Aprefab-id-v1_" + Regex.Escape(expected) + @"_[0-9]{10}\z") ||
                    asset != "assets/" + root.name + ".prefab" || bundle.name != root.name + ".prefab.unity3d" ||
                    !AvatarBuilder.Matches(root.GetComponent<PipelineManager>(), expected) ||
                    root.GetComponentInChildren<VRC.SDK3.VRCTestMarker>(true))
                    throw new InvalidDataException("Unexpected " + stage + " avatar container or blueprint.");
                result = Observe(root, stage);
                if (checkContents) await VerifyHumanoid.VerifyContents(root);
                result.bytes = new FileInfo(path).Length;
                result.crcChecked = checkCrc;
                result.bundleName = bundle.name;
                result.container = asset;
            }
            finally { await bundle.UnloadAsync(true); }
        }
        finally { Application.logMessageReceivedThreaded -= OnLog; }
        if (Volatile.Read(ref error) != 0)
            throw new InvalidDataException("Unity reported an error while checking " + stage);
        return result;
    }

    // Only the self-authored fixtures. Compare both the original bytes and
    // Unity's uncompressed output. The full fixture still differs before
    // compression, so report that separately from codec differences.
    internal static async Task CheckBundleBytes(string sdk, string writer, bool requireSameData = true)
    {
        async Task<byte[]> Convert(string source, string name)
        {
            string destination = Path.Combine(Path.GetDirectoryName(writer), name);
            if (File.Exists(destination)) throw new IOException("Unexpected comparison output.");
            try
            {
                var operation = AssetBundle.RecompressAssetBundleAsync(source, destination,
                    BuildCompression.UncompressedRuntime);
                await operation;
                if (!operation.success) throw new InvalidDataException("Cannot decompress avatar fixture.");
                return File.ReadAllBytes(destination);
            }
            finally { File.Delete(destination); }
        }
        byte[] reference = await Convert(sdk, "sdk-uncompressed");
        byte[] actual = await Convert(writer, "writer-uncompressed");
        if (reference.Length == 0 || actual.Length == 0)
            throw new InvalidDataException("Empty uncompressed avatar bundle.");
        bool sameData = reference.SequenceEqual(actual);
        if (sameData) Debug.Log($"ULAC_UNCOMPRESSED_IDENTICAL bytes={reference.Length}");
        else Debug.Log($"ULAC_UNCOMPRESSED_DIFFERENT sdk={reference.Length} writer={actual.Length}");
        byte[] compressed = File.ReadAllBytes(sdk);
        byte[] generated = File.ReadAllBytes(writer);
        bool same = compressed.SequenceEqual(generated);
        Debug.Log($"ULAC_COMPRESSED_COMPARE identical={same} sdk={compressed.Length} writer={generated.Length}");
        if (requireSameData && !sameData)
            throw new InvalidDataException("Uncompressed avatar bundles differ.");
        if (sameData && !same && Environment.GetEnvironmentVariable("ULAC_REQUIRE_COMPRESSED_MATCH") == "1")
            throw new InvalidDataException("Compressed avatar bundles differ. Check the 7-Zip installation and ULAC_7ZIP.");
    }

    internal static async Task CheckRebuild(string writer, string rebuilt, string id, AvatarOutput output)
    {
        expected = id;
        try
        {
            var before = await CheckLoad(writer, "writer", true);
            var after = await CheckLoad(rebuilt, "rebuilt", true);
            void Check(bool same, string field)
            {
                if (!same) throw new InvalidDataException("Unexpected Unity rebuild result for " + field);
            }
            Check(!File.ReadAllBytes(writer).SequenceEqual(File.ReadAllBytes(rebuilt)), "file contents");
            Check(before.container == after.container && before.bundleName == after.bundleName, "container");
            Check(before.hierarchy.SequenceEqual(after.hierarchy), "hierarchy");
            Check(before.fields.Differences(after.fields).Length == 0, "script fields");
            Check(before.audioFrames == after.audioFrames && before.externalTransforms == after.externalTransforms,
                "audio or constraints");
            Check(after.sharedParticleMesh && after.cameraTarget && after.visemeMesh && after.human && after.valid,
                "mesh sharing, render target or rig");
            Debug.Log($"ULAC_REBUILD_OK {output} scripts={after.scriptProperties} vertices={after.vertices} audioFrames={after.audioFrames}");
        }
        finally { expected = null; }
    }

    internal static async Task Run(string sample, string id)
    {
        if (!Application.isBatchMode || sample is not ("basic" or "full"))
            throw new InvalidOperationException("Run with verify.sh --compare.");
        string path = sample == "basic" ? "Assets/HumanoidBasic.unity" : "Assets/Humanoid.unity";
        var scene = EditorSceneManager.OpenScene(path);
        var root = scene.GetRootGameObjects().Single(o => o.GetComponent<VRCAvatarDescriptor>());
        if (root.name != "Sample" || root.GetComponentInChildren<SkinnedMeshRenderer>(true).sharedMesh.name != "HumanoidTriangle")
            throw new InvalidOperationException("Expected the generated HumanoidSample.");
        Selection.activeGameObject = root;
        EditorWindow.GetWindow<VRCSdkControlPanel>();
        if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
            throw new InvalidOperationException("Missing SDK builder.");
        expected = id;
        root.GetComponent<PipelineManager>().blueprintId = id;
        var comparison = new Comparison { input = Observe(root, "input") };
        current = comparison;
        string built = null;
        int successes = 0;
        void Success(object sender, string output)
        {
            successes++;
            built = output;
        }
        builder.OnSdkBuildSuccess += Success;
        try
        {
            await AvatarBuilder.BuildAndVerify(root, id, Debug.Log, async file =>
            {
                if (comparison.processed == null || successes != 1 || !File.Exists(built) ||
                    Path.GetFullPath(built) == Path.GetFullPath(file.BundlePath))
                    throw new InvalidDataException("Missing distinct build results.");
                file.Check(id);
                comparison.pipelineOnOriginalAfterBuild = Fields(root.GetComponent<PipelineManager>(),
                    "assetBundleUnityVersion", "fallbackStatus");
                File.Copy(Path.Combine(Path.GetDirectoryName(file.BundlePath), "capture.ulac"), sample + ".ulac");
                comparison.sdkBundle = await CheckLoad(built, "sdk");
                comparison.writerBundle = await CheckLoad(file.BundlePath, "writer");
                await CheckBundleBytes(built, file.BundlePath, requireSameData: sample == "basic");
            }, default);
        }
        finally
        {
            builder.OnSdkBuildSuccess -= Success;
            current = null;
            expected = null;
        }
        var sdk = comparison.sdkBundle;
        var writer = comparison.writerBundle;
        if (sdk.rootName != writer.rootName || sdk.container != writer.container || sdk.bundleName != writer.bundleName)
            throw new InvalidDataException("The SDK and Writer used different prefab or bundle names.");
        comparison.sdkOnlyHierarchy = sdk.hierarchy.Except(writer.hierarchy).ToArray();
        comparison.writerOnlyHierarchy = writer.hierarchy.Except(sdk.hierarchy).ToArray();
        comparison.sdkChangesAfterPreprocess = comparison.processed.fields.Differences(sdk.fields);
        comparison.writerChangesAfterPreprocess = comparison.processed.fields.Differences(writer.fields);
        comparison.differentScriptProperties = sdk.fields.Differences(writer.fields);
        File.WriteAllText(sample + ".json", JsonUtility.ToJson(comparison, true));
        if (!sdk.componentCounts.SequenceEqual(writer.componentCounts) ||
            comparison.sdkOnlyHierarchy.Length != 0 || comparison.writerOnlyHierarchy.Length != 0)
            throw new InvalidDataException($"Component hierarchy differs. See {sample}.json.");
        if (comparison.differentScriptProperties.Length != 0)
            throw new InvalidDataException($"Serialized script fields differ. See {sample}.json.");
        if (sdk.sharedParticleMesh != writer.sharedParticleMesh || sample == "full" && !writer.sharedParticleMesh)
            throw new InvalidDataException($"Particle mesh sharing differs. See {sample}.json.");
        if (sdk.externalRoots != writer.externalRoots || sdk.externalTransforms != writer.externalTransforms)
            throw new InvalidDataException($"External constraint hierarchy differs. See {sample}.json.");
        foreach (var item in new[] { sdk, writer })
            if (!item.human || !item.valid || item.missing != 0 || !item.visemeMesh || item.cameraTarget != comparison.input.cameraTarget)
                throw new InvalidDataException($"Invalid {item.stage} avatar. See {sample}.json.");
        Debug.Log("ULAC_AVATAR_COMPARE_OK " + sample);
    }
}
