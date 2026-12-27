// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Unilacrum;
using F = Unilacrum.SnapshotField;

public sealed partial class AvatarPlaybackCapture
{
    ObjectSnapshot Controller(AnimatorController controller, string key)
    {
        var parameters = controller.parameters.Select(p => Row("Parameter",
            Text("name", p.name), Number("type", (int)p.type), Float("float", p.defaultFloat),
            Number("int", p.defaultInt), Flag("bool", p.defaultBool)));
        return new ObjectSnapshot(key, "AnimatorController", new[] {
            Text("name", controller.name), Items("parameters", "Parameter", parameters),
            Items("layers", "Layer", controller.layers.Select(Layer)),
            // Unlike the set of reachable assets, this table includes repeated motions.
            Items("clips", "PPtr<AnimationClip>", controller.animationClips.Select(c => Ref("data", "AnimationClip", c)))
        });
    }

    F Layer(AnimatorControllerLayer layer)
    {
        if (layer.syncedLayerIndex >= 0) throw new NotSupportedException("Synchronized layers are unsupported.");
        var machines = new List<(AnimatorStateMachine value, int parent, string path)>();
        var states = new List<(AnimatorState value, int machine)>();
        var machineIds = new Dictionary<AnimatorStateMachine, int>();
        var stateIds = new Dictionary<AnimatorState, int>();
        void Visit(AnimatorStateMachine machine, int parent, string path)
        {
            if (!machine || machineIds.ContainsKey(machine)) throw new InvalidDataException("Invalid state machine tree.");
            int index = machines.Count;
            machineIds.Add(machine, index);
            machines.Add((machine, parent, path));
            foreach (var child in machine.states)
            {
                stateIds.Add(child.state, states.Count);
                states.Add((child.state, index));
            }
            foreach (var child in machine.stateMachines)
                Visit(child.stateMachine, index, path + "." + child.stateMachine.name);
        }
        Visit(layer.stateMachine, -1, layer.name);

        F BehaviourList(StateMachineBehaviour[] items) => Items("behaviours", "PPtr<StateMachineBehaviour>",
            items.Select(b => b ? Ref("data", "StateMachineBehaviour", b) :
                throw new InvalidDataException("Missing state behaviour.")));

        F Transitions(string name, IEnumerable<AnimatorTransitionBase> source)
        {
            var enabled = source.Where(t => t && !t.mute).ToArray();
            bool solo = enabled.Any(t => t.solo);
            F Transition(AnimatorTransitionBase t)
            {
                var state = t as AnimatorStateTransition;
                string kind = t.isExit ? "exit" : t.destinationState ? "state" : "entry";
                int destination = t.isExit ? -1 : t.destinationState ? stateIds[t.destinationState] :
                    machineIds[t.destinationStateMachine];
                return Row("Transition", Text("name", t.name), Text("kind", kind), Number("target", destination),
                    Float("duration", state ? state.duration : 0), Float("offset", state ? state.offset : 0),
                    Float("exitTime", state ? state.exitTime : 0), Flag("hasExitTime", state && state.hasExitTime),
                    Flag("fixedDuration", state && state.hasFixedDuration),
                    Number("interruption", state ? (int)state.interruptionSource : 0),
                    Flag("ordered", state && state.orderedInterruption), Flag("self", state && state.canTransitionToSelf),
                    Items("conditions", "Condition", t.conditions.Select(c => Row("Condition", Number("mode", (int)c.mode),
                        Text("parameter", c.parameter), Float("threshold", c.threshold)))));
            }
            return Items(name, "Transition", enabled.Where(t => (!solo || t.solo) &&
                (t.isExit || t.destinationState || t.destinationStateMachine)).Select(Transition));
        }

        F Machine((AnimatorStateMachine value, int parent, string path) entry)
        {
            var machine = entry.value;
            return Row("Machine", Text("path", entry.path), Number("parent", entry.parent),
                Number("default", machine.defaultState ? stateIds[machine.defaultState] : -1),
                Transitions("entry", machine.entryTransitions), Transitions("any", machine.anyStateTransitions),
                Transitions("exit", entry.parent < 0 ? Array.Empty<AnimatorTransition>() :
                    machines[entry.parent].value.GetStateMachineTransitions(machine)), BehaviourList(machine.behaviours));
        }

        F State((AnimatorState value, int machine) entry)
        {
            var state = entry.value;
            return Row("State", Text("name", state.name), Number("machine", entry.machine), Text("tag", state.tag),
                Float("speed", state.speed), Float("cycle", state.cycleOffset), Flag("mirror", state.mirror),
                Flag("ik", state.iKOnFeet), Flag("writeDefault", state.writeDefaultValues),
                Text("speedParam", state.speedParameterActive ? state.speedParameter : ""),
                Text("timeParam", state.timeParameterActive ? state.timeParameter : ""),
                Text("mirrorParam", state.mirrorParameterActive ? state.mirrorParameter : ""),
                Text("cycleParam", state.cycleOffsetParameterActive ? state.cycleOffsetParameter : ""),
                Flag("loop", !state.motion || state.motion.isLooping), Motions(state.motion),
                Transitions("transitions", state.transitions), BehaviourList(state.behaviours));
        }

        return Row("Layer", Text("name", layer.name), Float("weight", layer.defaultWeight),
            Number("mode", (int)layer.blendingMode), Flag("ik", layer.iKPass), Ref("mask", "AvatarMask", layer.avatarMask),
            Items("machines", "Machine", machines.Select(Machine)), Items("states", "State", states.Select(State)));
    }

    F Motions(Motion rootMotion)
    {
        var nodes = new List<F>();
        var stack = new HashSet<Motion>();
        int Visit(Motion motion, float speed, float cycle, bool mirror)
        {
            if (!motion) return -1;
            if (!stack.Add(motion)) throw new InvalidDataException("Cyclic blend tree.");
            int index = nodes.Count;
            nodes.Add(null);
            var tree = motion as BlendTree;
            bool normalized = false;
            if (tree && tree.blendType == BlendTreeType.Direct)
            {
                using var serialized = new SerializedObject(tree);
                using var value = serialized.FindProperty("m_NormalizedBlendValues");
                normalized = value != null && value.boolValue;
            }
            var children = tree ? tree.children : Array.Empty<ChildMotion>();
            nodes[index] = Row("Motion", Ref("clip", "AnimationClip", motion as AnimationClip),
                Number("type", tree ? (int)tree.blendType : -1), Text("x", tree ? tree.blendParameter : ""),
                Text("y", tree ? tree.blendParameterY : ""), Flag("normalized", normalized), Float("speed", speed),
                Float("cycle", cycle), Flag("mirror", mirror), Items("children", "Child", children.Select(c =>
                    Row("Child", Number("index", Visit(c.motion, c.timeScale, c.cycleOffset, c.mirror)),
                        Float("threshold", c.threshold), Float("x", c.position.x), Float("y", c.position.y),
                        Text("parameter", c.directBlendParameter)))));
            stack.Remove(motion);
            return index;
        }
        Visit(rootMotion, 1, 0, false);
        return Items("motions", "Motion", nodes);
    }
}
