// SPDX-License-Identifier: AGPL-3.0-or-later
using System;

namespace Unilacrum.AssetBundle
{
    internal sealed partial class TypeTree
    {
        void AnimatorController()
        {
            void UInt(string name) => Field("unsigned int", name, 4);
            void Int(string name) => Field("int", name, 4);
            void Float(string name) => Field("float", name, 4);
            void Bool(string name, int flags = 0) => Field("bool", name, 1, flags);
            void Offset(string name, string type, Action fields, int flags = 0, ushort version = 1, int size = -1) =>
                Field("OffsetPtr", name, size, flags, () => Field(type, "data", size, flags, fields, version));
            void Records(string name, string type, Action fields, int flags = Variable, ushort version = 1, int size = -1) =>
                MotionArray(name, () => Offset("data", type, fields, flags, version, size), flags, flags);
            void Conditions() => Records("m_ConditionConstantArray", "ConditionConstant", () =>
            {
                UInt("m_ConditionMode");
                UInt("m_EventID");
                Float("m_EventThreshold");
                Float("m_ExitTime");
            }, 0, size: 16);
            void Transition()
            {
                Conditions();
                UInt("m_DestinationState");
                UInt("m_FullPathID");
                UInt("m_ID");
                UInt("m_UserID");
                Float("m_TransitionDuration");
                Float("m_TransitionOffset");
                Float("m_ExitTime");
                Bool("m_HasExitTime");
                Bool("m_HasFixedDuration", Align);
                Int("m_InterruptionSource");
                Bool("m_OrderedInterruption");
                Bool("m_CanTransitionToSelf", Align);
            }
            void Motion()
            {
                UInt("m_BlendType");
                UInt("m_BlendEventID");
                UInt("m_BlendEventYID");
                MotionArray("m_ChildIndices", () => UInt("data"));
                Offset("m_Blend1dData", "Blend1dDataConstant", () =>
                    MotionArray("m_ChildThresholdArray", () => Float("data")));
                Offset("m_Blend2dData", "Blend2dDataConstant", () =>
                {
                    void V2() => MotionVector("data", 2, "Vector2f");
                    MotionArray("m_ChildPositionArray", V2);
                    MotionArray("m_ChildMagnitudeArray", () => Float("data"));
                    MotionArray("m_ChildPairVectorArray", V2);
                    MotionArray("m_ChildPairAvgMagInvArray", () => Float("data"));
                    MotionArray("m_ChildNeighborListArray", () => Field("MotionNeighborList", "data", -1, 0,
                        () => MotionArray("m_NeighborArray", () => UInt("data"))));
                });
                Offset("m_BlendDirectData", "BlendDirectDataConstant", () =>
                {
                    MotionArray("m_ChildBlendEventIDArray", () => UInt("data"));
                    Bool("m_NormalizedBlendValues", Align);
                }, Variable);
                UInt("m_ClipID");
                Float("m_Duration");
                Float("m_CycleOffset");
                Bool("m_Mirror", Align);
            }
            void State()
            {
                Records("m_TransitionConstantArray", "TransitionConstant", Transition);
                MotionArray("m_BlendTreeConstantIndexArray", () => Int("data"));
                Records("m_BlendTreeConstantArray", "BlendTreeConstant", () =>
                    Records("m_NodeArray", "BlendTreeNodeConstant", Motion, version: 2));
                foreach (string name in new[] { "m_NameID", "m_PathID", "m_FullPathID", "m_TagID",
                    "m_SpeedParamID", "m_MirrorParamID", "m_CycleOffsetParamID", "m_TimeParamID" }) UInt(name);
                Float("m_Speed");
                Float("m_CycleOffset");
                Bool("m_IKOnFeet");
                Bool("m_WriteDefaultValues");
                Bool("m_Loop");
                Bool("m_Mirror", Align);
            }
            void Machine()
            {
                Records("m_StateConstantArray", "StateConstant", State, version: 3);
                Records("m_AnyStateTransitionConstantArray", "TransitionConstant", Transition);
                Records("m_SelectorStateConstantArray", "SelectorStateConstant", () =>
                {
                    Records("m_TransitionConstantArray", "SelectorTransitionConstant", () =>
                    {
                        UInt("m_Destination");
                        Conditions();
                    }, 0);
                    UInt("m_FullPathID");
                    Bool("m_IsEntry", Align);
                });
                UInt("m_DefaultState");
                UInt("m_SynchronizedLayerCount");
            }
            void Layer()
            {
                UInt("m_StateMachineIndex");
                UInt("m_StateMachineSynchronizedLayerIndex");
                Field("HumanPoseMask", "m_BodyMask", 12, 0, () => { UInt("word0"); UInt("word1"); UInt("word2"); });
                Offset("m_SkeletonMask", "SkeletonMask", () =>
                    MotionArray("m_Data", () => Field("SkeletonMaskElement", "data", 8, 0, () =>
                    {
                        UInt("m_PathHash");
                        Float("m_Weight");
                    })));
                UInt("m_Binding");
                Int("(int&)m_LayerBlendingMode");
                Float("m_DefaultWeight");
                Bool("m_IKPass");
                Bool("m_SyncedLayerAffectsTiming", Align);
            }
            Text("m_Name", 0x84001);
            UInt("m_ControllerSize");
            Field("ControllerConstant", "m_Controller", -1, Variable, () =>
            {
                Records("m_LayerArray", "LayerConstant", Layer);
                Records("m_StateMachineArray", "StateMachineConstant", Machine);
                Offset("m_Values", "ValueArrayConstant", () =>
                    MotionArray("m_ValueArray", () => Field("ValueConstant", "data", 12, 0, () =>
                    {
                        UInt("m_ID");
                        UInt("m_Type");
                        UInt("m_Index");
                    })));
                Offset("m_DefaultValues", "ValueArray", () =>
                {
                    MotionArray("m_PositionValues", () => MotionVector("data", 3));
                    MotionArray("m_QuaternionValues", () => MotionVector("data", 4));
                    MotionArray("m_ScaleValues", () => MotionVector("data", 3));
                    MotionArray("m_FloatValues", () => Float("data"));
                    MotionArray("m_IntValues", () => Int("data"));
                    MotionArray("m_BoolValues", () => Bool("data"), Align, Align | Variable);
                }, Variable);
            });
            MotionArray("m_TOS", () => Field("pair", "data", -1, Variable, () =>
            {
                UInt("first");
                Text("second");
            }), Variable, Variable, "map");
            MotionArray("m_AnimationClips", () => Pointer("AnimationClip", "data"), Align, Variable);
            Field("StateMachineBehaviourVectorDescription", "m_StateMachineBehaviourVectorDescription", -1, Variable, () =>
            {
                MotionArray("m_StateMachineBehaviourRanges", () => Field("pair", "data", 16, 0, () =>
                {
                    Field("StateKey", "first", 8, 0, () => { UInt("m_StateID"); Int("m_LayerIndex"); });
                    Field("StateRange", "second", 8, 0, () => { UInt("m_StartIndex"); UInt("m_Count"); });
                }), type: "map");
                MotionArray("m_StateMachineBehaviourIndices", () => UInt("data"), Align, Variable);
            });
            MotionArray("m_StateMachineBehaviours", () => Pointer("MonoBehaviour", "data"), Align, Variable);
            Bool("m_MultiThreadedStateMachine", Align | 1);
        }
    }
}
