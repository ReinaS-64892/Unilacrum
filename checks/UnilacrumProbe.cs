// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using UnityEngine;

// A project-local script unknown to the converter. Exercise both local and asset links.
public sealed class UnilacrumProbe : MonoBehaviour
{
    public string label;
    public int[] samples;
    public Transform anchor;
    public MeshRenderer target;
    public UnilacrumProbe other;
}
