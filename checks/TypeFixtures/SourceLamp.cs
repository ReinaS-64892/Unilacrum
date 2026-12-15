using Demo;
using UnityEngine;

public sealed class SourceLamp : PluginBase
{
    [SerializeField] private string labelSecret = "private";
    [SerializeReference] private object payload;
    public PluginLamp other;
    public Tuning[] samples;
    #if UNITY_EDITOR
    public int editorCount;
    #endif
}
