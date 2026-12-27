// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System.Threading.Tasks;
using UnityEngine;

namespace Unilacrum.VRChat
{
    // Implemented by our on-demand Editor adapter. No Unilacrum runtime or
    // serialization dependencies have to be imported into the Unity project.
    public interface IAvatarCapture
    {
        void Capture(GameObject processedAvatar, bool minimal);
        void OnAssetsImported(string[] paths);
        Task Save(string destination);
    }
}
#endif
