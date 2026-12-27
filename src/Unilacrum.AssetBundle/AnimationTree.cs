// SPDX-License-Identifier: AGPL-3.0-or-later
using System;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        // The arrays inside the player constants are not all aligned like
        // ordinary managed arrays. Keep the container and Array flags separate.
        void MotionArray(string name, Action item, int layout = 0, int flags = 0, string type = "vector") =>
            Field(type, name, -1, flags, () => Items(0, item, layout));

        void MotionVector(string name, int length, string? type = null) =>
            Field(type ?? "float" + length, name, 4 * length, 0x200000, () =>
            {
                for (int i = 0; i < length; i++) Field("float", "xyzw"[i].ToString(), 4, 0x200000);
            });

        void AvatarMask()
        {
            Text("m_Name", 0x80001);
            MotionArray("m_Mask", () => Field("unsigned int", "data", 4), Align, Variable);
            MotionArray("m_Elements", () => Field("TransformMaskElement", "data", -1, Variable, () =>
            {
                Text("m_Path");
                Field("float", "m_Weight", 4);
            }), Align | Variable, Variable);
        }

        void AnimationClip()
        {
            Text("m_Name", 0x80001);
            Field("bool", "m_Legacy", 1);
            Field("bool", "m_Compressed", 1, 0x10);
            Field("bool", "m_UseHighQualityCurve", 1, Align | 0x10);
            // Non-legacy clips store their curves in the player clip. These
            // empty arrays still need the element descriptions in the tree.
            void Curves(string name, string type, Action fields, ushort version = 1) =>
                Field("vector", name, -1, Variable | 1,
                    () => Items(0, () => Field(type, "data", -1, Variable, fields, version), Variable | Align),
                    descendants: 1);
            void KeyCurve(int width)
            {
                void Value(string name)
                {
                    if (width == 1) Field("float", name, 4);
                    else MotionVector(name, width, width == 4 ? "Quaternionf" : "Vector3f");
                }
                Field("AnimationCurve", "curve", -1, Variable, () =>
                {
                    MotionArray("m_Curve", () => Field("Keyframe", "data", 8 + 20 * width, 0, () =>
                    {
                        Field("float", "time", 4);
                        Value("value");
                        Value("inSlope");
                        Value("outSlope");
                        Field("int", "weightedMode", 4);
                        Value("inWeight");
                        Value("outWeight");
                    }, 3), Align, Variable);
                    Field("int", "m_PreInfinity", 4);
                    Field("int", "m_PostInfinity", 4);
                    Field("int", "m_RotationOrder", 4);
                }, 2);
                if (width > 1) Text("path");
            }
            Curves("m_RotationCurves", "QuaternionCurve", () => KeyCurve(4));
            Curves("m_CompressedRotationCurves", "CompressedAnimationCurve", () =>
            {
                Text("m_Path");
                foreach (string name in new[] { "m_Times", "m_Values", "m_Slopes" })
                    Field("PackedBitVector", name, -1, Variable, () =>
                    {
                        Field("unsigned int", "m_NumItems", 4);
                        if (name == "m_Slopes")
                        {
                            Field("float", "m_Range", 4);
                            Field("float", "m_Start", 4);
                        }
                        MotionArray("m_Data", () => Field("UInt8", "data", 1), Align,
                            name == "m_Values" ? Variable | Align : Variable);
                        if (name != "m_Values") Field("UInt8", "m_BitSize", 1, Align);
                    });
                Field("int", "m_PreInfinity", 4);
                Field("int", "m_PostInfinity", 4);
            });
            foreach (string key in new[] { "m_EulerCurves", "m_PositionCurves", "m_ScaleCurves" })
                Curves(key, "Vector3Curve", () => KeyCurve(3));
            void Target()
            {
                Text("attribute");
                Text("path");
                Field("Type*", "classID", 4);
                Pointer("MonoScript", "script");
                Field("int", "flags", 4);
            }
            Curves("m_FloatCurves", "FloatCurve", () => { KeyCurve(1); Target(); }, 2);
            Curves("m_PPtrCurves", "PPtrCurve", () =>
            {
                MotionArray("curve", () => Field("PPtrKeyframe", "data", 16, 0, () =>
                {
                    Field("float", "time", 4);
                    Pointer("Object", "value");
                }), Align, Variable);
                Target();
            }, 2);
            Field("float", "m_SampleRate", 4);
            Field("int", "m_WrapMode", 4);
            Field("AABB", "m_Bounds", 24, 0, () =>
            {
                MotionVector("m_Center", 3, "Vector3f");
                MotionVector("m_Extent", 3, "Vector3f");
            });
            Field("unsigned int", "m_MuscleClipSize", 4);
            Field("ClipMuscleConstant", "m_MuscleClip", -1, Variable, MuscleClip, 3);
            Field("AnimationClipBindingConstant", "m_ClipBindingConstant", -1, Variable, () =>
            {
                MotionArray("genericBindings", () => Field("GenericBinding", "data", 28, Variable, () =>
                {
                    Field("unsigned int", "path", 4);
                    Field("unsigned int", "attribute", 4);
                    Pointer("Object", "script");
                    Field("int", "typeID", 4);
                    Field("UInt8", "customType", 1);
                    Field("UInt8", "isPPtrCurve", 1);
                    Field("UInt8", "isIntCurve", 1);
                    Field("UInt8", "isSerializeReferenceCurve", 1, Align);
                }, 2), Align | Variable, Variable);
                MotionArray("pptrCurveMapping", () => Pointer("Object", "data"), Align, Variable);
            });
            Field("bool", "m_HasGenericRootTransform", 1, 0x10);
            Field("bool", "m_HasMotionFloatCurves", 1, Align | 0x10);
            Curves("m_Events", "AnimationEvent", () =>
            {
                Field("float", "time", 4);
                Text("functionName");
                Text("data");
                Pointer("Object", "objectReferenceParameter");
                Field("float", "floatParameter", 4);
                Field("int", "intParameter", 4);
                Field("int", "messageOptions", 4);
            });
        }

        void MuscleClip()
        {
            void Xform(string name) => Field("xform", name, 40, 0, () =>
            {
                MotionVector("t", 3);
                MotionVector("q", 4);
                MotionVector("s", 3);
            });
            void Fixed(string name, Action item) => MotionArray(name, item, type: "staticvector");
            void DoFs() => Fixed("m_DoFArray", () => Field("float", "data", 4));
            Field("HumanPose", "m_DeltaPose", -1, 0, () =>
            {
                Xform("m_RootX");
                MotionVector("m_LookAtPosition", 3);
                MotionVector("m_LookAtWeight", 4);
                Fixed("m_GoalArray", () => Field("HumanGoal", "data", 64, 0, () =>
                {
                    Xform("m_X");
                    Field("float", "m_WeightT", 4);
                    Field("float", "m_WeightR", 4);
                    MotionVector("m_HintT", 3);
                    Field("float", "m_HintWeightT", 4);
                }));
                foreach (string name in new[] { "m_LeftHandPose", "m_RightHandPose" })
                    Field("HandPose", name, -1, 0, () =>
                    {
                        Xform("m_GrabX");
                        DoFs();
                        foreach (string key in new[] { "m_Override", "m_CloseOpen", "m_InOut", "m_Grab" })
                            Field("float", key, 4);
                    });
                DoFs();
                Fixed("m_TDoFArray", () => MotionVector("data", 3));
            }, 2);
            Xform("m_StartX");
            Xform("m_StopX");
            Xform("m_LeftFootStartX");
            Xform("m_RightFootStartX");
            MotionVector("m_AverageSpeed", 3);
            Field("OffsetPtr", "m_Clip", -1, 0, () => Field("Clip", "data", -1, 0, () =>
            {
                Field("StreamedClip", "m_StreamedClip", -1, 0, () =>
                {
                    MotionArray("data", () => Field("unsigned int", "data", 4));
                    Field("UInt16", "curveCount", 2);
                    Field("UInt16", "discreteCurveCount", 2);
                }, 2);
                Field("DenseClip", "m_DenseClip", -1, 0, () =>
                {
                    Field("int", "m_FrameCount", 4);
                    Field("unsigned int", "m_CurveCount", 4);
                    Field("float", "m_SampleRate", 4);
                    Field("float", "m_BeginTime", 4);
                    MotionArray("m_SampleArray", () => Field("float", "data", 4));
                });
                Field("ConstantClip", "m_ConstantClip", -1, 0, () =>
                    MotionArray("data", () => Field("float", "data", 4)));
            }));
            foreach (string name in new[] { "m_StartTime", "m_StopTime", "m_OrientationOffsetY", "m_Level",
                "m_CycleOffset", "m_AverageAngularSpeed" }) Field("float", name, 4);
            Fixed("m_IndexArray", () => Field("int", "data", 4));
            MotionArray("m_ValueArrayDelta", () => Field("ValueDelta", "data", 8, 0, () =>
            {
                Field("float", "m_Start", 4);
                Field("float", "m_Stop", 4);
            }));
            MotionArray("m_ValueArrayReferencePose", () => Field("float", "data", 4));
            foreach (string name in new[] { "m_Mirror", "m_LoopTime", "m_LoopBlend", "m_LoopBlendOrientation",
                "m_LoopBlendPositionY", "m_LoopBlendPositionXZ", "m_StartAtOrigin", "m_KeepOriginalOrientation",
                "m_KeepOriginalPositionY", "m_KeepOriginalPositionXZ" }) Field("bool", name, 1);
            Field("bool", "m_HeightFromFeet", 1, Align);
        }
    }
}
