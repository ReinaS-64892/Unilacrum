// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using N = System.Numerics;
using Object = UnityEngine.Object;

namespace Unilacrum.Editor
{
    /// <summary>Captures serialized fields, including fields hidden by the Inspector. Never follows references.</summary>
    public static class SerializedObjectCapture
    {
        /// <summary>Store both the editable rig description and the built Avatar for the player writer.</summary>
        public static void CaptureAvatar(SceneNode owner, Animator animator)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            var avatar = animator ? animator.avatar : null;
            if (!avatar || !avatar.isValid) throw new InvalidDataException("Missing or invalid Animator avatar.");
            var snapshot = Capture(avatar, "Animator.avatar",
                n => n is "m_Name" or "m_AvatarSize" or "m_Avatar" or "m_TOS" or "m_HumanDescription");
            bool cull = animator.cullingMode == AnimatorCullingMode.CullUpdateTransforms;
            if (avatar.isHuman)
            {
                static N.Vector3 V(Vector3 v) => new N.Vector3(v.x, v.y, v.z);
                var description = avatar.humanDescription;
                var bones = description.human.Select(b => new SceneHumanBone(b.boneName, b.humanName,
                    b.limit.useDefaultValues, V(b.limit.min), V(b.limit.max), V(b.limit.center), b.limit.axisLength));
                // The public SkeletonBone does not expose the parent name.
                var saved = snapshot["m_HumanDescription"]["m_Skeleton"].Children;
                if (saved.Count != description.skeleton.Length)
                    throw new InvalidDataException("Inconsistent skeleton in captured avatar.");
                var skeleton = description.skeleton.Select((b, i) =>
                {
                    if (saved[i]["m_Name"].GetValue<string>() != b.name)
                        throw new InvalidDataException("Inconsistent bone order in captured avatar.");
                    var r = b.rotation;
                    return new SceneSkeletonBone(b.name, V(b.position), new N.Quaternion(r.x, r.y, r.z, r.w),
                        V(b.scale), saved[i]["m_ParentName"].GetValue<string>());
                });
                owner.HumanoidAvatar = new SceneHumanoidAvatar(avatar.name, bones, skeleton,
                    description.upperArmTwist, description.lowerArmTwist, description.upperLegTwist,
                    description.lowerLegTwist, description.armStretch, description.legStretch,
                    description.feetSpacing, description.hasTranslationDoF, cull);
            }
            else if (owner.GenericAvatar == null)
                owner.GenericAvatar = new SceneGenericAvatar(avatar.name, cullUpdateTransforms: cull);
            owner.AddSnapshot(snapshot);
        }

