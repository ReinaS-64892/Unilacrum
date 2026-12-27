// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace Demo
{
    public enum Mode { Small, Large }
    [Serializable] public struct Tuning { public float scale; public Mode mode; }
    public abstract class PluginBase : MonoBehaviour
    {
        [SerializeField] private int inheritedSecret = 5;
        [NonSerialized] public string excluded;
    }

    public sealed class PluginLamp : PluginBase
    {
        [SerializeField, FormerlySerializedAs("oldSecret")] private float powerSecret = 3;
        public List<Tuning> options;
        public Transform target;
        public Vector3 offset;
    }

    public sealed class OtherLamp : MonoBehaviour { public Color tint; }
}
