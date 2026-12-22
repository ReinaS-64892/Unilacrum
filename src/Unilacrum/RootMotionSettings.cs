using System.IO;
using Settings = Unilacrum.Wire.Animation.Types.RootSettings;

namespace Unilacrum
{
    /// <summary>Per-clip root projection settings. Rotation offset is in degrees.</summary>
    public sealed class RootMotionSettings
    {
        public static RootMotionSettings Default { get; } = new RootMotionSettings();
        public bool LockRootRotation { get; }
        public bool LockRootHeightY { get; }
        public bool LockRootPositionXZ { get; }
        public bool KeepOriginalOrientation { get; }
        public bool KeepOriginalPositionY { get; }
        public bool KeepOriginalPositionXZ { get; }
        public float RotationOffset { get; }
        public float HeightOffset { get; }

        public RootMotionSettings(bool lockRootRotation = false, bool lockRootHeightY = false,
            bool lockRootPositionXZ = false, bool keepOriginalOrientation = false,
            bool keepOriginalPositionY = true, bool keepOriginalPositionXZ = false,
            float rotationOffset = 0, float heightOffset = 0)
        {
            if (!float.IsFinite(rotationOffset) || !float.IsFinite(heightOffset))
                throw new InvalidDataException("Invalid root motion offset.");
            LockRootRotation = lockRootRotation;
            LockRootHeightY = lockRootHeightY;
            LockRootPositionXZ = lockRootPositionXZ;
            KeepOriginalOrientation = keepOriginalOrientation;
            KeepOriginalPositionY = keepOriginalPositionY;
            KeepOriginalPositionXZ = keepOriginalPositionXZ;
            RotationOffset = rotationOffset;
            HeightOffset = heightOffset;
        }

        internal bool IsDefault => !LockRootRotation && !LockRootHeightY && !LockRootPositionXZ &&
            !KeepOriginalOrientation && KeepOriginalPositionY && !KeepOriginalPositionXZ &&
            RotationOffset == 0 && HeightOffset == 0;

        internal Settings? ToWire() => IsDefault ? null : new Settings
        {
            LockRootRotation = LockRootRotation, LockRootHeightY = LockRootHeightY,
            LockRootPositionXz = LockRootPositionXZ, KeepOriginalOrientation = KeepOriginalOrientation,
            KeepOriginalPositionY = KeepOriginalPositionY, KeepOriginalPositionXz = KeepOriginalPositionXZ,
            RotationOffset = RotationOffset, HeightOffset = HeightOffset
        };

        internal static RootMotionSettings FromWire(Settings? s) => s == null ? Default :
            new RootMotionSettings(s.LockRootRotation, s.LockRootHeightY, s.LockRootPositionXz,
                s.KeepOriginalOrientation, s.KeepOriginalPositionY, s.KeepOriginalPositionXz,
                s.RotationOffset, s.HeightOffset);
    }
}
