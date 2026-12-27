// SPDX-License-Identifier: AGPL-3.0-or-later
// Test the standalone consumer. Only the common library is referenced.
using Unilacrum;

using var input = File.OpenRead(args[0]);
var scene = ScenePackage.Read(input);
var lamp = scene.MonoBehaviours.Single(b => b.TypeName == "Demo.PluginLamp");
var source = scene.MonoBehaviours.Single(b => b.TypeName == "SourceLamp");
if (source["other"].Value!.ObjectReference?.FileId != lamp.Component.FileId ||
    source["samples"].Value!.Items.Single().Fields.Single(f => f.Name == "mode").Value!.EnumName != "Large" ||
    lamp["powerSecret"].Value!.Scalar is not 3f)
    throw new InvalidDataException("Missing script reference or typed values.");
lamp["powerSecret"].Value!.Scalar = 12.5f;
lamp["offset"].Value!.NumericValue = new System.Numerics.Vector3(3, -1, 0.125f);
lamp["options"].Value!.Items.Single().Fields.Single(f => f.Name == "scale").Value!.Scalar = 0.75f;
if (source["numbers"].Value!.PackedValues is not int[] numbers || !numbers.SequenceEqual(new[] { 42, -7, 0 }) ||
    source["octets"].Value!.PackedValues is not byte[] octets || !octets.SequenceEqual(new byte[] { 0, 10, 255 }))
    throw new InvalidDataException("Invalid packed YAML scalar.");
source["numbers"].Value!.PackedValues = new[] { int.MinValue, 17 };
source["octets"].Value!.PackedValues = new byte[] { 255, 13 };
source["labelSecret"].Value!.Scalar = "編集: #2";
using var output = File.Open(args[1], FileMode.CreateNew);
ScenePackage.Write(output, scene);
