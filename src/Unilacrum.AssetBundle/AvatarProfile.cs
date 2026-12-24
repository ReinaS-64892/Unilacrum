using System;
using System.IO;
using System.Numerics;
using System.Text;
using HashLib4CSharp.Base;
using HashLib4CSharp.Interfaces;

namespace Unilacrum.AssetBundle
{
    /// <summary>Public component identities and view position for a local avatar prefab.</summary>
    public sealed class AvatarProfile
    {
        public sealed class Script
        {
            public string Assembly { get; }
            public string Namespace { get; }
            public string Name { get; }
            internal string AssemblyName => Path.GetFileNameWithoutExtension(Assembly);
            internal byte[] Identifier => HashFactory.Crypto.CreateMD4()
                .ComputeBytes(Encoding.UTF8.GetBytes(AssemblyName + Namespace + Name)).GetBytes();

            public Script(string assembly, string ns, string name)
            {
                if (string.IsNullOrEmpty(assembly) || !assembly.EndsWith(".dll", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(assembly)) ||
                    assembly.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0 || string.IsNullOrWhiteSpace(name) ||
                    name.Contains('\0') || ns?.Contains('\0') == true)
                    throw new ArgumentException("Expected a script type and assembly filename.");
                Assembly = assembly;
                Namespace = ns ?? throw new ArgumentNullException(nameof(ns));
                Name = name;
            }
        }

        public Script Descriptor { get; }
        public Script Pipeline { get; }
        public Script? TestMarker { get; }
        public Vector3 ViewPosition { get; }
        internal Script[] Scripts => TestMarker == null
            ? new[] { Descriptor, Pipeline }
            : new[] { Descriptor, Pipeline, TestMarker };

        public AvatarProfile(Script descriptor, Script pipeline, Vector3 viewPosition, Script? testMarker = null)
        {
            if (!float.IsFinite(viewPosition.X) || !float.IsFinite(viewPosition.Y) || !float.IsFinite(viewPosition.Z))
                throw new InvalidDataException("Expected a finite view position.");
            Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            Pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            ViewPosition = viewPosition;
            TestMarker = testMarker;
        }
    }
}
