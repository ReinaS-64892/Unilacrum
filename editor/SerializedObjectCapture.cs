using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using Object = UnityEngine.Object;

namespace Unilacrum.Editor
{
    /// <summary>Captures serialized fields, including fields hidden by the Inspector. Never follows references.</summary>
    public static class SerializedObjectCapture
    {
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
            return new ObjectSnapshot(key, type.Name, fields, type.Namespace ?? "", type.Assembly.GetName().Name + ".dll");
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
