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

    // Limit embedded RGBA32 storage while preserving the UV transform.
    static void ReadDiffuse(SceneDocument doc, string id, Texture source)
    {
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            throw new InvalidOperationException("Capturing a diffuse texture requires a graphics device.");
        float scale = Mathf.Min(1, 1024f / Mathf.Max(source.width, source.height));
        int width = Mathf.Max(1, Mathf.RoundToInt(source.width * scale));
        int height = Mathf.Max(1, Mathf.RoundToInt(source.height * scale));
        var previous = RenderTexture.active;
        bool srgb = GL.sRGBWrite;
        var temp = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var pixels = new Texture2D(width, height, TextureFormat.RGBA32, true, false);
        try
        {
            GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Graphics.Blit(source, temp);
            RenderTexture.active = temp;
            pixels.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            pixels.Apply();
            pixels.name = id;
            pixels.wrapModeU = source.wrapModeU;
            pixels.wrapModeV = source.wrapModeV;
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

    public static void Run() => EditorApplication.delayCall += Build;

    static async void Build()
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64 ||
                File.Exists("pending.ulac") || File.Exists("built.ulac"))
                throw new InvalidOperationException("Expected a fresh Win64 build directory.");
            var scene = EditorSceneManager.OpenScene(Environment.GetEnvironmentVariable("ULAC_SCENE"));
            var root = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<VRCAvatarDescriptor>())
                .Single().gameObject;
            EditorWindow.GetWindow<VRCSdkControlPanel>();
            if (!VRCSdkControlPanel.TryGetBuilder<IVRCSdkAvatarBuilderApi>(out var builder))
                throw new InvalidOperationException("No avatar builder.");
            capturing = true;
            await builder.BuildAndTest(root);
            if (!File.Exists("pending.ulac")) throw new InvalidDataException("Build callback missing.");
            File.Move("pending.ulac", "built.ulac");
            Debug.Log("ULAC_CAPTURE_OK");
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
        finally { capturing = false; }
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
            owner.AddSnapshot(SerializedObjectCapture.Capture(animator.avatar, "Animator.avatar",
                n => n is "m_Name" or "m_AvatarSize" or "m_Avatar" or "m_TOS" or "m_HumanDescription"));
            owner.AddSnapshot(SerializedObjectCapture.Capture(avatar, "AvatarDescriptor",
                n => n is "ViewPosition" or "lipSync" or "VisemeSkinnedMesh" or "VisemeBlendShapes"
                    or "MouthOpenBlendShapeName" or "lipSyncJawBone" or "lipSyncJawClosed" or "lipSyncJawOpen"
                    or "autoFootsteps" or "autoLocomotion",
                obj => obj is Component c && map.TryGetValue(c.transform, out var key) ? key : null));
            // Include the component identity but never copy a publishable blueprint ID.
            owner.AddSnapshot(SerializedObjectCapture.Capture(manager, "PipelineManager", _ => false));
            var meshes = new Dictionary<Mesh, string>();
            var materials = new Dictionary<Material, string>();
            var images = new Dictionary<Texture, string>();
            string MaterialId(Material m)
            {
                if (m && materials.TryGetValue(m, out string existing)) return existing;
                string id = "mat" + doc.Materials.Count;
                var c = m && m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
                var bindings = new List<SceneTextureBinding>();
                if (m && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") is Texture2D image)
                {
                    if (!images.TryGetValue(image, out var key))
                    {
                        key = "image" + images.Count;
                        ReadDiffuse(doc, key, image);
                        images.Add(image, key);
                    }
                    var s = m.GetTextureScale("_MainTex");
                    var o = m.GetTextureOffset("_MainTex");
                    bindings.Add(new SceneTextureBinding(key, "DiffuseColor", "", "UV0",
                        N.Matrix3x2.Identity, new N.Vector4(s.x, s.y, o.x, o.y), embedded: true));
                }
                doc.AddHdrMaterial(id, new N.Vector3(Mathf.Max(0, c.r), Mathf.Max(0, c.g), Mathf.Max(0, c.b)),
                    bindings, Mathf.Clamp01(c.a));
                if (m) materials.Add(m, id);
                return id;
            }
            int count = 0;
            foreach (var n in doc.Nodes)
            {
                var t = objects[n.Id].transform;
                if (!t.TryGetComponent<Renderer>(out var r)) continue;
                var skin = r as SkinnedMeshRenderer;
                var mesh = skin ? skin.sharedMesh :
                    t.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
                if (!mesh || mesh.vertexCount == 0) continue;
                Debug.Log($"ULAC_MESH id={n.Id} vertices={mesh.vertexCount} shapes={mesh.blendShapeCount} slots={mesh.subMeshCount}");
                if (!meshes.TryGetValue(mesh, out var id))
                {
                    id = "mesh" + meshes.Count;
                    UnityScene.CaptureMesh(doc, id, mesh);
                    meshes.Add(mesh, id);
                }
                n.MeshId = id;
                n.RendererEnabled = r.enabled;
                var materialsForRenderer = r.sharedMaterials.Select(MaterialId).ToArray();
                int slots = doc.Meshes[id].SubMeshIndexCounts.Count;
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
            Debug.Log($"ULAC_CAPTURE nodes={map.Count} renderers={count} materials={materials.Count}");
            if (count == 0) throw new InvalidDataException("No geometry.");
            using var file = File.Open("pending.ulac", FileMode.CreateNew);
            ScenePackage.Write(file, doc, ScenePackage.LargeSceneLimit);
            return true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return false;
        }
    }
}
