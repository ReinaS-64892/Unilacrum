// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.Prefabs;
using Xunit;
using static Unilacrum.ComponentValue;

public class FbxClothVertexOrderTests
{
    [Fact]
    public void GridFollowsUnityFaceAndVertexOptimization()
    {
        // Unity 6000.0.67f1, Mesh.OptimizeIndexBuffers and OptimizeReorderVertexBuffer.
        var vertices = Enumerable.Range(0, 16).Select(i => new Vector3(i % 4, i / 4, 0));
        var indices = Enumerable.Range(0, 12).Where(i => i % 4 != 3)
            .SelectMany(i => new[] { i, i+4, i+1, i+1, i+4, i+5 }).ToArray();
        var mesh = new SceneDocument().AddMesh("grid", vertices, indices);
        Assert.Equal(new[] { 0,4,1,5,2,8,6,3,7,9,12,13,10,11,14,15 }, FbxClothVertexOrder.Map(mesh));
        Assert.Equal(indices, mesh.Triangles);
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(3, true)]
    [InlineData(-2, false)]
    [InlineData(1, false)]
    [InlineData(0, false)]
    public void OnlyRemapOptimizedModels(int flags, bool enabled)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string model = Path.Combine(folder.FullName, "Grid.fbx");
            File.WriteAllText(model + ".meta", $$"""
                ModelImporter:
                  externalObjects:
                  - first: {type: 'UnityEngine:Material', name: Fabric}
                    second: {fileID: 2100000, guid: abcd, type: 2}
                  meshes:
                    meshOptimizationFlags: {{flags}}
                """);
            var mesh = new SceneDocument().AddMesh("test", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [2,0,1]);
            Assert.Equal(enabled, FbxClothVertexOrder.FromModel(model, mesh) != null);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void SeamPositionsShareOneParticleAndVirtualWeightsKeepTheirIndex()
    {
        var scene = new SceneDocument();
        var mesh = scene.AddMesh("flag",
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One, Vector3.Zero, Vector3.UnitY],
            [2,0,1,4,5,3], null, null, null, null, [3,3], null);
        var map = FbxClothVertexOrder.Map(mesh);
        Assert.Equal(new[] { 2,0,1,3 }, map);
        ComponentValue Point(string distance) => Mapping(("maxDistance", Text(distance)), ("collisionSphereDistance", Text(distance)));
        var cloth = scene.CreateGameObject("Flag").AddComponent(183, "Cloth",
            ("m_Coefficients", Sequence(Point("0"), Point("1"), Point("2"), Point("3"))),
            ("m_SelfAndInterCollisionIndices", Text("0000000002000000")),
            ("m_VirtualParticleIndices", Sequence(Text("0"), Text("1"), Text("3"), Text("1"))));
        FbxClothVertexOrder.Apply(cloth, map);
        foreach (string field in new[] { "maxDistance", "collisionSphereDistance" })
            Assert.Equal(new[] { "1","2","0","3" }, cloth.Properties["m_Coefficients"].Items.Select(x => x[field].Scalar));
        Assert.Equal("0200000001000000", cloth.Properties["m_SelfAndInterCollisionIndices"].Scalar);
        Assert.Equal(new[] { "2","0","3","1" }, cloth.Properties["m_VirtualParticleIndices"].Items.Select(x => x.Scalar));
    }
}
