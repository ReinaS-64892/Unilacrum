// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Globalization;
using System.Linq;

namespace Unilacrum
{
    // A typed view over the same serialized fields used by the generic API.
    public abstract class ScriptComponent
    {
        internal readonly string Guid;
        internal readonly long ScriptId;
        private SceneComponent? component;
        private SceneNode? owner;
        public SceneComponent Component => component ?? throw new InvalidOperationException("Component is not attached.");

        protected ScriptComponent(string guid, long fileId)
        {
            Guid = guid;
            ScriptId = fileId;
        }

        internal void Attach(SceneNode node, SceneComponent value)
        {
            owner = node;
            component = value;
        }

        protected string? Read(string name) => Component.Properties.Values(name).SingleOrDefault()?.Scalar;

        protected SceneNode? ReadNode(string name, bool transform)
        {
            var reference = Component.Properties.Values(name).SingleOrDefault();
            if (reference == null) return null;
            long id = long.Parse(reference["fileID"].Scalar, CultureInfo.InvariantCulture);
            if (id == 0) return null;
            if (reference.Values("guid").Any(g => g.Scalar != new string('0', 32)))
                throw new NotSupportedException("External object reference.");
            return owner!.Scene.Nodes.Single(n => n.UnityIds() is { } ids &&
                (transform ? ids.Transform : ids.GameObject) == id);
        }

        protected void Write(string name, ComponentValue? value) => Component.SetField(name, value);
    }

    public sealed partial class SceneNode
    {
        public T AddComponent<T>() where T : ScriptComponent, new()
        {
            var view = new T();
            view.Attach(this, AddMonoBehaviour(view.Guid, view.ScriptId));
            return view;
        }

        public T? GetComponent<T>() where T : ScriptComponent, new()
        {
            var view = new T();
            foreach (var component in Components)
            {
                var script = component.ScriptReference;
                if (script == null || !script.Values("guid").Any(g => string.Equals(g.Scalar, view.Guid, StringComparison.OrdinalIgnoreCase))
                    || script["fileID"].Scalar != view.ScriptId.ToString(CultureInfo.InvariantCulture)) continue;
                view.Attach(this, component);
                return view;
            }
            return null;
        }
    }
}
