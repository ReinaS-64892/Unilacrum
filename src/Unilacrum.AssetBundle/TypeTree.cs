using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HashLib4CSharp.Base;
using HashLib4CSharp.Interfaces;

namespace Unilacrum.AssetBundle
{
    // Player layout for the supported classes. Keep all names local to
    // the tree so no Editor string table is needed to produce the file.
    internal sealed partial class TypeTree
    {
        internal const int Align = 0x4000, Variable = 0x8000;
        readonly List<Action<BinaryWriter>> rows = new();
        readonly Dictionary<string, int> offsets = new();
        readonly List<byte> strings = new();
        readonly IHash structure = HashFactory.Crypto.CreateMD4();
        public byte[] StructureHash { get; private set; } = Array.Empty<byte>();
        int depth;

        int Intern(string label)
        {
            if (offsets.TryGetValue(label, out var offset)) return offset;
            offset = strings.Count;
            offsets.Add(label, offset);
            strings.AddRange(Encoding.UTF8.GetBytes(label));
            strings.Add(0);
            return offset;
        }

        void Field(string type, string name, int size, int flags = 0, Action? children = null, ushort version = 1)
        {
            int index = rows.Count, level = depth;
            int t = Intern(type), n = Intern(name);
            bool isArray = type is "Array" or "TypelessData";
            // Unity 6.0 uses a legacy layout identifier. It does not depend on
            // the offsets in the string table or on editor-only field flags.
            structure.TransformBytes(Encoding.UTF8.GetBytes(type));
            structure.TransformBytes(Encoding.UTF8.GetBytes(name));
            Span<byte> layout = stackalloc byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(layout, size);
            BinaryPrimitives.WriteInt32LittleEndian(layout.Slice(4), isArray ? 1 : 0);
            BinaryPrimitives.WriteInt32LittleEndian(layout.Slice(8), version);
            BinaryPrimitives.WriteInt32LittleEndian(layout.Slice(12), flags & Align);
            structure.TransformByteSpan(layout);
            rows.Add(w =>
            {
                w.Write(version);
                w.Write((byte)level);
                w.Write(isArray);
                w.Write(t);
                w.Write(n);
                w.Write(size);
                w.Write(index);
                w.Write(flags);
                w.Write(0L);
            });
            depth++;
            children?.Invoke();
            depth--;
        }

        void Pointer(string type, string name, int flags = 0)
        {
            int parts = (flags & 0x41) == 0x41 ? flags : 0x800001;
            Field($"PPtr<{type}>", name, 12, flags, () =>
            {
                Field("int", "m_FileID", 4, parts);
                Field("SInt64", "m_PathID", 8, parts);
            });
        }

        void Items(int flags, Action element, int layout = Align) =>
            Field("Array", "Array", -1, layout | flags, () =>
            {
                Field("int", "size", 4, flags);
                element();
            });

        void Text(string name, int flags = 0) =>
            Field("string", name, -1, Variable | flags,
                () => Items((flags & ~Align) | 1, () => Field("char", "data", 1, (flags & ~Align) | 1)));

        void Transform()
        {
            Pointer("GameObject", "m_GameObject", 0x41);
            void Coordinates(string name, string axes, int flags = 0) =>
                Field(axes.Length == 4 ? "Quaternionf" : "Vector3f", name, axes.Length * 4,
                    0x200000 | flags, () =>
                    {
                        foreach (char axis in axes) Field("float", axis.ToString(), 4, 0x200000);
                    });
            Coordinates("m_LocalRotation", "xyzw");
            Coordinates("m_LocalPosition", "xyz");
            Coordinates("m_LocalScale", "xyz", Align);
            Field("vector", "m_Children", -1, Variable | 0x41,
                () => Items(0x41, () => Pointer("Transform", "data", 0x41)));
            Pointer("Transform", "m_Father", 1);
        }

        void GameObject()
        {
            const int flags = 0x10000041;
            Field("vector", "m_Component", -1, Variable | flags,
                () => Items(flags, () => Field("ComponentPair", "data", 12, flags,
                    () => Pointer("Component", "component", flags))));
            Field("unsigned int", "m_Layer", 4);
            Text("m_Name");
            Field("UInt16", "m_Tag", 2);
            Field("bool", "m_IsActive", 1);
        }

