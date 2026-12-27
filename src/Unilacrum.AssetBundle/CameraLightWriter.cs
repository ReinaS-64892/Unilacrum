// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO;

namespace Unilacrum.AssetBundle
{
    public static partial class PrefabBundleWriter
    {
        // Aligned single-byte flags occupy a full word. Camera and Light use
        // player defaults for settings that don't originate in the FBX.
        static void Camera(BinaryWriter w, long owner, SceneCamera lens)
        {
            Reference(w, owner);
            w.Write(1); // enabled
            w.Write(1); // skybox
            w.Write(49f / 255); w.Write(77f / 255); w.Write(121f / 255); w.Write(0f);
            w.Write(lens.Physical ? 2 : 1);
            w.Write((int)lens.GateFit);
            w.Write(200); w.Write(.005f); w.Write(16f); // ISO, shutter, aperture
            w.Write(lens.FocusDistance); w.Write(lens.FocalLength);
            w.Write(5); w.Write(2f); w.Write(11f); w.Write(.25f); w.Write(0f); // diaphragm
            w.Write(lens.SensorSize.X); w.Write(lens.SensorSize.Y);
            w.Write(lens.LensShift.X); w.Write(lens.LensShift.Y);
            w.Write(0f); w.Write(0f); w.Write(1f); w.Write(1f); // viewport
            w.Write(lens.NearClip); w.Write(lens.FarClip); w.Write(lens.FieldOfView);
            w.Write(lens.Orthographic ? 1 : 0); w.Write(lens.OrthographicSize);
            w.Write(0f); w.Write(-1); w.Write(-1); // depth, layers, rendering path
            Reference(w, 0);
            w.Write(0); w.Write(3); // display, both eyes
            w.Write(0x101); w.Write(1); // HDR, MSAA, occlusion
            w.Write(10f); w.Write(.022f);
        }

        static void Light(BinaryWriter w, long owner, SceneLight light)
        {
            Reference(w, owner);
            w.Write(1);
            int kind = light.Kind switch
            {
                SceneLightKind.Spot => 0, SceneLightKind.Directional => 1,
                SceneLightKind.Point => 2, SceneLightKind.Rectangle => 3,
                _ => throw new InvalidDataException("Unknown light type.")
            };
            w.Write(kind);
            w.Write(light.Color.X); w.Write(light.Color.Y); w.Write(light.Color.Z); w.Write(1f);
            w.Write(light.Intensity); w.Write(light.Range); w.Write(light.SpotAngle);
            w.Write(light.InnerSpotAngle); w.Write(10f); // inner angle and cookie size
            w.Write(light.HardShadows ? 1 : 0); w.Write(-1); w.Write(-1);
            w.Write(1f); w.Write(.05f); w.Write(.4f); w.Write(.2f);
            for (int i = 0; i < 16; i++) w.Write(i % 5 == 0 ? 1f : 0f);
            w.Write(0); // no shadow matrix override
            Reference(w, 0); w.Write(0); // cookie, halo
            w.Write(-1); w.Write(-1); w.Write(4); w.Write(2); w.Write(0); // unbaked
            Reference(w, 0); // flare
            w.Write(0); w.Write(-1); w.Write(1); w.Write(4); w.Write(0);
            w.Write(1f); w.Write(1f); w.Write(1f); w.Write(6570f); w.Write(0);
            w.Write(0L); w.Write(0L); w.Write(0x100); // default bounds, frustum culling
            w.Write(1); // FBX importer retains the default light unit for all types.
            w.Write(1f); w.Write(1);
        }
    }
}
