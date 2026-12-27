// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Unilacrum.Yaml.Wire;

namespace Unilacrum
{
    // The component documents remain the single source of truth, including extra
    // renderer properties, material slot order and subasset IDs.
    public sealed class ResourceReference
    {
        public ComponentValue Properties { get; }
        public long FileId { get; }
        public string? Guid { get; }
        public int? Type { get; }
        public bool IsNull => FileId == 0;
        public bool IsLocal => !IsNull && (Guid == null || Guid == "00000000000000000000000000000000");

        internal ResourceReference(ComponentValue value)
        {
            Properties = value;
            if (value.Kind != Node.KindOneofCase.Mapping ||
                !long.TryParse(Field("fileID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                throw new InvalidDataException("Invalid rendering fileID.");
            FileId = id;
            Guid = Field("guid");
            if (Guid != null && (Guid.Length != 32 || !Guid.All(Uri.IsHexDigit)))
                throw new InvalidDataException("Invalid rendering GUID.");
            if (Field("type") is string type)
            {
                if (!int.TryParse(type, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    throw new InvalidDataException("Invalid rendering type.");
                Type = number;
            }

            string? Field(string name)
            {
                var matches = value.Values(name).Take(2).ToArray();
                if (matches.Length == 0) return null;
                if (matches.Length > 1 || matches[0].Kind != Node.KindOneofCase.Scalar)
                    throw new InvalidDataException("Invalid rendering reference.");
                return matches[0].Scalar;
            }
        }
    }

    public sealed class LinkedRendering
    {
        public SceneComponent? Filter { get; }
        public SceneComponent? Renderer { get; }
        public ResourceReference? Mesh => Filter == null ? null : new ResourceReference(Filter.Properties["m_Mesh"]);
        public IEnumerable<ResourceReference> Materials => Renderer == null ? Enumerable.Empty<ResourceReference>() :
            Renderer.Properties["m_Materials"].Items.Select(item => new ResourceReference(item));
        public bool Enabled => Renderer != null && Renderer.Properties.Values("m_Enabled").FirstOrDefault()?.Scalar != "0";

        internal LinkedRendering(SceneComponent? filter, SceneComponent? renderer)
        {
            Filter = filter;
            Renderer = renderer;
        }

        internal void Validate()
        {
            if (Filter != null)
            {
                Require(Filter, "m_Mesh", Node.KindOneofCase.Mapping);
                _ = Mesh;
            }
            if (Renderer != null)
            {
                Require(Renderer, "m_Materials", Node.KindOneofCase.Sequence);
                foreach (var slot in Materials) _ = slot;
                var enabled = Renderer.Properties.Values("m_Enabled").Take(2).ToArray();
                if (enabled.Length > 1 || (enabled.Length == 1 && (enabled[0].Kind != Node.KindOneofCase.Scalar ||
                    enabled[0].Scalar is not ("0" or "1"))))
                    throw new InvalidDataException("Invalid MeshRenderer enabled state.");
            }
        }

        private static void Require(SceneComponent component, string field, Node.KindOneofCase kind)
        {
            var entries = component.Properties.Values(field).Take(2).ToArray();
            if (entries.Length != 1 || entries[0].Kind != kind)
                throw new InvalidDataException($"Invalid rendering field {field}.");
        }
    }

    public sealed partial class SceneNode
    {
        public LinkedRendering? LinkedRendering
        {
            get
            {
                SceneComponent? filter = null, renderer = null;
                foreach (var component in components)
                {
                    if (component.ClassId == 33 && filter == null) filter = component;
                    else if (component.ClassId == 23 && renderer == null) renderer = component;
                    else if (component.ClassId is 23 or 33) throw new InvalidDataException("Duplicate rendering component.");
                }
                return filter == null && renderer == null ? null : new LinkedRendering(filter, renderer);
            }
        }
    }
}