        void Bundle()
        {
            void Info(string name) => Field("AssetInfo", name, 20, 0, () =>
            {
                Field("int", "preloadIndex", 4);
                Field("int", "preloadSize", 4);
                Pointer("Object", "asset");
            });
            void Map(string name, Action value) => Field("map", name, -1, Variable,
                () => Items(0, () => Field("pair", "data", -1, Variable, () =>
                {
                    Text("first");
                    value();
                }), Variable));

            Text("m_Name", 0x80001);
            Field("vector", "m_PreloadTable", -1, Variable,
                () => Items(0, () => Pointer("Object", "data")));
            Map("m_Container", () => Info("second"));
            Info("m_MainAsset");
            Field("unsigned int", "m_RuntimeCompatibility", 4);
            Text("m_AssetBundleName");
            Field("vector", "m_Dependencies", -1, Variable,
                () => Items(0, () => Text("data"), Align | Variable));
            Field("bool", "m_IsStreamedSceneAssetBundle", 1, Align);
            Field("int", "m_ExplicitDataLayout", 4);
            Field("int", "m_PathFlags", 4);
            Map("m_SceneHashes", () => Text("second"));
        }

        public static TypeTree Create(int classId, short script = -1, ComponentLayout? layout = null,
            bool descriptorColliders = false, bool playback = false)
        {
            var tree = new TypeTree();
            tree.structure.Initialize();
            layout ??= ComponentLayout.Native(classId);
            if (layout != null && !layout.Managed)
            {
                tree.Field(layout.Identity.Name, "Base", layout.NativeSize, Variable, () =>
                {
                    tree.Pointer("GameObject", "m_GameObject", 0x41);
                    foreach (var field in layout.Fields) field.Describe(tree);
                }, layout.Version);
            }
            else switch (classId)
            {
                case 1: tree.Field("GameObject", "Base", -1, Variable, tree.GameObject, 6); break;
                case 4: tree.Field("Transform", "Base", -1, Variable, tree.Transform, 2); break;
                case 21: tree.Field("Material", "Base", -1, Variable, tree.Material, 8); break;
                case 23: tree.Field("MeshRenderer", "Base", -1, Variable, tree.Renderer); break;
                case 28: tree.Field("Texture2D", "Base", -1, Variable, tree.Texture, 3); break;
                case 33: tree.Field("MeshFilter", "Base", 24, 0, tree.Filter); break;
                case 43: tree.Field("Mesh", "Base", -1, Variable, tree.Mesh, 11); break;
                case 48: tree.Field("Shader", "Base", -1, Variable, tree.Shader, 3); break;
                case 64: tree.Field("MeshCollider", "Base", 56, Variable, tree.Collider, 5); break;
                case 74: tree.Field("AnimationClip", "Base", -1, Variable, tree.AnimationClip, 7); break;
                case 319: tree.Field("AvatarMask", "Base", -1, Variable, tree.AvatarMask); break;
                case 83: tree.Field("AudioClip", "Base", -1, Variable, tree.AudioClip); break;
                case 84:
                    var target = ComponentLayout.RenderTarget;
                    tree.Field(target.Identity.Name, "Base", -1, Variable, () =>
                    {
                        foreach (var field in target.Fields) field.Describe(tree);
                    }, target.Version);
                    break;
                case 137: tree.Field("SkinnedMeshRenderer", "Base", -1, Variable, tree.SkinnedRenderer, 2); break;
                case 90: AvatarTree(tree); break;
                case 91: tree.Field("AnimatorController", "Base", -1, Variable, tree.AnimatorController, 5); break;
                case 95:
                    tree.Field("Animator", "Base", 53, Variable, () =>
                    {
                        tree.Pointer("GameObject", "m_GameObject", 0x41);
                        tree.Field("UInt8", "m_Enabled", 1, Align | 0x101);
                        tree.Pointer("Avatar", "m_Avatar");
                        tree.Pointer("RuntimeAnimatorController", "m_Controller");
                        tree.Field("int", "m_CullingMode", 4);
                        tree.Field("int", "m_UpdateMode", 4);
                        tree.Field("bool", "m_ApplyRootMotion", 1, 0x800000);
                        tree.Field("bool", "m_LinearVelocityBlending", 1, 0x800000);
                        tree.Field("bool", "m_StabilizeFeet", 1, 0x800000);
                        tree.Field("bool", "m_AnimatePhysics", 1, 0x800000 | Align);
                        tree.Field("bool", "m_HasTransformHierarchy", 1, 0x800000);
                        tree.Field("bool", "m_AllowConstantClipSamplingOptimization", 1, 0x800000);
                        tree.Field("bool", "m_KeepAnimatorStateOnDisable", 1, 0x800000);
                        tree.Field("bool", "m_WriteDefaultValuesOnDisable", 1, 0x800000 | Align);
                    }, 7);
                    break;
                case 115:
                    tree.Field("MonoScript", "Base", -1, Variable, () =>
                    {
                        tree.Text("m_Name", 0x80001);
                        tree.Field("int", "m_ExecutionOrder", 4, 0x10);
                        tree.Field("Hash128", "m_PropertiesHash", 16, 0x10, () =>
                        {
                            for (int i = 0; i < 16; i++) tree.Field("UInt8", "bytes[" + i + "]", 1, 0x10);
                        });
                        tree.Text("m_ClassName", 0x10);
                        tree.Text("m_Namespace", 0x10);
                        tree.Text("m_AssemblyName", 0x10);
                    }, 7);
                    break;
                case 114:
                    tree.Field("MonoBehaviour", "Base", -1, Variable, () =>
                    {
                        tree.Pointer("GameObject", "m_GameObject", 0x41);
                        tree.Field("UInt8", "m_Enabled", 1, Align | 0x101);
                        tree.Pointer("MonoScript", "m_Script");
                        tree.Text("m_Name", 0x80001);
                        if (layout != null)
                        {
                            foreach (var field in layout.Fields) field.Describe(tree);
                        }
                        else if (script == 0) tree.Descriptor(descriptorColliders, playback);
                        else if (script == 1)
                        {
                            tree.Text("blueprintId");
                            tree.Text("assetBundleUnityVersion");
                        }
                    });
                    break;
                case 142: tree.Field("AssetBundle", "Base", -1, Variable, tree.Bundle, 3); break;
                default: throw new NotSupportedException();
            }
            tree.StructureHash = tree.structure.TransformFinal().GetBytes();
            return tree;
        }

