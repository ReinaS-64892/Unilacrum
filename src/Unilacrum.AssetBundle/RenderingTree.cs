using System;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        void ListField(string name, Action item, int flags = 1) =>
            Field("vector", name, -1, Variable | flags, () => Items(flags, item));

        void Floats(string name, string axes, int flags = 0)
        {
            bool color = axes == "rgba";
            Field(color ? "ColorRGBA" : $"Vector{axes.Length}f", name, axes.Length * 4,
                flags | 0x200000, () =>
                {
                    foreach (char axis in axes) Field("float", axis.ToString(), 4, color ? 0x200001 : 0x200000);
                });
        }

        void Filter()
        {
            Pointer("GameObject", "m_GameObject", 0x41);
            Pointer("Mesh", "m_Mesh");
        }

        void Collider()
        {
            Pointer("GameObject", "m_GameObject", 0x41);
            Pointer("PhysicsMaterial", "m_Material");
            foreach (var mask in new[] { "m_IncludeLayers", "m_ExcludeLayers" })
                Field("BitField", mask, 4, 0x800000, () => Field("unsigned int", "m_Bits", 4, 0xc00001), 2);
            Field("int", "m_LayerOverridePriority", 4, 0x800000);
            Field("bool", "m_IsTrigger", 1);
            Field("bool", "m_ProvidesContacts", 1, 0x800000 | Align);
            Field("bool", "m_Enabled", 1, 0x101 | Align);
            Field("bool", "m_Convex", 1, Align);
            Field("int", "m_CookingOptions", 4, 0x800000 | Align);
            Pointer("Mesh", "m_Mesh");
        }

        void RendererBase()
        {
            Pointer("GameObject", "m_GameObject", 0x41);
            Field("bool", "m_Enabled", 1, 1);
            void Byte(string name, int flags = 0) => Field("UInt8", "m_" + name, 1, flags);
            Byte("CastShadows"); Byte("ReceiveShadows", 256); Byte("DynamicOccludee", 256);
            Byte("StaticShadowCaster", 0x800100); Byte("MotionVectors"); Byte("LightProbeUsage");
            Byte("ReflectionProbeUsage"); Byte("RayTracingMode"); Byte("RayTraceProcedural", 256);
            Byte("RayTracingAccelStructBuildFlagsOverride", 0x800100);
            Byte("RayTracingAccelStructBuildFlags", 0x800000); Byte("SmallMeshCulling", Align | 256);
            Field("unsigned int", "m_RenderingLayerMask", 4);
            Field("int", "m_RendererPriority", 4);
            Field("UInt16", "m_LightmapIndex", 2, 0x800001);
            Field("UInt16", "m_LightmapIndexDynamic", 2, 0x800001);
            Floats("m_LightmapTilingOffset", "xyzw", 0x800001);
            Floats("m_LightmapTilingOffsetDynamic", "xyzw", 0x800001);
            ListField("m_Materials", () => Pointer("Material", "data", 32), 32);
            Field("StaticBatchInfo", "m_StaticBatchInfo", 4, 1, () =>
            {
                Field("UInt16", "firstSubMesh", 2, 1);
                Field("UInt16", "subMeshCount", 2, 1);
            });
            Pointer("Transform", "m_StaticBatchRoot", 1);
            Pointer("Transform", "m_ProbeAnchor");
            Pointer("GameObject", "m_LightProbeVolumeOverride", Align);
            Field("int", "m_SortingLayerID", 4, 0x800001);
            Field("SInt16", "m_SortingLayer", 2, 1);
            Field("SInt16", "m_SortingOrder", 2, Align | 1);
        }

        void SkinnedRenderer()
        {
            RendererBase();
            Field("int", "m_Quality", 4, 0x800000);
            Field("bool", "m_UpdateWhenOffscreen", 1);
            Field("bool", "m_SkinnedMotionVectors", 1, Align);
            Pointer("Mesh", "m_Mesh");
            Field("vector", "m_Bones", -1, Variable | Align | 1,
                () => Items(1, () => Pointer("Transform", "data", 1)));
            ListField("m_BlendShapeWeights", () => Field("float", "data", 4), 0);
            Pointer("Transform", "m_RootBone");
            Field("AABB", "m_AABB", 24, 0, () =>
            {
                Floats("m_Center", "xyz");
                Floats("m_Extent", "xyz");
            });
            Field("bool", "m_DirtyAABB", 1, Align | 1);
        }

        void Renderer()
        {
            RendererBase();
            Pointer("Mesh", "m_AdditionalVertexStreams", 1);
            Pointer("Mesh", "m_EnlightenVertexStream", 1);
        }

        void Texture()
        {
            Text("m_Name", 0x80001);
            Field("bool", "m_IsAlphaChannelOptional", 1, Align);
            Field("int", "m_Width", 4, 16);
            Field("int", "m_Height", 4, 16);
            Field("unsigned int", "m_CompleteImageSize", 4, 16);
            Field("int", "m_MipsStripped", 4, 16);
            Field("int", "m_TextureFormat", 4, 1);
            Field("int", "m_MipCount", 4, 16);
            Field("bool", "m_IsReadable", 1);
            Field("bool", "m_IsPreProcessed", 1, 1);
            Field("bool", "m_IgnoreMipmapLimit", 1, Align);
            Text("m_MipmapLimitGroupName");
            Field("bool", "m_StreamingMipmaps", 1, Align);
            Field("int", "m_StreamingMipmapsPriority", 4, Align);
            Field("int", "m_ImageCount", 4, 16);
            Field("int", "m_TextureDimension", 4, 1);
            Field("GLTextureSettings", "m_TextureSettings", 24, 0, () =>
            {
                Field("int", "m_FilterMode", 4);
                Field("int", "m_Aniso", 4);
                Field("float", "m_MipBias", 4);
                foreach (string axis in new[] { "U", "V", "W" }) Field("int", "m_Wrap" + axis, 4);
            }, 2);
            Field("int", "m_LightmapFormat", 4);
            Field("int", "m_ColorSpace", 4);
            ListField("m_PlatformBlob", () => Field("UInt8", "data", 1), 0);
            Field("TypelessData", "image data", -1, Align | 1, () =>
            {
                Field("int", "size", 4, 1); Field("UInt8", "data", 1, 1);
            });
            StreamInfo();
        }

        void Material()
        {
            void Property(string name, Action value) => Field("map", name, -1, Variable,
                () => Items(0, () => Field("pair", "data", -1, Variable, () =>
                {
                    Text("first");
                    value();
                }), Variable));
            Text("m_Name", 0x80001);
            Pointer("Shader", "m_Shader");
            ListField("m_ValidKeywords", () => Text("data"), 0);
            ListField("m_InvalidKeywords", () => Text("data"), 0);
            Field("unsigned int", "m_LightmapFlags", 4);
            Field("bool", "m_EnableInstancingVariants", 1);
            Field("bool", "m_DoubleSidedGI", 1, Align);
            Field("int", "m_CustomRenderQueue", 4);
            Property("stringTagMap", () => Text("second"));
            ListField("disabledShaderPasses", () => Text("data"), 0);
            Field("UnityPropertySheet", "m_SavedProperties", -1, Variable, () =>
            {
                Property("m_TexEnvs", () => Field("UnityTexEnv", "second", 28, 0, () =>
                {
                    Pointer("Texture", "m_Texture");
                    Floats("m_Scale", "xy"); Floats("m_Offset", "xy");
                }));
                Property("m_Ints", () => Field("int", "second", 4));
                Property("m_Floats", () => Field("float", "second", 4));
                Property("m_Colors", () => Floats("second", "rgba"));
            }, 3);
            ListField("m_BuildTextureStacks", () => Field("BuildTextureStackReference", "data", -1, Variable,
                () => { Text("groupName"); Text("itemName"); }), 0);
        }

        void Bounds(string name) => Field("AABB", name, 24, 1, () =>
        {
            Floats("m_Center", "xyz", 1);
            Floats("m_Extent", "xyz", 1);
        });

        void Mesh()
        {
            void UInt(string name) => Field("unsigned int", name, 4, 1);
            void Bytes(string name) => ListField(name, () => Field("UInt8", "data", 1, 1));
            Text("m_Name", 0x80001);
            ListField("m_SubMeshes", () => Field("SubMesh", "data", 48, 1, () =>
            {
                UInt("firstByte"); UInt("indexCount"); Field("int", "topology", 4, 1);
                UInt("baseVertex"); UInt("firstVertex"); UInt("vertexCount"); Bounds("localAABB");
            }, 2));
            Field("BlendShapeData", "m_Shapes", -1, Variable | 1, () =>
            {
                ListField("vertices", () => Field("BlendShapeVertex", "data", 40, 1, () =>
                {
                    foreach (var n in new[] { "vertex", "normal", "tangent" }) Floats(n, "xyz", 1);
                    UInt("index");
                }));
                ListField("shapes", () => Field("MeshBlendShape", "data", 10, Variable | 1, () =>
                {
                    UInt("firstVertex"); UInt("vertexCount");
                    Field("bool", "hasNormals", 1, 1); Field("bool", "hasTangents", 1, Align | 1);
                }));
                ListField("channels", () => Field("MeshBlendShapeChannel", "data", -1, Variable | 1, () =>
                {
                    Text("name", 1); UInt("nameHash");
                    Field("int", "frameIndex", 4, 1); Field("int", "frameCount", 4, 1);
                }));
                ListField("fullWeights", () => Field("float", "data", 4, 1));
            });
            ListField("m_BindPose", () => Field("Matrix4x4f", "data", 64, 1, () =>
            {
                for (int i = 0; i < 16; i++) Field("float", $"e{i / 4}{i % 4}", 4, 1);
            }));
            ListField("m_BoneNameHashes", () => UInt("data"));
            UInt("m_RootBoneNameHash");
            ListField("m_BonesAABB", () => Field("MinMaxAABB", "data", 24, 1, () =>
            {
                Floats("m_Min", "xyz", 1); Floats("m_Max", "xyz", 1);
            }));
            Field("VariableBoneCountWeights", "m_VariableBoneCountWeights", -1, Variable | 1,
                () => ListField("m_Data", () => UInt("data")));
            Field("UInt8", "m_MeshCompression", 1, 1);
            Field("bool", "m_IsReadable", 1, 1);
            Field("bool", "m_KeepVertices", 1, 1);
            Field("bool", "m_KeepIndices", 1, Align | 1);
            Field("int", "m_IndexFormat", 4, 1);
            Bytes("m_IndexBuffer");
            Field("VertexData", "m_VertexData", -1, Variable | Align | 1, () =>
            {
                UInt("m_VertexCount");
                ListField("m_Channels", () => Field("ChannelInfo", "data", 4, 1, () =>
                {
                    foreach (var part in new[] { "stream", "offset", "format", "dimension" })
                        Field("UInt8", part, 1, 1);
                }));
                Field("TypelessData", "m_DataSize", -1, Align | 1, () =>
                {
                    Field("int", "size", 4, 1); Field("UInt8", "data", 1, 1);
                });
            }, 3);
            Field("CompressedMesh", "m_CompressedMesh", -1, Variable | 1, () =>
            {
                foreach (var n in new[] { "Vertices", "UV", "Normals", "Tangents", "Weights", "NormalSigns",
                    "TangentSigns", "FloatColors", "BoneIndices", "Triangles" })
                    Field("PackedBitVector", "m_" + n, -1, Variable | 1, () =>
                    {
                        UInt("m_NumItems");
                        if (n is "Vertices" or "UV" or "Normals" or "Tangents" or "FloatColors")
                        {
                            Field("float", "m_Range", 4, 1); Field("float", "m_Start", 4, 1);
                        }
                        Bytes("m_Data");
                        Field("UInt8", "m_BitSize", 1, Align | 1);
                    });
                UInt("m_UVInfo");
            });
            Bounds("m_LocalAABB");
            Field("int", "m_MeshUsageFlags", 4, 1);
            Field("int", "m_CookingOptions", 4);
            Bytes("m_BakedConvexCollisionMesh"); Bytes("m_BakedTriangleCollisionMesh");
            Field("float", "m_MeshMetrics[0]", 4);
            Field("float", "m_MeshMetrics[1]", 4, Align);
            StreamInfo();
        }

        void StreamInfo()
        {
            Field("StreamingInfo", "m_StreamData", -1, Variable, () =>
            {
                Field("UInt64", "offset", 8); Field("unsigned int", "size", 4); Text("path");
            }, 2);
        }
    }
}
