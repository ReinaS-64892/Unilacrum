using Demo;
using UnityEngine;

public sealed class SourceLamp : PluginBase
{
    [SerializeField] private string labelSecret = "private";
    [SerializeReference] private object payload;
    public PluginLamp other;
    public Tuning[] samples;
    #if HAS_MARKER && !TOO_NEW && EDITOR_VERSION_OK && UNITY_2022_3_OR_NEWER
    public int conditionalSecret;
    #endif
    #if UNITY_EDITOR
    public int editorCount;
    #endif
}
