using System;
using System.IO;
using System.Numerics;

namespace Unilacrum
{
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
                !(fieldOfView > 0 && fieldOfView < 180) || !float.IsFinite(orthographicSize) || orthographicSize < 0 || !Positive(focalLength) ||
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
        public SceneCamera? Camera
        {
            get => Data.Camera is { } c ? new SceneCamera(c.Orthographic, c.Physical, c.NearClip, c.FarClip,
                c.FieldOfView, c.OrthographicSize, c.FocalLength, new Vector2(c.SensorWidth, c.SensorHeight),
                new Vector2(c.ShiftX, c.ShiftY), c.FocusDistance, (CameraGateFit)c.GateFit) : null;
            set => Data.Camera = value?.ToWire();
        }
    }
}
