// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        // Unity 6000.0.67f1 Win64 offsets observed by matching nodes of the
        // self-authored basic and full Humanoid fixtures. Unseen labels stay local.
        static readonly Dictionary<string, int> CommonOffsets = new(StringComparer.Ordinal)
        {
            ["AABB"] = 0,
            ["AnimationClip"] = 5,
            ["AnimationCurve"] = 19,
            ["Array"] = 49,
            ["Base"] = 55,
            ["BitField"] = 60,
            ["bool"] = 76,
            ["char"] = 81,
            ["ColorRGBA"] = 86,
            ["data"] = 106,
            ["first"] = 155,
            ["float"] = 161,
            ["GameObject"] = 172,
            ["GUID"] = 208,
            ["int"] = 222,
            ["map"] = 241,
            ["Matrix4x4f"] = 245,
            ["MonoBehaviour"] = 263,
            ["MonoScript"] = 277,
            ["m_Curve"] = 299,
            ["m_Enabled"] = 349,
            ["m_GameObject"] = 374,
            ["m_Index"] = 387,
            ["m_Name"] = 427,
            ["m_Script"] = 490,
            ["m_Type"] = 519,
            ["pair"] = 543,
            ["PPtr<Component>"] = 548,
            ["PPtr<GameObject>"] = 564,
            ["PPtr<Material>"] = 581,
            ["PPtr<MonoBehaviour>"] = 596,
            ["PPtr<MonoScript>"] = 616,
            ["PPtr<Object>"] = 633,
            ["PPtr<Sprite>"] = 659,
            ["PPtr<Texture>"] = 688,
            ["PPtr<Texture2D>"] = 702,
            ["PPtr<Transform>"] = 718,
            ["Quaternionf"] = 741,
            ["Rectf"] = 753,
            ["second"] = 778,
            ["size"] = 795,
            ["SInt16"] = 800,
            ["SInt64"] = 814,
            ["SInt8"] = 821,
            ["staticvector"] = 827,
            ["string"] = 840,
            ["Texture2D"] = 874,
            ["Transform"] = 884,
            ["TypelessData"] = 894,
            ["UInt16"] = 907,
            ["UInt64"] = 921,
            ["UInt8"] = 928,
            ["unsigned int"] = 934,
            ["vector"] = 981,
            ["Vector2f"] = 988,
            ["Vector3f"] = 997,
            ["Vector4f"] = 1006,
            ["Gradient"] = 1042,
            ["Type*"] = 1051,
            ["FileSize"] = 1152,
            ["Hash128"] = 1161,
        };
    }
}
