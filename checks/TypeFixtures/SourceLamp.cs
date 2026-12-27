// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using Demo;
using UnityEngine;

public sealed class SourceLamp : PluginBase
{
    [SerializeField] private string labelSecret = "private";
    [SerializeReference] private object payload;
    public PluginLamp other;
    public HumanBodyBones bone;
    public AvatarMask mask;
    public TextureFormat format;
    public UnityEngine.Rendering.ShaderPropertyType property;
#nullable enable
    public AnimationCurve? curve = AnimationCurve.Linear(0, 0, 1, 1);
#nullable restore
    public Tuning[] samples;
    public int[] numbers = { 42, -7, 0 };
    public byte[] octets = { 0, 10, 255 };
    #if HAS_MARKER && !TOO_NEW && EDITOR_VERSION_OK && UNITY_2022_3_OR_NEWER
    public int conditionalSecret;
    #endif
    #if UNITY_EDITOR
    public int editorCount;
    #endif
}
