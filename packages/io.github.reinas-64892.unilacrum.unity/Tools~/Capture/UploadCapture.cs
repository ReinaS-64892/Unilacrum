// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Threading.Tasks;
using UnityEngine;

namespace Unilacrum.VRChat
{
    public sealed class UploadCapture : IAvatarCapture
    {
        readonly global::AvatarCapture capture = new global::AvatarCapture();
        AvatarPackingCapture packing;

        public void Capture(GameObject processedAvatar, bool minimal)
        {
            string blueprint = processedAvatar.GetComponent<VRC.Core.PipelineManager>().blueprintId;
            if (!string.IsNullOrEmpty(blueprint))
            {
                packing = new AvatarPackingCapture(processedAvatar, blueprint);
                capture.Identify = packing.Identify;
            }
            capture.Capture(processedAvatar, "project",
                "Packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader", minimal);
        }

        public void OnAssetsImported(string[] paths)
        {
            capture.OnAssetsImported(paths);
            packing?.OnAssetsImported(paths);
        }

        public Task Save(string destination) =>
            capture.Save(destination, packing?.Finish());
    }
}
