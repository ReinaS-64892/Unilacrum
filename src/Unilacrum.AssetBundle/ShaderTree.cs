// SPDX-License-Identifier: AGPL-3.0-or-later
using System;

namespace Unilacrum.AssetBundle
{
    // Unity 6.0 Win64 shader layout. Even the empty stages and parameter
    // lists need their element types in an embedded type tree.
    internal sealed partial class TypeTree
    {
        void Shader()
        {
            void Group(string type, string name, Action members, ushort version = 1) =>
                Field(type, name, -1, Variable, members, version);
            void List(string name, Action item, bool variable = true) =>
                Group("vector", name, () => Items(0, item, variable ? Align | Variable : Align));
            void Map(string name, Action second) => Group("map", name, () =>
                Items(0, () => Group("pair", "data", () =>
                {
                    Text("first");
                    second();
                }), Variable));
            void Tags() => Group("SerializedTagMap", "m_Tags", () => Map("tags", () => Text("second")));
            void Int(string name) => Field("int", name, 4);
            void UInt(string name) => Field("unsigned int", name, 4);
            void Byte(string name, int flags = 0) => Field("SInt8", name, 1, flags);
            void Bytes(string name) => List(name, () => Field("UInt8", "data", 1), false);
            void Shorts(string name) => List(name, () => Field("UInt16", "data", 2), false);
            void Indices(string name) => List(name, () => List("data", () => UInt("data"), false));

            void Properties() => Group("SerializedProperties", "m_PropInfo", () =>
                List("m_Props", () => Group("SerializedProperty", "data", () =>
                {
                    Text("m_Name");
                    Text("m_Description");
                    List("m_Attributes", () => Text("data"));
                    Int("m_Type");
                    UInt("m_Flags");
                    for (int i = 0; i < 4; i++) Field("float", $"m_DefValue[{i}]", 4);
                    Group("SerializedTextureProperty", "m_DefTexture", () =>
                    {
                        Text("m_DefaultName");
                        Int("m_TexDim");
                    });
                })));

            void State()
            {
                void Value(string name) => Group("SerializedShaderFloatValue", name, () =>
                {
                    Field("float", "val", 4);
                    Text("name");
                });
                Text("m_Name");
                for (int i = 0; i < 8; i++)
                    Group("SerializedShaderRTBlendState", $"rtBlend{i}", () =>
                    {
                        Value("srcBlend"); Value("destBlend");
                        Value("srcBlendAlpha"); Value("destBlendAlpha");
                        Value("blendOp"); Value("blendOpAlpha"); Value("colMask");
                    });
                Field("bool", "rtSeparateBlend", 1, Align);
                Value("zClip"); Value("zTest"); Value("zWrite"); Value("culling");
                Value("conservative"); Value("offsetFactor"); Value("offsetUnits"); Value("alphaToMask");
                foreach (string op in new[] { "stencilOp", "stencilOpFront", "stencilOpBack" })
                    Group("SerializedStencilOp", op, () =>
                    {
                        Value("pass"); Value("fail"); Value("zFail"); Value("comp");
                    });
                Value("stencilReadMask"); Value("stencilWriteMask"); Value("stencilRef");
                Value("fogStart"); Value("fogEnd"); Value("fogDensity");
                Group("SerializedShaderVectorValue", "fogColor", () =>
                {
                    Value("x"); Value("y"); Value("z"); Value("w"); Text("name");
                });
                Int("fogMode"); Int("gpuProgramID");
                Tags();
                Int("m_LOD");
                Field("bool", "lighting", 1, Align);
            }

            void Parameters(string name) => Group("SerializedProgramParameters", name, () =>
            {
                void Binding()
                {
                    Int("m_NameIndex"); Int("m_Index"); Int("m_ArraySize");
                }
                void Vectors(string key = "m_VectorParams") =>
                    List(key, () => Field("VectorParameter", "data", 14, Variable, () =>
                    {
                        Binding(); Byte("m_Type"); Byte("m_Dim", Align);
                    }));
                void Matrices(string key = "m_MatrixParams") =>
                    List(key, () => Field("MatrixParameter", "data", 14, Variable, () =>
                    {
                        Binding(); Byte("m_Type"); Byte("m_RowCount", Align);
                    }));
                void Buffers(string key) =>
                    List(key, () => Field("BufferBinding", "data", 12, 0, Binding), false);
                Vectors();
                Matrices();
                List("m_TextureParams", () => Field("TextureParameter", "data", 14, Variable, () =>
                {
                    Int("m_NameIndex"); Int("m_Index"); Int("m_SamplerIndex");
                    Field("bool", "m_MultiSampled", 1);
                    Byte("m_Dim", Align);
                }));
                Buffers("m_BufferParams");
                List("m_ConstantBuffers", () => Group("ConstantBuffer", "data", () =>
                {
                    Int("m_NameIndex");
                    Matrices();
                    Vectors();
                    List("m_StructParams", () => Group("StructParameter", "data", () =>
                    {
                        Binding();
                        Int("m_StructSize");
                        Vectors("m_VectorMembers");
                        Matrices("m_MatrixMembers");
                    }));
                    Int("m_Size");
                    Field("bool", "m_IsPartialCB", 1, Align);
                }, 2));
                Buffers("m_ConstantBufferBindings");
                List("m_UAVParams", () => Field("UAVParameter", "data", 12, 0, () =>
                {
                    Int("m_NameIndex"); Int("m_Index"); Int("m_OriginalIndex");
                }), false);
                List("m_Samplers", () => Field("SamplerParameter", "data", 8, 0, () =>
                {
                    UInt("sampler"); Int("bindPoint");
                }), false);
            });

            void Program(string name) => Group("SerializedProgram", name, () =>
            {
                List("m_SubPrograms", () => Group("SerializedSubProgram", "data", () =>
                {
                    UInt("m_BlobIndex");
                    Group("ParserBindChannels", "m_Channels", () =>
                    {
                        Field("vector", "m_Channels", -1, Variable | Align, () =>
                            Items(0, () => Field("ShaderBindChannel", "data", 2, 0, () =>
                            {
                                Byte("source"); Byte("target");
                            })));
                        Int("m_SourceMap");
                    });
                    Shorts("m_KeywordIndices");
                    Byte("m_ShaderHardwareTier");
                    Byte("m_GpuProgramType", Align);
                    Parameters("m_Parameters");
                    Field("SInt64", "m_ShaderRequirements", 8);
                }, 5));
                List("m_PlayerSubPrograms", () => List("data", () =>
                    Group("SerializedPlayerSubProgram", "data", () =>
                    {
                        UInt("m_BlobIndex");
                        Shorts("m_KeywordIndices");
                        Field("SInt64", "m_ShaderRequirements", 8);
                        Byte("m_GpuProgramType", Align);
                    })));
                Indices("m_ParameterBlobIndices");
                Parameters("m_CommonParameters");
                Shorts("m_SerializedKeywordStateMask");
            });

            void Pass()
            {
                Map("m_NameIndices", () => Int("second"));
                Int("m_Type");
                Group("SerializedShaderState", "m_State", State, 2);
                UInt("m_ProgramMask");
                foreach (string stage in new[] { "Vertex", "Fragment", "Geometry", "Hull", "Domain", "RayTracing" })
                    Program("prog" + stage);
                Field("bool", "m_HasInstancingVariant", 1);
                Field("bool", "m_HasProceduralInstancingVariant", 1, Align);
                Text("m_UseName"); Text("m_Name"); Text("m_TextureName");
                Tags();
            }

            Text("m_Name", 0x80001);
            Group("SerializedShader", "m_ParsedForm", () =>
            {
                Properties();
                List("m_SubShaders", () => Group("SerializedSubShader", "data", () =>
                {
                    List("m_Passes", () => Group("SerializedPass", "data", Pass, 2));
                    Tags();
                    Int("m_LOD");
                }));
                List("m_KeywordNames", () => Text("data"));
                Bytes("m_KeywordFlags");
                Text("m_Name"); Text("m_CustomEditorName"); Text("m_FallbackName");
                List("m_Dependencies", () => Group("SerializedShaderDependency", "data", () =>
                {
                    Text("from"); Text("to");
                }));
                List("m_CustomEditorForRenderPipelines", () =>
                    Group("SerializedCustomEditorForRenderPipeline", "data", () =>
                    {
                        Text("customEditorName"); Text("renderPipelineType");
                    }));
                Field("bool", "m_DisableNoSubshadersMessage", 1, Align);
            });
            List("platforms", () => UInt("data"), false);
            Indices("offsets");
            Indices("compressedLengths");
            Indices("decompressedLengths");
            Bytes("compressedBlob");
            List("stageCounts", () => UInt("data"), false);
            List("m_Dependencies", () => Pointer("Shader", "data"), false);
            Map("m_NonModifiableTextures", () => Pointer("Texture", "second"));
            Field("bool", "m_ShaderIsBaked", 1, Align);
            Field("GUID", "m_AssetGUID", 16, 0, () =>
            {
                for (int i = 0; i < 4; i++) UInt($"data[{i}]");
            });
        }
    }
}
