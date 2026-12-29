// SPDX-License-Identifier: AGPL-3.0-or-later
#nullable enable annotations
using System.Numerics;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;

public class ModelImporterTests
{
    [Fact]
    public void FbxRotationSignIsStableForPartialPrefabOverrides()
    {
        foreach (var expected in new[] {
            Quaternion.Identity, new Quaternion(-.5f, -.5f, .5f, .5f),
            new Quaternion(.8f, -.6f, 0, 0), new Quaternion(0, .8f, -.6f, 0),
            new Quaternion(-.6f, 0, .8f, 0), new Quaternion(0, 0, .96f, -.28f)
        })
        {
            Assert.Equal(expected, UfbxBackend.SerializedRotation(expected));
            Assert.Equal(expected, UfbxBackend.SerializedRotation(-expected));
        }
    }

    [Fact]
    public void UsesFirstMatchUnlessBackendIsNamed()
    {
        var first = new Backend("first", ".example");
        var second = new Backend("Second", ".EXAMPLE");
        var importer = new ModelImporter(first, second);

        Assert.Same(first.Document, importer.Import("triangle.EXAMPLE"));
        Assert.Equal(new[] { "triangle.EXAMPLE" }, first.Files);
        Assert.Empty(second.Files);

        Assert.Same(second.Document, importer.Import("triangle.example", "sEcOnD"));
        Assert.Single(first.Files);
        Assert.Equal(new[] { "triangle.example" }, second.Files);
    }

    [Fact]
    public void RejectsUnknownExtensionsAndIncompatibleBackendNames()
    {
        var first = new Backend("first", ".example");
        var second = new Backend("second", ".other");
        var importer = new ModelImporter(first, second);

        Assert.Throws<NotSupportedException>(() => importer.Import("triangle.unknown"));
        Assert.Throws<NotSupportedException>(() => importer.Import("triangle.example", "missing"));
        Assert.Throws<NotSupportedException>(() => importer.Import("triangle.example", "second"));
        Assert.Empty(first.Files);
        Assert.Empty(second.Files);
    }

    [Fact]
    public void DoesNotTryOtherBackendsAfterAnImportFailure()
    {
        var error = new InvalidDataException("Broken model");
        var first = new Backend("first", ".example", error);
        var second = new Backend("second", ".example");
        var importer = new ModelImporter(first, second);

        Assert.Same(error, Assert.Throws<InvalidDataException>(() => importer.Import("triangle.example")));
        Assert.Single(first.Files);
        Assert.Empty(second.Files);
    }

    [Fact]
    public void RejectsDuplicateBackendNamesIgnoringCase()
    {
        Assert.Throws<ArgumentException>(() =>
            new ModelImporter(new Backend("custom", ".example"), new Backend("Custom", ".other")));
    }

    [Theory]
    [InlineData(".obj", ObjTriangle)]
    [InlineData(".dae", ColladaTriangle)]
    public void AssimpImportsStandaloneTriangle(string extension, string content)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "triangle" + extension);
            File.WriteAllText(path, content);

            var scene = new ModelImporter().Import(path, "assimp");
            var node = Assert.Single(scene.Nodes, n => n.MeshId.Length != 0);
            var mesh = scene.Meshes[node.MeshId];
            Assert.Equal(3, mesh.Vertices.Count);
            Assert.Contains(Vector3.Zero, mesh.Vertices);
            Assert.Contains(new Vector3(-2, 0, 0), mesh.Vertices);
            Assert.Contains(new Vector3(0, 3, 0), mesh.Vertices);

            Assert.Equal(3, mesh.Triangles.Count);
            var a = mesh.Vertices[mesh.Triangles[0]];
            var b = mesh.Vertices[mesh.Triangles[1]];
            var c = mesh.Vertices[mesh.Triangles[2]];
            Assert.Equal(new Vector3(0, 0, 6), Vector3.Cross(b - a, c - a));
            Assert.Equal(3, mesh.Normals.Count);
            Assert.All(mesh.Normals, normal => Assert.Equal(Vector3.UnitZ, normal));
            Assert.True(scene.Materials.ContainsKey(Assert.Single(node.MaterialIds)));
        }
        finally { directory.Delete(true); }
    }

    private sealed class Backend(string name, string extension, Exception? error = null) : IModelImportBackend
    {
        public string Name => name;
        public IReadOnlyCollection<string> Extensions { get; } = [extension];
        public SceneDocument Document { get; } = new();
        public List<string> Files { get; } = [];

        public SceneDocument Import(string file)
        {
            Files.Add(file);
            if (error != null) throw error;
            return Document;
        }
    }

    private const string ObjTriangle = """
        o Triangle
        v 0 0 0
        v 2 0 0
        v 0 3 0
        f 1 2 3

        """;

    private const string ColladaTriangle = """
        <?xml version="1.0" encoding="utf-8"?>
        <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
          <asset>
            <created>2020-01-01T00:00:00Z</created>
            <modified>2020-01-01T00:00:00Z</modified>
            <unit name="meter" meter="1"/>
            <up_axis>Y_UP</up_axis>
          </asset>
          <library_effects>
            <effect id="diffuse-effect">
              <profile_COMMON>
                <technique sid="common">
                  <lambert><diffuse><color>0.5 0.25 0.75 1</color></diffuse></lambert>
                </technique>
              </profile_COMMON>
            </effect>
          </library_effects>
          <library_materials>
            <material id="diffuse"><instance_effect url="#diffuse-effect"/></material>
          </library_materials>
          <library_geometries>
            <geometry id="triangle">
              <mesh>
                <source id="positions">
                  <float_array id="position-values" count="9">0 0 0 2 0 0 0 3 0</float_array>
                  <technique_common>
                    <accessor source="#position-values" count="3" stride="3">
                      <param name="X" type="float"/><param name="Y" type="float"/><param name="Z" type="float"/>
                    </accessor>
                  </technique_common>
                </source>
                <vertices id="vertices"><input semantic="POSITION" source="#positions"/></vertices>
                <triangles count="1" material="diffuse-slot">
                  <input semantic="VERTEX" source="#vertices" offset="0"/><p>0 1 2</p>
                </triangles>
              </mesh>
            </geometry>
          </library_geometries>
          <library_visual_scenes>
            <visual_scene id="world">
              <node id="node" name="Triangle">
                <instance_geometry url="#triangle">
                  <bind_material><technique_common>
                    <instance_material symbol="diffuse-slot" target="#diffuse"/>
                  </technique_common></bind_material>
                </instance_geometry>
              </node>
            </visual_scene>
          </library_visual_scenes>
          <scene><instance_visual_scene url="#world"/></scene>
        </COLLADA>
        """;
}
