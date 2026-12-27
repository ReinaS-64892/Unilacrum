// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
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
        public bool Mirror { get; }
        public bool HeightFromFeet { get; }

        public RootMotionSettings(bool lockRootRotation = false, bool lockRootHeightY = false,
            bool lockRootPositionXZ = false, bool keepOriginalOrientation = false,
            bool keepOriginalPositionY = true, bool keepOriginalPositionXZ = false,
            float rotationOffset = 0, float heightOffset = 0)
            : this(lockRootRotation, lockRootHeightY, lockRootPositionXZ, keepOriginalOrientation,
                keepOriginalPositionY, keepOriginalPositionXZ, rotationOffset, heightOffset, false, false) { }

        public RootMotionSettings(bool lockRootRotation, bool lockRootHeightY,
            bool lockRootPositionXZ, bool keepOriginalOrientation, bool keepOriginalPositionY,
            bool keepOriginalPositionXZ, float rotationOffset, float heightOffset, bool mirror, bool heightFromFeet)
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
            Mirror = mirror;
            HeightFromFeet = heightFromFeet;
        }

        internal bool IsDefault => !LockRootRotation && !LockRootHeightY && !LockRootPositionXZ &&
            !KeepOriginalOrientation && KeepOriginalPositionY && !KeepOriginalPositionXZ &&
            RotationOffset == 0 && HeightOffset == 0 && !Mirror && !HeightFromFeet;

        internal Settings? ToWire() => IsDefault ? null : new Settings
        {
            LockRootRotation = LockRootRotation, LockRootHeightY = LockRootHeightY,
            LockRootPositionXz = LockRootPositionXZ, KeepOriginalOrientation = KeepOriginalOrientation,
            KeepOriginalPositionY = KeepOriginalPositionY, KeepOriginalPositionXz = KeepOriginalPositionXZ,
            RotationOffset = RotationOffset, HeightOffset = HeightOffset, Mirror = Mirror, HeightFromFeet = HeightFromFeet
        };

        internal static RootMotionSettings FromWire(Settings? s) => s == null ? Default :
            new RootMotionSettings(s.LockRootRotation, s.LockRootHeightY, s.LockRootPositionXz,
                s.KeepOriginalOrientation, s.KeepOriginalPositionY, s.KeepOriginalPositionXz,
                s.RotationOffset, s.HeightOffset, s.Mirror, s.HeightFromFeet);
    }
}
