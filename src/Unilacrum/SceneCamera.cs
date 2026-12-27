// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
    public sealed class SceneLookAt
    {
        public string TargetId { get; }
        public string UpId { get; }
        public float Roll { get; }

        public SceneLookAt(string targetId, string upId = "", float roll = 0)
        {
            if (string.IsNullOrWhiteSpace(targetId) || upId == null || !float.IsFinite(roll))
                throw new InvalidDataException("Invalid look-at constraint.");
            TargetId = targetId;
            UpId = upId;
            Roll = roll;
        }
    }

    public enum CameraGateFit { None, Vertical, Horizontal, Fill, Overscan, Stretch }

    public sealed class SceneCamera
    {
        public bool Orthographic { get; }
        public bool Physical { get; }
        public float NearClip { get; }
        public float FarClip { get; }
        public float FieldOfView { get; }
        public float OrthographicSize { get; }
        public float FocalLength { get; }
        public Vector2 SensorSize { get; }
        public Vector2 LensShift { get; }
        public float FocusDistance { get; }
        public CameraGateFit GateFit { get; }

        public SceneCamera(bool orthographic, bool physical, float nearClip, float farClip, float fieldOfView,
            float orthographicSize, float focalLength, Vector2 sensorSize, Vector2 lensShift,
            float focusDistance, CameraGateFit gateFit)
        {
            static bool Positive(float v) => float.IsFinite(v) && v > 0;
            if (!Enum.IsDefined(typeof(CameraGateFit), gateFit) || !float.IsFinite(nearClip) ||
                (!orthographic && nearClip <= 0) || !float.IsFinite(farClip) || farClip <= nearClip ||
                !(fieldOfView > 0 && fieldOfView < 180) || !float.IsFinite(orthographicSize) ||
                !float.IsFinite(focalLength) || (physical && focalLength <= 0) ||
                !Positive(sensorSize.X) || !Positive(sensorSize.Y) || !float.IsFinite(lensShift.X) ||
                !float.IsFinite(lensShift.Y) || !Positive(focusDistance) || (physical && orthographic))
                throw new InvalidDataException("Invalid camera parameters.");
            Orthographic = orthographic;
            Physical = physical;
            NearClip = nearClip;
            FarClip = farClip;
            FieldOfView = fieldOfView;
            OrthographicSize = orthographicSize;
            FocalLength = focalLength;
            SensorSize = sensorSize;
            LensShift = lensShift;
            FocusDistance = focusDistance;
            GateFit = gateFit;
        }

        internal Wire.Camera ToWire() => new Wire.Camera
        {
            Orthographic = Orthographic, Physical = Physical, NearClip = NearClip, FarClip = FarClip,
            FieldOfView = FieldOfView, OrthographicSize = OrthographicSize, FocalLength = FocalLength,
            SensorWidth = SensorSize.X, SensorHeight = SensorSize.Y, ShiftX = LensShift.X, ShiftY = LensShift.Y,
            FocusDistance = FocusDistance, GateFit = (uint)GateFit
        };
    }

    public sealed partial class SceneNode
    {
        public SceneLookAt? LookAt
        {
            get => Data.LookAt is { } c ? new SceneLookAt(c.TargetId, c.UpId, c.Roll) : null;
            set => Data.LookAt = value == null ? null : new Wire.LookAt
                { TargetId = value.TargetId, UpId = value.UpId, Roll = value.Roll };
        }

        public SceneCamera? Camera
        {
            get => Data.Camera is { } c ? new SceneCamera(c.Orthographic, c.Physical, c.NearClip, c.FarClip,
                c.FieldOfView, c.OrthographicSize, c.FocalLength, new Vector2(c.SensorWidth, c.SensorHeight),
                new Vector2(c.ShiftX, c.ShiftY), c.FocusDistance, (CameraGateFit)c.GateFit) : null;
            set => Data.Camera = value?.ToWire();
        }
    }
}
