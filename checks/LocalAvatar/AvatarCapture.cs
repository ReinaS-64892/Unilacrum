// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;
using Unilacrum.Editor;
using VRC.SDK3.Avatars.Components;
using N = System.Numerics;
using Object = UnityEngine.Object;

// One processed SDK clone per capture. Finalize only after the SDK build succeeds.
public sealed class AvatarCapture
{
    SceneDocument captured;
    AvatarAudioCapture audio;
    GameObject processed;
    readonly List<Action> refresh = new List<Action>();
    readonly List<Action> attach = new List<Action>();
    Exception refreshError;
    bool refreshed;
    // The optional upload adapter associates capture keys with build input
    // identifiers while the SDK clone still exists. Local Test needs no IDs.
    internal Action<string, Object> Identify { get; set; }

    // Register dependencies while preprocessing. At prefab import we can
    // re-read the same live scripts without importing assets or traversing
    // other objects. Fail on an unregistered reference instead of losing it.
    internal void Script(SceneNode owner, MonoBehaviour source, string key, Func<Object, string> referenceKey = null)
    {
        var references = new Dictionary<Object, string>();
        string Register(Object target) => references[target] = referenceKey?.Invoke(target);
        string Resolve(Object target) => references.TryGetValue(target, out var id) ? id : null;
        var snapshot = SerializedObjectCapture.CaptureScript(source, key, Register);
        refresh.Add(() => snapshot = SerializedObjectCapture.CaptureScript(source, key, Resolve));
        attach.Add(() => owner.AddSnapshot(snapshot));
    }

    // Preserve relative component order even when script data is refreshed.
    internal void Native(SceneNode owner, ObjectSnapshot snapshot) => attach.Add(() => owner.AddSnapshot(snapshot));