        /// <summary>
        /// Capture the serialized data of a script, including hidden, inherited and private
        /// fields. Unity stores the owner, script identity and prefab links separately.
        /// Keep m_Enabled and the names of scriptable assets for the player header.
        /// Do not drop user fields prefixed with m_.
        /// </summary>
        public static ObjectSnapshot CaptureScript(Object source, string key,
            Func<Object, string> referenceKey = null, Func<string, bool> include = null,
            int maxFields = 500000)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (source is not (MonoBehaviour or ScriptableObject))
                throw new ArgumentException("Expected a MonoBehaviour or ScriptableObject.", nameof(source));
            return Capture(source, key, name => name is not (
                "m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
                "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or "m_Script" or
                "m_EditorClassIdentifier") && (name != "m_Name" || source is ScriptableObject) &&
                (include == null || include(name)), referenceKey, maxFields);
        }

        public static ObjectSnapshot Capture(Object source, string key,
            Func<string, bool> include = null, Func<Object, string> referenceKey = null,
            int maxFields = 500000)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            if (maxFields <= 0) throw new ArgumentOutOfRangeException(nameof(maxFields));
            using var serialized = new SerializedObject(source);
            using var iterator = serialized.GetIterator();
            var fields = new List<SnapshotField>();
            for (bool first = true; iterator.Next(first); first = false)
                if (include == null || include(iterator.name))
                    fields.Add(Read(iterator, referenceKey, ref maxFields, 1));
            var type = source.GetType();
            return new ObjectSnapshot(key, type.Name, fields, type.Namespace ?? "",
                type.Assembly.GetName().Name + ".dll", ScriptAssembly(source));
        }

        static string ScriptAssembly(Object source)
        {
            // Source scripts and asmdefs use the simple name. Imported
            // plug-ins retain the file extension. Keep Unity's own spelling.
            var script = source switch
            {
                MonoBehaviour behaviour => MonoScript.FromMonoBehaviour(behaviour),
                ScriptableObject asset => MonoScript.FromScriptableObject(asset),
                _ => null
            };
            if (!script) return "";
            using var serialized = new SerializedObject(script);
            using var name = serialized.FindProperty("m_AssemblyName");
            return name?.stringValue ?? "";
        }

        /// <summary>Capture one subtree without traversing its siblings or following object references.</summary>
        public static SnapshotField CaptureProperty(SerializedProperty property,
            Func<Object, string> referenceKey = null, int maxFields = 500000)
        {
            if (property == null) throw new ArgumentNullException(nameof(property));
            if (maxFields <= 0) throw new ArgumentOutOfRangeException(nameof(maxFields));
            return Read(property, referenceKey, ref maxFields, 1);
        }

        static SnapshotField Read(SerializedProperty property, Func<Object, string> referenceKey,
            ref int remaining, int depth)
        {
            if (--remaining < 0 || depth > 64) throw new InvalidDataException("Serialized property limit exceeded.");
            var name = property.name;
            var type = property.type;
            SnapshotField Scalar(object value) => SnapshotField.Scalar(name, type, value);
            switch (property.propertyType)
            {
                case SerializedPropertyType.String: return Scalar(property.stringValue);
                case SerializedPropertyType.Boolean: return Scalar(property.boolValue);
                case SerializedPropertyType.Integer:
                    switch (property.numericType)
                    {
                        case SerializedPropertyNumericType.UInt8:
                        case SerializedPropertyNumericType.UInt16:
                        case SerializedPropertyNumericType.UInt32:
                        case SerializedPropertyNumericType.UInt64:
                            return Scalar(property.ulongValue);
                        default: return Scalar(property.longValue);
                    }
                case SerializedPropertyType.Enum:
                case SerializedPropertyType.LayerMask:
                case SerializedPropertyType.Character:
                    return Scalar(property.intValue);
                case SerializedPropertyType.Float:
                    if (property.numericType == SerializedPropertyNumericType.Double) return Scalar(property.doubleValue);
                    return Scalar(property.floatValue);
                case SerializedPropertyType.ObjectReference:
                    var target = property.objectReferenceValue;
                    if (!target && property.objectReferenceInstanceIDValue == 0)
                        return SnapshotField.Reference(name, type, "");
                    var id = target && referenceKey != null ? referenceKey(target) : null;
                    if (string.IsNullOrEmpty(id))
                        throw new InvalidDataException($"Unresolved reference at {property.propertyPath}.");
                    return SnapshotField.Reference(name, type, id);
                case SerializedPropertyType.ManagedReference:
                    throw new NotSupportedException($"Managed graph at {property.propertyPath}.");
            }

            var children = new List<SnapshotField>();
            if (property.isArray)
            {
                int count = property.arraySize;
                if (count < 0 || count > remaining) throw new InvalidDataException("Serialized array limit exceeded.");
                for (int i = 0; i < count; i++)
                {
                    using var item = property.GetArrayElementAtIndex(i);
                    children.Add(Read(item, referenceKey, ref remaining, depth + 1));
                }
                return SnapshotField.Group(name, type, children, property.arrayElementType);
            }

            using var child = property.Copy();
            bool next = child.Next(true);
            while (next && child.depth == property.depth + 1)
            {
                children.Add(Read(child, referenceKey, ref remaining, depth + 1));
                next = child.Next(false);
            }
            if (children.Count == 0 && property.propertyType != SerializedPropertyType.Generic)
                throw new NotSupportedException($"Unsupported leaf {property.propertyPath} ({type}).");
            return SnapshotField.Group(name, type, children);
        }
    }
}
