// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO;
using Field = Unilacrum.AssetBundle.TypeTree.PlayerField;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class ComponentLayout
    {
        // Unlike Texture2D, a RenderTexture only carries its allocation and sampler settings.
        internal static readonly ComponentLayout RenderTarget = new("UnityEngine.CoreModule", "UnityEngine",
            "RenderTexture", new[] {
                new Field("string", "m_Name", -1, 0x80001), Bool("m_IsAlphaChannelOptional"),
                Int("m_Width"), Int("m_Height"), EnumValue("m_AntiAliasing"), Int("m_MipCount"),
                EnumValue("m_DepthStencilFormat"), EnumValue("m_ColorFormat"), Bool("m_MipMap", 0),
                Bool("m_GenerateMips", 0), Bool("m_SRGB", 0), Bool("m_UseDynamicScale", 0),
                Bool("m_UseDynamicScaleExplicit", 0), Bool("m_BindMS", 0), Bool("m_EnableCompatibleFormat", 0),
                Bool("m_EnableRandomWrite"),
                Group("m_TextureSettings", "GLTextureSettings", 2,
                    Int("m_FilterMode"), Int("m_Aniso"), Float("m_MipBias"),
                    Int("m_WrapU"), Int("m_WrapV"), Int("m_WrapW")),
                Int("m_Dimension"), Int("m_VolumeDepth"), EnumValue("m_ShadowSamplingMode")
            }, 84, 6);
    }

    internal sealed class RenderTargetAsset
    {
        internal readonly long Path;
        readonly ObjectSnapshot data;

        internal RenderTargetAsset(ObjectSnapshot snapshot, long path)
        {
            var layout = ComponentLayout.RenderTarget;
            if (snapshot.TypeName != layout.Identity.Name || snapshot.TypeNamespace != layout.Identity.Namespace ||
                snapshot.AssemblyName != layout.Identity.Assembly || snapshot.Fields.Count != layout.Fields.Length)
                throw new InvalidDataException("Expected a captured RenderTexture.");
            if (snapshot["m_Dimension"].GetValue<long>() != 2 || snapshot["m_VolumeDepth"].GetValue<long>() != 1 ||
                snapshot["m_Width"].GetValue<long>() is < 1 or > 16384 ||
                snapshot["m_Height"].GetValue<long>() is < 1 or > 16384 ||
                snapshot["m_AntiAliasing"].GetValue<long>() is not (1 or 2 or 4 or 8))
                throw new InvalidDataException("Invalid 2D render target dimensions or sample count.");
            Path = path;
            data = snapshot;
        }

        internal void Write(BinaryWriter writer) =>
            ComponentLayout.RenderTarget.Encode(writer, data, _ => throw new InvalidDataException("Unexpected render target link."));
    }
}
