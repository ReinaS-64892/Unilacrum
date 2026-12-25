using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;
using Unilacrum.Editor;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3A.Editor;
using VRC.SDKBase.Editor.BuildPipeline;
using N = System.Numerics;

// Install in Assets/Editor of a disposable project only.
public sealed class CaptureAvatar : IVRCSDKPreprocessAvatarCallback
{
    public int callbackOrder => int.MaxValue;
    static bool capturing;
    static SceneDocument captured;
    static AvatarAudioCapture audio;

    // Limit embedded RGBA32 storage while preserving the UV transform.
    static void ReadTexture(SceneDocument doc, string id, Texture2D source)
    {
        if (source.isReadable && source.format == TextureFormat.RGBA32 &&
            source.width <= 1024 && source.height <= 1024)
        {
            UnityScene.CaptureTexture(doc, id, source);
            return;
        }
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            throw new InvalidOperationException("Capturing this texture requires a graphics device.");
        float scale = Mathf.Min(1, 1024f / Mathf.Max(source.width, source.height));
        int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
        int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
        var previous = RenderTexture.active;
        bool srgb = GL.sRGBWrite;
        bool linear = !source.isDataSRGB;
        var temp = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
            linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
        var pixels = new Texture2D(width, height, TextureFormat.RGBA32, source.mipmapCount > 1, linear);
        try
        {
            GL.sRGBWrite = !linear && QualitySettings.activeColorSpace == ColorSpace.Linear;
            Graphics.Blit(source, temp);
            RenderTexture.active = temp;
            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            pixels.Apply();
            pixels.name = id;
            pixels.wrapModeU = source.wrapModeU;
            pixels.wrapModeV = source.wrapModeV;
            pixels.filterMode = source.filterMode;
            pixels.anisoLevel = source.anisoLevel;
            pixels.mipMapBias = source.mipMapBias;
            UnityScene.CaptureTexture(doc, id, pixels);
        }
        finally
        {
            GL.sRGBWrite = srgb;
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(temp);
            UnityEngine.Object.DestroyImmediate(pixels);
        }
    }

    const string PendingBuild = "Unilacrum.LocalTest.PendingBuild";

    public static void Run()
    {
        SessionState.SetBool(PendingBuild, true);
        Resume();
    }

    // A newly imported SDK project can switch API compatibility levels during
    // startup. Keep the request through that assembly reload, but never replay
    // a build that already started.
    [InitializeOnLoadMethod]
    static void Resume()
    {
        if (!SessionState.GetBool(PendingBuild, false)) return;
        EditorApplication.update -= StartWhenReady;
        EditorApplication.update += StartWhenReady;
    }

