// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class ParticleSample
{
    public static void Create(Transform root, SkinnedMeshRenderer skin, Texture2D image)
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/AvatarParticles.shader");
        if (!shader) shader = AssetDatabase.LoadAssetAtPath<Shader>(
            "Packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader");
        if (!shader) throw new InvalidDataException("Missing the particle sample shader.");
        var material = new Material(shader) { name = "Sheet", renderQueue = 3001 };
        material.SetTexture("_MainTex", image);
        material.SetFloat("_ColorMode", 4);
        if (HumanoidSample.UseLayers)
        {
            // A disabled camera fade can leave a reciprocal of zero. The SDK
            // retains the saved value when this shader is exported unchanged.
            using var saved = new SerializedObject(material);
            using var colors = saved.FindProperty("m_SavedProperties.m_Colors");
            int index = colors.arraySize++;
            using var pair = colors.GetArrayElementAtIndex(index);
            using var name = pair.FindPropertyRelative("first");
            using var value = pair.FindPropertyRelative("second");
            name.stringValue = "_CameraFadeParams";
            value.colorValue = new Color(0, float.PositiveInfinity, 0, 0);
            saved.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.CreateAsset(material, "Assets/Sheet.mat");
        ParticleSystem Effect(Transform parent, string name)
        {
            var obj = new GameObject(name);
            obj.transform.SetParent(parent, false);
            var effect = obj.AddComponent<ParticleSystem>();
            effect.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var renderer = obj.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            renderer.probeAnchor = skin.rootBone;
            return effect;
        }
        var ps = Effect(root, "Effect");
        var custom = ps.customData;
        custom.enabled = true;
        custom.SetMode(ParticleSystemCustomData.Custom1, ParticleSystemCustomDataMode.Vector);
        custom.SetVectorComponentCount(ParticleSystemCustomData.Custom1, 4);
        custom.SetVector(ParticleSystemCustomData.Custom1, 3, new ParticleSystem.MinMaxCurve(.875f));
        custom.SetMode(ParticleSystemCustomData.Custom2, ParticleSystemCustomDataMode.Color);
        custom.SetColor(ParticleSystemCustomData.Custom2, new ParticleSystem.MinMaxGradient(Color.cyan));
        var lights = ps.lights;
        lights.light = root.Find("Monitor").GetComponent<Light>();
        var main = ps.main;
        main.startLifetime = 2;
        main.startSpeed = new ParticleSystem.MinMaxCurve(.25f, .75f);
        main.startSize = .125f;
        main.maxParticles = 32;
        main.simulationSpace = ParticleSystemSimulationSpace.Custom;
        main.customSimulationSpace = skin.rootBone;
        ps.randomSeed = 1234;
        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.SkinnedMeshRenderer;
        shape.skinnedMeshRenderer = skin;
        var emission = ps.emission;
        emission.enabled = true;
        emission.rateOverTime = 8;
        emission.SetBursts(new[] { new ParticleSystem.Burst(.25f, 3, 3) });
        var uv = ps.textureSheetAnimation;
        uv.enabled = true;
        uv.numTilesX = 2;
        uv.numTilesY = 2;
        var overLifetime = ps.colorOverLifetime;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.cyan, 0), new GradientColorKey(Color.red, 1) },
            new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
        overLifetime.enabled = true;
        overLifetime.color = gradient;
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Linear(0, 1, 1, .5f));
        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        renderer.sortingOrder = 7;
        renderer.pivot = Vector3.up * .25f;
        renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream> {
            ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV
        });

        var spark = Effect(ps.transform, "Sparks");
        var sparkMain = spark.main;
        sparkMain.playOnAwake = false;
        sparkMain.loop = false;
        var sparkRenderer = spark.GetComponent<ParticleSystemRenderer>();
        sparkRenderer.renderMode = ParticleSystemRenderMode.Mesh;
        sparkRenderer.mesh = skin.sharedMesh;
        var children = ps.subEmitters;
        children.enabled = true;
        children.AddSubEmitter(spark, ParticleSystemSubEmitterType.Death, ParticleSystemSubEmitterProperties.InheritColor);
    }

    public static void Verify(GameObject instance, SkinnedMeshRenderer skin)
    {
        var ps = instance.transform.Find("Effect").GetComponent<ParticleSystem>();
        if (!ps.lights.light || ps.lights.light != instance.transform.Find("Monitor").GetComponent<Light>())
            throw new InvalidDataException("Missing particle light reference.");
        var spark = ps.transform.Find("Sparks").GetComponent<ParticleSystem>();
        var renderer = ps.GetComponent<ParticleSystemRenderer>();
        var second = spark.GetComponent<ParticleSystemRenderer>();
        var shared = renderer.sharedMaterial;
        if (!shared || second.sharedMaterial != shared || !renderer.enabled ||
            renderer.probeAnchor != skin.rootBone || renderer.sortingOrder != 7 || renderer.pivot != Vector3.up * .25f ||
            second.renderMode != ParticleSystemRenderMode.Mesh || second.mesh != skin.sharedMesh || second.mesh.vertexCount != 3 ||
            HumanoidSample.UseLayers && (shared.shader.name != "Unilacrum/AvatarParticles" || shared.renderQueue != 3001))
            throw new InvalidDataException("Incorrect particle renderer, mesh or material.");
        var image = VerifyHumanoid.ReadTexture(shared, "_MainTex").Image;
        if (!image || image != VerifyHumanoid.ReadTexture(skin.sharedMaterial, "_MainTex").Image)
            throw new InvalidDataException("Missing shared particle texture.");
        if (HumanoidSample.UseLayers)
        {
            using var saved = new SerializedObject(shared);
            using var floats = saved.FindProperty("m_SavedProperties.m_Floats");
            using var colors = saved.FindProperty("m_SavedProperties.m_Colors");
            bool colorMode = false, savedFade = false;
            for (int i = 0; i < floats.arraySize; i++)
            {
                using var pair = floats.GetArrayElementAtIndex(i);
                using var name = pair.FindPropertyRelative("first");
                using var value = pair.FindPropertyRelative("second");
                if (name.stringValue == "_ColorMode") colorMode = value.floatValue == 4;
            }
            for (int i = 0; i < colors.arraySize; i++)
            {
                using var pair = colors.GetArrayElementAtIndex(i);
                using var name = pair.FindPropertyRelative("first");
                if (name.stringValue != "_CameraFadeParams") continue;
                using var value = pair.FindPropertyRelative("second");
                var fade = value.colorValue;
                savedFade = fade.r == 0 && float.IsPositiveInfinity(fade.g) && fade.b == 0 && fade.a == 0;
            }
            if (!colorMode || !savedFade) throw new InvalidDataException("Incorrect saved particle properties.");
        }
        var custom = ps.customData;
        if (!custom.enabled || custom.GetMode(ParticleSystemCustomData.Custom1) != ParticleSystemCustomDataMode.Vector ||
            custom.GetVectorComponentCount(ParticleSystemCustomData.Custom1) != 4 ||
            custom.GetVector(ParticleSystemCustomData.Custom1, 3).constant != .875f ||
            custom.GetMode(ParticleSystemCustomData.Custom2) != ParticleSystemCustomDataMode.Color ||
            custom.GetColor(ParticleSystemCustomData.Custom2).color != Color.cyan)
            throw new InvalidDataException("Incorrect particle custom data.");
        var streams = new List<ParticleSystemVertexStream>();
        renderer.GetActiveVertexStreams(streams);
        if (!streams.SequenceEqual(new[] {
            ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV }))
            throw new InvalidDataException("Incorrect particle vertex streams.");
        var main = ps.main;
        if (main.startLifetime.constant != 2 || main.startSpeed.constantMin != .25f || main.startSpeed.constantMax != .75f ||
            main.startSize.constant != .125f || main.maxParticles != 32 || main.customSimulationSpace != skin.rootBone ||
            main.simulationSpace != ParticleSystemSimulationSpace.Custom || ps.randomSeed != 1234 ||
            !ps.shape.enabled || ps.shape.skinnedMeshRenderer != skin || !ps.textureSheetAnimation.enabled ||
            ps.textureSheetAnimation.numTilesX != 2 || ps.textureSheetAnimation.numTilesY != 2)
            throw new InvalidDataException("Incorrect particle parameters, shape or texture sheet.");
        if (ps.subEmitters.subEmittersCount != 1 || ps.subEmitters.GetSubEmitterSystem(0) != spark ||
            ps.subEmitters.GetSubEmitterType(0) != ParticleSystemSubEmitterType.Death ||
            !ps.emission.enabled || ps.emission.rateOverTime.constant != 8 || ps.emission.burstCount != 1 ||
            ps.emission.GetBurst(0).time != .25f || ps.emission.GetBurst(0).count.constantMax != 3)
            throw new InvalidDataException("Incorrect particle bursts or sub-emitters.");
        if (!ps.sizeOverLifetime.enabled || ps.sizeOverLifetime.size.Evaluate(.5f) != .75f ||
            !ps.colorOverLifetime.enabled || ps.colorOverLifetime.color.Evaluate(0) != Color.cyan ||
            ps.colorOverLifetime.color.Evaluate(1) != new Color(1, 0, 0, 0))
            throw new InvalidDataException("Incorrect particle curves or gradients.");
        ps.Simulate(.5f, true, true, false);
        var particles = new ParticleSystem.Particle[main.maxParticles];
        int alive = ps.GetParticles(particles);
        if (alive < 6 || !particles.Take(alive).Any(p => p.GetCurrentSize(ps) < .125f && p.GetCurrentColor(ps).a < 255))
            throw new InvalidDataException($"Expected live particles with decreasing size and alpha, found {alive}.");
        Debug.Log($"HUMANOID_PARTICLES_OK alive={alive}");
    }
}