    public void OnAssetsImported(string[] paths)
    {
        // The SDK assigns animation hashes, constraint execution groups and
        // fallback status after the last preprocess callback. Only use the
        // import as a timing signal, never as an asset source.
        if (!processed || refreshError != null ||
            !paths.Any(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))) return;
        try
        {
            foreach (var update in refresh) update();
            refreshed = true;
            Detail($"ULAC_SCRIPT_REFRESH scripts={refresh.Count}");
        }
        catch (Exception e)
        {
            // An asset import callback cannot cancel the SDK build. Refuse to
            // write a partially refreshed package after the build returns.
            refreshError = e;
        }
    }

    // The batch fixtures use detailed counts. In an interactive Editor a
    // single build can otherwise add hundreds of Console entries.
    internal static void Detail(string text)
    {
        if (Application.isBatchMode) Debug.Log(text);
    }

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
            pixels.name = source.name;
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

    static ObjectSnapshot TextureSettings(Texture2D image, string id)
    {
        // Read settings from the original image, before resizing it or
        // replacing its pixel format. Never traverse the serialized pixels.
        var fields = new List<SnapshotField> {
            SnapshotField.Scalar("m_TextureFormat", "int", (int)image.format),
            SnapshotField.Scalar("m_WrapW", "int", (int)image.wrapModeW),
            SnapshotField.Scalar("m_IsReadable", "bool", image.isReadable)
        };
        using var source = new SerializedObject(image);
        foreach (string path in new[] { "m_IsAlphaChannelOptional", "m_IgnoreMipmapLimit", "m_MipmapLimitGroupName",
            "m_StreamingMipmaps", "m_StreamingMipmapsPriority", "m_LightmapFormat" })
        {
            using var property = source.FindProperty(path);
            if (property != null) fields.Add(SerializedObjectCapture.CaptureProperty(property));
        }
        return new ObjectSnapshot("AvatarTexture." + id, "Texture2D", fields);
    }

    static ObjectSnapshot MeshSettings(Mesh mesh, string id)
    {
        // Vertex values live in SceneMesh. Preserve the stream assignment and
        // the per-frame flags which GetBlendShapeFrameVertices cannot report.
        var streams = new byte[14];
        var dimensions = new byte[14];
        foreach (var attribute in mesh.GetVertexAttributes())
        {
            streams[(int)attribute.attribute] = checked((byte)attribute.stream);
            dimensions[(int)attribute.attribute] = checked((byte)attribute.dimension);
        }
        var fields = new List<SnapshotField> {
            SnapshotField.Scalar("streams", "byte[]", streams),
            SnapshotField.Scalar("dimensions", "byte[]", dimensions),
            SnapshotField.Scalar("stripUnusedMeshComponents", "bool", PlayerSettings.stripUnusedMeshComponents)
        };
        using var source = new SerializedObject(mesh);
        foreach (string path in new[] { "m_Shapes.shapes", "m_BonesAABB", "m_KeepVertices", "m_KeepIndices",
            "m_MeshUsageFlags", "m_CookingOptions", "m_MeshMetrics[0]", "m_MeshMetrics[1]" })
        {
            using var property = source.FindProperty(path);
            if (property != null) fields.Add(SerializedObjectCapture.CaptureProperty(property));
        }
        return new ObjectSnapshot("AvatarMesh." + id, "Mesh", fields);
    }

    public void Capture(GameObject root, string shaderProfile, string particleShaderPath, bool minimal = false)
    {
        if (audio != null) throw new InvalidOperationException("Repeated avatar callback.");
        audio = new AvatarAudioCapture();
        var transforms = root.GetComponentsInChildren<Transform>(true);
        var avatar = root.GetComponent<VRCAvatarDescriptor>();
        var manager = root.GetComponent<VRC.Core.PipelineManager>();
        var animator = root.GetComponent<Animator>();
        if (!avatar || !manager) throw new InvalidDataException("Missing SDK components on the avatar root.");
        if (!animator) throw new InvalidDataException("Missing Animator on the avatar root.");
        if (minimal)
        {
            if (animator.avatar || transforms.Length != 1 || root.GetComponents<Component>().Length != 4)
                throw new InvalidDataException("Expected a single unrigged avatar root with no extra components.");
        }
        else
        {
            if (!animator.avatar || !animator.avatar.isValid)
                throw new InvalidDataException("Missing or invalid built Avatar.");
            Detail($"ULAC_RIG valid={animator.avatar.isValid} human={animator.avatar.isHuman}");
        }
        var map = transforms.Select((t, i) => (t, id: "n" + i)).ToDictionary(x => x.t, x => x.id);
        var objects = map.ToDictionary(k => k.Value, k => k.Key.gameObject);
        var doc = UnityScene.Import(new[] { root }, LossPolicy.AllowLoss, objects).Document;
        var owner = doc.Roots.Single();
        owner.Name = "LocalAvatar";
        if (!minimal) SerializedObjectCapture.CaptureAvatar(owner, animator);
        owner.AddSnapshot(SerializedObjectCapture.Capture(animator, "Animator.settings", name => name is
            "m_Enabled" or "m_CullingMode" or "m_UpdateMode" or "m_ApplyRootMotion" or "m_LinearVelocityBlending" or
            "m_StabilizeFeet" or "m_AnimatePhysics" or "m_HasTransformHierarchy" or
            "m_AllowConstantClipSamplingOptimization" or "m_KeepAnimatorStateOnDisable" or "m_WriteDefaultValuesOnDisable"));
        var shaders = LocalShaderCapture.Create(owner, shaderProfile, particleShaderPath);
        bool diffuse = shaders == null && File.Exists("AvatarShader.ulac");
        if (diffuse)
        {
            using var source = File.OpenRead("AvatarShader.ulac");
            owner.AddSnapshot(ScenePackage.Read(source).Roots.Single().Snapshots["Unilacrum/AvatarDiffuse"]);
        }
        Script(owner, manager, "PipelineManager");
        var meshes = new Dictionary<Mesh, string>();
        var materials = new Dictionary<Material, string>();
        var images = new Dictionary<Texture, string>();
        string MeshId(Mesh mesh)
        {
            if (meshes.TryGetValue(mesh, out string id)) return id;
            id = "mesh" + meshes.Count;
            if (AssetDatabase.GetAssetPath(mesh) == "Library/unity default resources")
            {
                // The player already supplies these meshes. Only retain the
                // reference, with one empty submesh for the material slot.
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long local) ||
                    guid != "0000000000000000e000000000000000" ||
                    local is not (10202 or 10206 or 10207 or 10208 or 10209 or 10210))
                    throw new NotSupportedException("Unknown default mesh resource.");
                doc.AddMesh(id, Array.Empty<N.Vector3>(), Array.Empty<int>());
                owner.AddSnapshot(new ObjectSnapshot("AvatarMesh." + id, "Mesh", new[] {
                    SnapshotField.Scalar("defaultResourceId", "long", local)
                }));
            }
            else
            {
                UnityScene.CaptureMesh(doc, id, mesh);
                owner.AddSnapshot(MeshSettings(mesh, id));
            }
            meshes.Add(mesh, id);
            return id;
        }
        string ImageId(Texture2D image)
        {
            if (images.TryGetValue(image, out string key)) return key;
            key = "image" + images.Count;
            owner.AddSnapshot(TextureSettings(image, key));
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
            Detail($"ULAC_RENDER_TARGET {target.width}x{target.height} samples={target.antiAliasing}");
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
            else if (m)
            {
                if (diffuse) owner.AddSnapshot(LocalShaderCapture.DiffuseSettings(m, id, ref c));
                if (m.HasProperty("_MainTex") && m.GetTexture("_MainTex") is Texture2D image)
                    Bind("_MainTex", image);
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
            if (!t.TryGetComponent<Renderer>(out var r) || r is ParticleSystemRenderer) continue;
            var skin = r as SkinnedMeshRenderer;
            var mesh = skin ? skin.sharedMesh :
                t.TryGetComponent<MeshFilter>(out var filter) ? filter.sharedMesh : null;
            if (!mesh || mesh.vertexCount == 0) continue;
            Detail($"ULAC_MESH id={n.Id} vertices={mesh.vertexCount} shapes={mesh.blendShapeCount} slots={mesh.subMeshCount}");
            n.MeshId = MeshId(mesh);
            n.RendererEnabled = r.enabled;
            // Enabled and material slots are editable on the scene node.
            n.AddSnapshot(SerializedObjectCapture.Capture(r, "Renderer.settings", name => name is
                "m_CastShadows" or "m_ReceiveShadows" or "m_DynamicOccludee" or "m_StaticShadowCaster" or
                "m_MotionVectors" or "m_LightProbeUsage" or "m_ReflectionProbeUsage" or "m_RayTracingMode" or
                "m_RayTraceProcedural" or "m_RayTracingAccelStructBuildFlagsOverride" or "m_RayTracingAccelStructBuildFlags" or
                "m_SmallMeshCulling" or "m_RenderingLayerMask" or "m_RendererPriority" or "m_LightmapIndex" or
                "m_LightmapIndexDynamic" or "m_LightmapTilingOffset" or "m_LightmapTilingOffsetDynamic" or
                "m_StaticBatchInfo" or "m_StaticBatchRoot" or "m_ProbeAnchor" or "m_LightProbeVolumeOverride" or
                "m_SortingLayerID" or "m_SortingLayer" or "m_SortingOrder", target =>
                {
                    var anchor = target is GameObject go ? go.transform : target as Transform;
                    return anchor && map.TryGetValue(anchor, out var key) ? key : null;
                }));
            var materialsForRenderer = r.sharedMaterials.Select(m => MaterialId(m)).ToArray();
            int slots = doc.Meshes[n.MeshId].SubMeshIndexCounts.Count;
            if (materialsForRenderer.Length == slots)
                n.SetMaterials(materialsForRenderer);
            else
            {
                Detail($"ULAC_SLOTS id={n.Id} submeshes={slots} materials={materialsForRenderer.Length}");
                n.AddSnapshot(SerializedObjectCapture.Capture(r, "Renderer.materials",
                    name => name == "m_Materials", obj => materials[(Material)obj]));
                string fallback = materialsForRenderer.LastOrDefault() ?? MaterialId(null);
                n.SetMaterials(Enumerable.Range(0, slots).Select(i =>
                    i < materialsForRenderer.Length ? materialsForRenderer[i] : fallback));
            }
            if (skin)
            {
                // localBounds can be recomputed on access. Preserve the stored
                // box, its dirty flag and the original length of the weight list.
                n.AddSnapshot(SerializedObjectCapture.Capture(skin, "SkinnedMeshRenderer.settings",
                    name => name is "m_BlendShapeWeights" or "m_RootBone" or "m_AABB" or "m_DirtyAABB",
                    target => target is Transform bone && map.TryGetValue(bone, out var id) ? id : null));
                UnityScene.CaptureDeformation(n, skin, b => map[b]);
            }
            count++;
        }
        var controllerId = AvatarPlaybackCapture.Capture(this, owner, animator, avatar, map, ImageId, m => MaterialId(m));
        AvatarDynamicsCapture.Capture(this, doc, root, map, m => MaterialId(m, true), MeshId, ImageId, audio.Key,
            controllerId, TargetId);
        if (Identify != null)
        {
            if (animator.avatar) Identify("Animator.avatar", animator.avatar);
            foreach (var pair in meshes) Identify("AvatarMesh." + pair.Value, pair.Key);
            foreach (var pair in materials) Identify("AvatarMaterial." + pair.Value, pair.Key);
            foreach (var pair in images)
                Identify(pair.Key is Texture2D ? "AvatarTexture." + pair.Value : pair.Value, pair.Key);
            foreach (var pair in audio.Clips) Identify(pair.Value, pair.Key);
            if (shaders != null)
                foreach (var pair in shaders.Shaders) Identify(pair.Value, pair.Key);
        }
        Debug.Log($"ULAC_CAPTURE nodes={map.Count} renderers={count} materials={materials.Count}");
        if (!minimal && count == 0) throw new InvalidDataException("No geometry.");
        captured = doc;
        processed = root;
    }

    public async Task Save(string path, ObjectSnapshot packing = null)
    {
        if (captured == null) throw new InvalidDataException("Build callback missing.");
        processed = null;
        if (refreshError != null) throw new InvalidDataException("Failed to refresh serialized avatar fields.", refreshError);
        if (!refreshed) Debug.LogWarning("No prefab import during avatar capture. Using the preprocess script fields.");
        foreach (var add in attach) add();
        if (packing != null) captured.Roots.Single().AddSnapshot(packing);
        attach.Clear();
        refresh.Clear();
        await audio.Save(captured.Roots.Single());
        using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        ScenePackage.Write(file, captured, ScenePackage.AvatarSceneLimit);
    }
}
