// SPDX-License-Identifier: AGPL-3.0-or-later
using F = Unilacrum.SnapshotField;
using V = Unilacrum.ComponentValue;
using Kind = Unilacrum.Yaml.Wire.Node.KindOneofCase;

namespace Unilacrum.Prefabs;

internal sealed partial class AvatarPlayback
{
    ObjectSnapshot Controller(Entry controller, string key)
    {
        var fields = controller.Fields;
        var parameters = List(fields, "m_AnimatorParameters").Select(p => Row("Parameter",
            Text("name", Str(p, "m_Name")), Number("type", Int(p, "m_Type")), Float("float", Num(p, "m_DefaultFloat")),
            Number("int", Int(p, "m_DefaultInt")), Flag("bool", Bool(p, "m_DefaultBool"))));
        // Every leaf contributes to this list, even if two states share an asset.
        var clips = new List<F>();
        var layers = List(fields, "m_AnimatorLayers").Select(v => Layer(v, controller.Id.Guid, clips)).ToArray();
        return new ObjectSnapshot(key, controller.Type, [
            Text("name", Str(fields, "m_Name")), Items("parameters", "Parameter", parameters),
            Items("layers", "Layer", layers), Items("clips", "PPtr<AnimationClip>", clips)]);
    }

    static Id Target(Entry entry, string field) => Pointer(Field(entry.Fields, field), entry.Id.Guid);

    internal Action<string>? WarnMissingBehaviour { get; init; }

    F BehaviourLinks(IEnumerable<Id> ids)
    {
        IEnumerable<F> Links()
        {
            foreach (var id in ids)
            {
                if (id.Local == 0)
                {
                    if (WarnMissingBehaviour == null) throw new InvalidDataException("Missing state behaviour.");
                    WarnMissingBehaviour("Skipping a null StateMachineBehaviour slot.");
                    continue;
                }
                // Prepared SDK and tool behaviours have their own editor adapters.
                // Keep decoding errors on recognized scripts visible.
                if (WarnMissingBehaviour != null && !keys.ContainsKey(id) &&
                    Read(id) is { Type: "MonoBehaviour" } behaviour &&
                    Script(Field(behaviour.Fields, "m_Script")) == null)
                {
                    var script = Pointer(Field(behaviour.Fields, "m_Script"));
                    WarnMissingBehaviour($"Treating StateMachineBehaviour {id.Guid}:{id.Local} as missing " +
                        $"({ScriptIssue(script)}, script {script.Guid}:{script.Local}). Skipping this behaviour.");
                    continue;
                }
                yield return Ref("data", "StateMachineBehaviour", Asset(id, "StateMachineBehaviour"));
            }
        }
        return Items("behaviours", "PPtr<StateMachineBehaviour>", Links());
    }