    static void StartWhenReady()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        EditorApplication.update -= StartWhenReady;
        SessionState.EraseBool(PendingBuild);
        Build();
    }

    static async void Build()
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                File.Exists("pending.ulac") || File.Exists("built.ulac"))
                throw new InvalidOperationException("Expected a fresh Win64 build directory.");
            Debug.Log("ULAC_BUILD_START");
            string prefab = Environment.GetEnvironmentVariable("ULAC_PREFAB");
            string source = Environment.GetEnvironmentVariable("ULAC_SCENE");
            if (string.IsNullOrEmpty(prefab) == string.IsNullOrEmpty(source))
                throw new InvalidOperationException("Specify exactly one of ULAC_SCENE and ULAC_PREFAB.");
            var scene = string.IsNullOrEmpty(prefab) ? EditorSceneManager.OpenScene(source) :
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (!string.IsNullOrEmpty(prefab))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(prefab);
                if (!asset || !prefab.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Expected a prefab asset.");
                PrefabUtility.InstantiatePrefab(asset, scene);
            }
            var root = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<VRCAvatarDescriptor>())
                .Single().gameObject;
            // An absent build-time component can disappear during preprocessing
            // along with all the animation clips it would have generated.
            int missing = root.GetComponentsInChildren<Transform>(true)
                .Sum(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));
            if (missing != 0)
                Debug.LogWarning($"ULAC_MISSING_SCRIPTS count={missing}. Check the avatar's packages before comparing generated layers.");
            EditorWindow.GetWindow<VRCSdkControlPanel>();
            if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
                throw new InvalidOperationException("No avatar builder.");
            capturing = true;
            await builder.BuildAndTest(root);
            if (captured == null) throw new InvalidDataException("Build callback missing.");
            await audio.Save(captured.Roots.Single());
            using (var file = File.Open("pending.ulac", FileMode.CreateNew))
                ScenePackage.Write(file, captured, ScenePackage.AvatarSceneLimit);
            File.Move("pending.ulac", "built.ulac");
            Debug.Log("ULAC_CAPTURE_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
        finally { capturing = false; captured = null; audio = null; }
    }

    public bool OnPreprocessAvatar(GameObject root)
    {
        if (!capturing) return true;
        try
        {
            var transforms = root.GetComponentsInChildren<Transform>(true);
            var avatar = root.GetComponent<VRCAvatarDescriptor>();
            var manager = root.GetComponent<VRC.Core.PipelineManager>();
            var animator = root.GetComponent<Animator>();
            if (!avatar || !manager) throw new InvalidDataException("Missing SDK components on the avatar root.");
            if (!animator || !animator.avatar || !animator.avatar.isValid)
                throw new InvalidDataException("Missing or invalid built Avatar.");
            Debug.Log($"ULAC_RIG valid={animator.avatar.isValid} human={animator.avatar.isHuman}");
            var map = transforms.Select((t, i) => (t, id: "n" + i)).ToDictionary(x => x.t, x => x.id);
            var objects = map.ToDictionary(k => k.Value, k => k.Key.gameObject);
            var doc = UnityScene.Import(new[] { root }, LossPolicy.AllowLoss, objects).Document;
            var owner = doc.Roots.Single();
            owner.Name = "LocalAvatar";
            SerializedObjectCapture.CaptureAvatar(owner, animator);
            // Compile the sample separately for D3D11 even if the SDK runs on a Vulkan host.
            var shaders = LocalShaderCapture.Create(owner);
            if (shaders == null && File.Exists("AvatarShader.ulac"))
            {
                using var source = File.OpenRead("AvatarShader.ulac");
                owner.AddSnapshot(ScenePackage.Read(source).Roots.Single().Snapshots["Unilacrum/AvatarDiffuse"]);
            }
            owner.AddSnapshot(SerializedObjectCapture.Capture(avatar, "AvatarDescriptor",
                n => n is "ViewPosition" or "lipSync" or "VisemeSkinnedMesh" or "VisemeBlendShapes"
                    or "MouthOpenBlendShapeName" or "lipSyncJawBone" or "lipSyncJawClosed" or "lipSyncJawOpen"
                    or "autoFootsteps" or "autoLocomotion" or "networkIDs" ||
                    n.StartsWith("collider_", StringComparison.Ordinal),
                obj => obj is GameObject go ? map[go.transform] :
                    obj is Component c && map.TryGetValue(c.transform, out var key) ? key : null));
            // Include the component identity but never copy a publishable blueprint ID.
            owner.AddSnapshot(SerializedObjectCapture.Capture(manager, "PipelineManager", _ => false));
            var meshes = new Dictionary<Mesh, string>();
            var materials = new Dictionary<Material, string>();
            var images = new Dictionary<Texture, string>();
            string MeshId(Mesh mesh)
            {
                if (meshes.TryGetValue(mesh, out string id)) return id;
                id = "mesh" + meshes.Count;
                UnityScene.CaptureMesh(doc, id, mesh);
                meshes.Add(mesh, id);
                return id;
            }
            string ImageId(Texture2D image)
            {
                if (images.TryGetValue(image, out string key)) return key;
                key = "image" + images.Count;
                ReadTexture(doc, key, image);
                images.Add(image, key);
                return key;
            }
            string TargetId(RenderTexture target)
            {
                if (images.TryGetValue(target, out string key)) return key;
                if (target.GetType() != typeof(RenderTexture) || target.dimension != UnityEngine.Rendering.TextureDimension.Tex2D)
                    throw new NotSupportedException("Expected a 2D camera render target.");
                key = "AvatarRenderTexture." + images.Count;
                // The player allocates a fresh surface. No framebuffer readback.
                owner.AddSnapshot(SerializedObjectCapture.Capture(target, key, name =>
                    name is not ("m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
                        "m_PrefabAsset" or "m_ImageContentsHash")));
                images.Add(target, key);
                Debug.Log($"ULAC_RENDER_TARGET {target.width}x{target.height} samples={target.antiAliasing}");
                return key;
            }
            string MaterialId(Material m, bool particle = false)
            {
                if (m && materials.TryGetValue(m, out string existing)) return existing;
                string id = "mat" + doc.Materials.Count;
                var c = m && m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
                var bindings = new List<SceneTextureBinding>();
                void Bind(string property, Texture2D image)
                {
                    string key = ImageId(image);
                    var s = m.GetTextureScale(property);
                    var o = m.GetTextureOffset(property);
                    bindings.Add(new SceneTextureBinding(key, shaders == null ? "DiffuseColor" : property, "", "UV0",
                        N.Matrix3x2.Identity, new N.Vector4(s.x, s.y, o.x, o.y), embedded: true));
                }
                if (shaders != null && m) shaders.Capture(m, id, Bind, TargetId, particle);
                else if (m && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") is Texture2D image)
                    Bind("_MainTex", image);
                doc.AddHdrMaterial(id, new N.Vector3(Mathf.Max(0, c.r), Mathf.Max(0, c.g), Mathf.Max(0, c.b)),
                    bindings, Mathf.Clamp01(c.a));
                if (m) materials.Add(m, id);
                return id;
            }
            int count = 0;
            foreach (var n in doc.Nodes)
            {
                var t = objects[n.Id].transform;
                if (!t.TryGetComponent<Renderer>(out var r) || r is ParticleSystemRenderer) continue;
                var skin = r as SkinnedMeshRenderer;
                var mesh = skin ? skin.sharedMesh :
                    t.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (!mesh || mesh.vertexCount == 0) continue;
                Debug.Log($"ULAC_MESH id={n.Id} vertices={mesh.vertexCount} shapes={mesh.blendShapeCount} slots={mesh.subMeshCount}");
                n.MeshId = MeshId(mesh);
                n.RendererEnabled = r.enabled;
                var materialsForRenderer = r.sharedMaterials.Select(m => MaterialId(m)).ToArray();
                int slots = doc.Meshes[n.MeshId].SubMeshIndexCounts.Count;
                if (materialsForRenderer.Length == slots)
                    n.SetMaterials(materialsForRenderer);
                else
                {
                    Debug.Log($"ULAC_SLOTS id={n.Id} submeshes={slots} materials={materialsForRenderer.Length}");
                    n.AddSnapshot(SerializedObjectCapture.Capture(r, "Renderer.materials",
                        name => name == "m_Materials", obj => materials[(Material)obj]));
                    string fallback = materialsForRenderer.LastOrDefault() ?? MaterialId(null);
                    n.SetMaterials(Enumerable.Range(0, slots).Select(i =>
                        i < materialsForRenderer.Length ? materialsForRenderer[i] : fallback));
                }
                if (skin) UnityScene.CaptureDeformation(n, skin, b => map[b]);
                count++;
            }
            var controllerId = AvatarPlaybackCapture.Capture(owner, animator, avatar, ImageId, m => MaterialId(m));
            audio = new AvatarAudioCapture();
            AvatarDynamicsCapture.Capture(doc, root, map, m => MaterialId(m, true), MeshId, ImageId, audio.Key,
                controllerId, TargetId);
            Debug.Log($"ULAC_CAPTURE nodes={map.Count} renderers={count} materials={materials.Count}");
            if (count == 0) throw new InvalidDataException("No geometry.");
            captured = doc;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return false;
        }
    }
}
