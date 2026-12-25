using System.Threading.Tasks;
using UnityEngine;

namespace Unilacrum.VRChat
{
    public sealed class UploadCapture : IAvatarCapture
    {
        readonly global::AvatarCapture capture = new global::AvatarCapture();

        public void Capture(GameObject processedAvatar) => capture.Capture(processedAvatar, "project",
            "Packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader");

        public void OnAssetsImported(string[] paths) => capture.OnAssetsImported(paths);

        public Task Save(string destination) => capture.Save(destination);
    }
}