    F Layer(V layer, string owner, List<F> clips)
    {
        if (Int(layer, "m_SyncedLayerIndex", -1) >= 0)
            throw new NotSupportedException("Synchronized layers are unsupported.");
        var machines = new List<(Entry Entry, int Parent, string Path)>();
        var states = new List<(Entry Entry, int Machine)>();
        var machineIds = new Dictionary<Id, int>();
        var stateIds = new Dictionary<Id, int>();
        var exits = new Dictionary<Id, V>();
        void Visit(Entry machine, int parent, string path, int level)
        {
            int index = machines.Count;
            if (level > 128 || !machineIds.TryAdd(machine.Id, index))
                throw new InvalidDataException("Invalid animator state machine tree.");
            machines.Add((machine, parent, path));
            foreach (var child in List(machine.Fields, "m_ChildStates"))
            {
                var state = Read(Pointer(child["m_State"], machine.Id.Guid), "AnimatorState");
                if (!stateIds.TryAdd(state.Id, states.Count)) throw new InvalidDataException("Repeated animator state.");
                states.Add((state, index));
            }
            // Unity writes an empty map as {}, and a nonempty one as a sequence
            // of {first: child machine, second: transitions} pairs on the parent.
            if (Field(machine.Fields, "m_StateMachineTransitions") is { } map)
            {
                if (map.Kind == Kind.Sequence)
                {
                    foreach (var pair in map.Items)
                        exits.Add(Pointer(pair["first"], machine.Id.Guid), pair["second"]);
                }
                else if (map.Kind != Kind.Mapping || map.Entries.Any())
                    throw new InvalidDataException("Invalid state machine transition list.");
            }
            foreach (var child in List(machine.Fields, "m_ChildStateMachines"))
            {
                var nested = Read(Pointer(child["m_StateMachine"], machine.Id.Guid), "AnimatorStateMachine");
                Visit(nested, index, path + "." + Str(nested.Fields, "m_Name"), level + 1);
            }
        }
        string name = Str(layer, "m_Name");
        var rootMachine = Read(Pointer(layer["m_StateMachine"], owner), "AnimatorStateMachine");
        Visit(rootMachine, -1, name, 0);

        F Behaviours(Entry entry) => BehaviourLinks(List(entry.Fields, "m_StateMachineBehaviours")
            .Select(v => Pointer(v, entry.Id.Guid)));

        F Transitions(string field, IEnumerable<V> refs, string guid, string type)
        {
            var enabled = refs.Select(v => Pointer(v, guid)).Where(id => id.Local != 0)
                .Select(id => Read(id, type)).Where(t => !Bool(t.Fields, "m_Mute")).ToArray();
            bool solo = enabled.Any(t => Bool(t.Fields, "m_Solo"));
            var rows = new List<F>();
            foreach (var transition in enabled)
            {
                var t = transition.Fields;
                if (solo && !Bool(t, "m_Solo")) continue;
                string kind;
                int index;
                if (Bool(t, "m_IsExit")) { kind = "exit"; index = -1; }
                else if (Target(transition, "m_DstState") is { Local: not 0 } state)
                {
                    kind = "state";
                    if (!stateIds.TryGetValue(state, out index)) throw new InvalidDataException("Unreachable transition state.");
                }
                else if (Target(transition, "m_DstStateMachine") is { Local: not 0 } machine)
                {
                    kind = "entry";
                    if (!machineIds.TryGetValue(machine, out index)) throw new InvalidDataException("Unreachable transition machine.");
                }
                else continue;
                var conditions = List(t, "m_Conditions").Select(c => Row("Condition",
                    Number("mode", Int(c, "m_ConditionMode")), Text("parameter", Str(c, "m_ConditionEvent")),
                    Float("threshold", Num(c, "m_EventTreshold", Num(c, "m_EventThreshold")))));
                rows.Add(Row("Transition", Text("name", Str(t, "m_Name")), Text("kind", kind), Number("target", index),
                    Float("duration", Num(t, "m_TransitionDuration")), Float("offset", Num(t, "m_TransitionOffset")),
                    Float("exitTime", Num(t, "m_ExitTime")), Flag("hasExitTime", Bool(t, "m_HasExitTime")),
                    Flag("fixedDuration", Bool(t, "m_HasFixedDuration")), Number("interruption", Int(t, "m_InterruptionSource")),
                    Flag("ordered", Bool(t, "m_OrderedInterruption")), Flag("self", Bool(t, "m_CanTransitionToSelf")),
                    Items("conditions", "Condition", conditions)));
            }
            return Items(field, "Transition", rows);
        }

        F Machine((Entry Entry, int Parent, string Path) m)
        {
            var entry = m.Entry;
            var initial = Target(entry, "m_DefaultState");
            int index = -1;
            if (initial.Local != 0 && !stateIds.TryGetValue(initial, out index))
                throw new InvalidDataException("Unreachable default animator state.");
            return Row("Machine", Text("path", m.Path), Number("parent", m.Parent), Number("default", index),
                Transitions("entry", List(entry.Fields, "m_EntryTransitions"), entry.Id.Guid, "AnimatorTransition"),
                Transitions("any", List(entry.Fields, "m_AnyStateTransitions"), entry.Id.Guid, "AnimatorStateTransition"),
                Transitions("exit", exits.TryGetValue(entry.Id, out var v) ? v.Items : [],
                    m.Parent < 0 ? entry.Id.Guid : machines[m.Parent].Entry.Id.Guid, "AnimatorTransition"), Behaviours(entry));
        }

        F State((Entry Entry, int Machine) s)
        {
            var v = s.Entry.Fields;
            string Parameter(string field) => Bool(v, field + "Active") ? Str(v, field) : "";
            var motions = Motions(MotionTarget(s.Entry.Id, Field(v, "m_Motion")), clips, out bool loop);
            return Row("State", Text("name", Str(v, "m_Name")), Number("machine", s.Machine), Text("tag", Str(v, "m_Tag")),
                Float("speed", Num(v, "m_Speed", 1)), Float("cycle", Num(v, "m_CycleOffset")), Flag("mirror", Bool(v, "m_Mirror")),
                Flag("ik", Bool(v, "m_IKOnFeet")), Flag("writeDefault", Bool(v, "m_WriteDefaultValues", true)),
                Text("speedParam", Parameter("m_SpeedParameter")), Text("timeParam", Parameter("m_TimeParameter")),
                Text("mirrorParam", Parameter("m_MirrorParameter")), Text("cycleParam", Parameter("m_CycleOffsetParameter")),
                Flag("loop", loop), motions,
                Transitions("transitions", List(v, "m_Transitions"), s.Entry.Id.Guid, "AnimatorStateTransition"), Behaviours(s.Entry));
        }

        return Row("Layer", Text("name", name), Text("rootMachineName", Str(rootMachine.Fields, "m_Name")),
            Float("weight", Num(layer, "m_DefaultWeight")),
            Number("mode", Int(layer, "m_BlendingMode")), Flag("ik", Bool(layer, "m_IKPass")),
            Ref("mask", "AvatarMask", Asset(Pointer(Field(layer, "m_Mask"), owner), "AvatarMask")),
            Items("machines", "Machine", machines.Select(Machine)), Items("states", "State", Prefetch(states, s => Target(s.Entry, "m_Motion")).Select(State)));
    }