        void Descriptor(bool colliders, bool playback)
        {
            Text("Name");
            Floats("ViewPosition", "xyz");
            Field("int", "lipSync", 4);
            Pointer("$Transform", "lipSyncJawBone");
            void JawRotation(string name) => Field("Quaternionf", name, 16, 0x200000, () =>
            {
                foreach (char axis in "xyzw") Field("float", axis.ToString(), 4, 0x200000);
            });
            JawRotation("lipSyncJawClosed");
            JawRotation("lipSyncJawOpen");
            Pointer("$SkinnedMeshRenderer", "VisemeSkinnedMesh");
            Text("MouthOpenBlendShapeName");
            ListField("VisemeBlendShapes", () => Text("data"), 0);
            Field("bool", "autoFootsteps", 1, Align);
            Field("bool", "autoLocomotion", 1, Align);
            Text("unityVersion");
            Text("sdkVersion");
            ComponentLayout.NetworkIds.Describe(this);
            if (playback)
            {
                Field("bool", "customExpressions", 1, Align);
                Pointer("$VRCExpressionsMenu", "expressionsMenu");
                Pointer("$VRCExpressionParameters", "expressionParameters");
                Field("bool", "customizeAnimationLayers", 1, Align);
            }
            void Layers(string name) => ListField(name, () =>
                Field("CustomAnimLayer", "data", 30, Variable, () =>
                {
                    Field("UInt8", "isEnabled", 1, Align | 0x100);
                    Field("int", "type", 4);
                    Pointer("$RuntimeAnimatorController", "animatorController");
                    Pointer("$AvatarMask", "mask");
                    Field("UInt8", "isDefault", 1, Align | 0x100);
                }), 0);
            Layers("baseAnimationLayers");
            Layers("specialAnimationLayers");
            if (colliders)
                foreach (var field in ComponentLayout.DescriptorColliders()) field.Describe(this);
        }

        public void Write(BinaryWriter writer)
        {
            writer.Write(rows.Count);
            writer.Write(strings.Count);
            foreach (var row in rows) row(writer);
            writer.Write(strings.ToArray());
            writer.Write(0); // No dependent types
        }
    }
}
