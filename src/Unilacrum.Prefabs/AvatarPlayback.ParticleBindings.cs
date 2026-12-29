// SPDX-License-Identifier: AGPL-3.0-or-later
namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    // Only animatable particle properties use the particle player binding.
    // Keep unknown paths on the normal serialized-field route. These groups
    // can be checked with AnimationUtility.GetAnimatableBindings on a new
    // ParticleSystem, including the eight addressable emission bursts.
    static readonly HashSet<string> ParticleBindings = BuildParticleBindings();

    static HashSet<string> BuildParticleBindings()
    {
        var paths = new HashSet<string>(StringComparer.Ordinal) { "looping", "simulationSpeed", "startDelay" };
        void Module(string group, string values = "", string curves = "", string colors = "",
            string vectors = "", string range = "")
        {
            string prefix = group + "Module.";
            if (group != "Initial") paths.Add(prefix + "enabled");
            foreach (string name in Names(values)) paths.Add(prefix + name);
            foreach (string name in Names(curves))
            {
                paths.Add(prefix + name + ".scalar");
                paths.Add(prefix + name + ".minScalar");
            }
            foreach (string name in Names(colors))
                foreach (char channel in "rgba")
                {
                    paths.Add(prefix + name + ".maxColor." + channel);
                    paths.Add(prefix + name + ".minColor." + channel);
                }
            foreach (string name in Names(vectors))
                foreach (char axis in "xyz") paths.Add(prefix + name + "." + axis);
            if (range.Length > 0)
                foreach (char axis in "xy") paths.Add(prefix + range + "." + axis);
        }
        static string[] Names(string names) => names.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        Module("Initial", "randomizeRotationDirection",
            "startLifetime startSpeed startSize startSizeY startSizeZ startRotationX startRotationY startRotation gravityModifier",
            "startColor", "customEmitterVelocity");
        Module("Emission", "m_BurstCount", "rateOverTime rateOverDistance");
        for (int i = 0; i < 8; i++)
            foreach (string property in Names("time cycleCount repeatInterval probability countCurve.scalar countCurve.minScalar"))
                paths.Add($"EmissionModule.m_Bursts.Array.data[{i}]." + property);
        Module("Shape", "radius.value radius.spread radiusThickness angle length arc.value arc.spread " +
            "m_MeshMaterialIndex m_MeshNormalOffset alignToDirection randomDirectionAmount sphericalDirectionAmount " +
            "randomPositionAmount m_UseMeshMaterialIndex m_UseMeshColors m_MeshSpawn.value m_MeshSpawn.spread m_TextureClipThreshold",
            "radius.speed arc.speed m_MeshSpawn.speed", vectors: "boxThickness m_Position m_Rotation m_Scale");
        Module("Velocity", curves: "x y z orbitalX orbitalY orbitalZ orbitalOffsetX orbitalOffsetY orbitalOffsetZ radial speedModifier");
        Module("ClampVelocity", "dampen", "x y z magnitude drag");
        Module("InheritVelocity", curves: "m_Curve");
        Module("LifetimeByEmitterSpeed", curves: "m_Curve", range: "m_Range");
        Module("Force", "randomizePerFrame", "x y z");
        Module("Color", colors: "gradient");
        Module("ColorBySpeed", colors: "gradient", range: "range");
        Module("Size", curves: "curve y z");
        Module("SizeBySpeed", curves: "curve y z", range: "range");
        Module("Rotation", curves: "x y curve");
        Module("RotationBySpeed", curves: "x y curve", range: "range");
        Module("ExternalForces", curves: "multiplierCurve");
        Module("Noise", "frequency damping octaveMultiplier octaveScale",
            "strength strengthY strengthZ scrollSpeed remap remapY remapZ positionAmount rotationAmount sizeAmount");
        Module("Collision", "minKillSpeed maxKillSpeed collidesWithDynamic radiusScale colliderForce",
            "m_Dampen m_Bounce m_EnergyLossOnCollision");
        Module("Trigger", "radiusScale");
        Module("UV", "fps", "frameOverTime startFrame", range: "speedRange");
        Module("Lights", "ratio randomDistribution useParticleColor sizeAffectsRange alphaAffectsIntensity",
            "rangeCurve intensityCurve");
        Module("Trail", "ratio minVertexDistance dieWithParticles sizeAffectsWidth sizeAffectsLifetime inheritParticleColor shadowBias",
            "lifetime widthOverTrail", "colorOverLifetime colorOverTrail", range: "textureScale");
        Module("CustomData", curves: "vector0_0 vector0_1 vector0_2 vector0_3 vector1_0 vector1_1 vector1_2 vector1_3",
            colors: "color0 color1");
        return paths;
    }
}