    F Motions(Id rootMotion, List<F> clips, out bool loop)
    {
        var nodes = new List<F>();
        var stack = new HashSet<Id>();
        bool allLooping = true;
        int Visit(Id id, float speed, float cycle, bool mirror)
        {
            if (id.Local == 0) return -1;
            if (stack.Count >= 128 || !stack.Add(id)) throw new InvalidDataException("Invalid blend tree.");
            int index = nodes.Count;
            nodes.Add(null!);
            var children = new List<F>();
            string key = "", x = "", y = "";
            int type = -1;
            bool normalized = false;
            Entry? entry = keys.ContainsKey(id) ? null : ReadMotion(id);
            if (entry is { Type: "BlendTree" })
            {
                var tree = entry.Fields;
                type = Int(tree, "m_BlendType");
                x = Str(tree, "m_BlendParameter");
                y = Str(tree, "m_BlendParameterY");
                normalized = type == 4 && Bool(tree, "m_NormalizedBlendValues");
                foreach (var c in Prefetch(List(tree, "m_Childs"), child => Pointer(child["m_Motion"], id.Guid)))
                {
                    int child = Visit(MotionTarget(id, c["m_Motion"]), Num(c, "m_TimeScale", 1),
                        Num(c, "m_CycleOffset"), Bool(c, "m_Mirror"));
                    var p = c["m_Position"];
                    children.Add(Row("Child", Number("index", child), Float("threshold", Num(c, "m_Threshold")),
                        Float("x", Num(p, "x")), Float("y", Num(p, "y")), Text("parameter", Str(c, "m_DirectBlendParameter"))));
                }
            }
            else
            {
                key = Asset(id, "AnimationClip", entry);
                clips.Add(Ref("data", "AnimationClip", key));
                allLooping &= looping[id];
            }
            nodes[index] = Row("Motion", Ref("clip", "AnimationClip", key), Number("type", type),
                Text("x", x), Text("y", y), Flag("normalized", normalized), Float("speed", speed),
                Float("cycle", cycle), Flag("mirror", mirror), Items("children", "Child", children));
            stack.Remove(id);
            return index;
        }
        Visit(rootMotion, 1, 0, false);
        loop = allLooping;
        return Items("motions", "Motion", nodes);
    }
}
