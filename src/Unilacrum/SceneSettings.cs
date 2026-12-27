// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unilacrum.Yaml.Wire;

namespace Unilacrum
{
    public enum SceneSettingKind
    {
        OcclusionCullingSettings = 29,
        RenderSettings = 104,
        LightmapSettings = 157,
        NavMeshSettings = 196
    }

    public sealed class SceneSetting
    {
        private readonly Document data;
        public long FileId => data.FileId;
        public SceneSettingKind Kind => (SceneSettingKind)data.ClassId;
        public ComponentValue Properties { get; }
        public Document ToDocument() => data.Clone();

        internal SceneSetting(Document document)
        {
            data = document;
            if (!data.HasClassId || data.ClassId is not (29 or 104 or 157 or 196) ||
                data.FileId == 0 || data.Stripped)
                throw new InvalidDataException("Invalid scene setting header.");
            var root = new ComponentValue(data, 0);
            if (!root.IsWholeDocument || data.Nodes[0].Mapping != 1)
                throw new InvalidDataException("Expected one scene setting.");
            var (key, value) = root.Entries.Single();
            if (key.Kind != Node.KindOneofCase.Scalar || key.Scalar != Kind.ToString() ||
                value.Kind != Node.KindOneofCase.Mapping)
                throw new InvalidDataException("Scene setting does not match its class.");
            Properties = value;
        }
    }

    public sealed partial class SceneDocument
    {
        private readonly List<SceneSetting> settings = new();
        public IReadOnlyList<SceneSetting> Settings { get; }

        public SceneSetting AddSetting(SceneSettingKind kind, long fileId, ComponentValue properties) =>
            AddSetting(properties.AsComponent((int)kind, fileId, kind.ToString()));

        public SceneSetting AddSetting(Document document)
        {
            var data = document.Clone();
            var setting = new SceneSetting(data);
            settings.Add(setting);
            Track(setting.FileId);
            Data.Settings.Add(data);
            return setting;
        }
    }
}
