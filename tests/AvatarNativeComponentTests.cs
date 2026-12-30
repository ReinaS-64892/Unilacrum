// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using Xunit;
using F = Unilacrum.SnapshotField;

public class AvatarNativeComponentTests
{
    static PrefabPlan Plan(SceneDocument scene) => new(scene, BundleTarget.StandaloneWindows64, true);

    static ObjectSnapshot Component(int index, string name, params F[] fields) =>
        new("AvatarComponent." + index, name, fields, "UnityEngine",
            name is "Light" or "Camera" ? "UnityEngine.CoreModule.dll" : "UnityEngine.PhysicsModule.dll");

    static ObjectSnapshot Surface(int width = 128, int samples = 2, int dimension = 2)
    {
        F Number(string name, int value, string type = "int") => F.Scalar(name, type, value);
        F Flag(string name) => F.Scalar(name, "bool", false);
        return new("AvatarRenderTexture.0", "RenderTexture", [
            F.Scalar("m_Name", "string", "Monitor"), Flag("m_IsAlphaChannelOptional"),
            Number("m_Width", width), Number("m_Height", 64), Number("m_AntiAliasing", samples, "Enum"),
            Number("m_MipCount", -1), Number("m_DepthStencilFormat", 92, "Enum"), Number("m_ColorFormat", 8, "Enum"),
            Flag("m_MipMap"), Flag("m_GenerateMips"), Flag("m_SRGB"), Flag("m_UseDynamicScale"),
            Flag("m_UseDynamicScaleExplicit"), Flag("m_BindMS"), Flag("m_EnableCompatibleFormat"),
            Flag("m_EnableRandomWrite"), F.Group("m_TextureSettings", "GLTextureSettings", [
                Number("m_FilterMode", 0), Number("m_Aniso", 0), F.Scalar("m_MipBias", "float", .125f),
                Number("m_WrapU", 1), Number("m_WrapV", 1), Number("m_WrapW", 1)]),
            Number("m_Dimension", dimension), Number("m_VolumeDepth", 1), Number("m_ShadowSamplingMode", 2, "Enum")
        ], "UnityEngine", "UnityEngine.CoreModule.dll");
    }

    [Fact]
    public void CameraAndLightShareARenderTargetDistinctFromStaticCookies()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var surface = Surface();
        root.AddSnapshot(surface);
        scene.AddTexture("cookie", "Cookie", 1, 1, new byte[4]);
        var camera = F.Reference("m_TargetTexture", "PPtr<RenderTexture>", surface.Key);
        var liveCookie = F.Reference("m_Cookie", "PPtr<Texture>", surface.Key);
        var cookie = F.Reference("m_Cookie", "PPtr<Texture>", "cookie");
        root.AddSnapshot(Component(0, "Camera", camera));
        root.AddSnapshot(Component(1, "Light", liveCookie));
        root.CreateChild("Lamp").AddSnapshot(Component(2, "Light", cookie));
        var plan = Plan(scene);
        var target = Assert.Single(plan.RenderTargets).Value;
        Assert.Equal(target.Path, plan.Components.Resolve(plan, camera));
        Assert.Equal(target.Path, plan.Components.Resolve(plan, liveCookie));
        Assert.Equal(Assert.Single(plan.Textures).Value, plan.Components.Resolve(plan, cookie));
        Assert.NotEqual(target.Path, plan.Components.Resolve(plan, cookie));
        Assert.Throws<InvalidDataException>(() => plan.Components.Resolve(plan,
            F.Reference("m_TargetTexture", "PPtr<RenderTexture>", "cookie")));
        Assert.Throws<InvalidDataException>(() => plan.Components.Resolve(plan,
            F.Reference("m_Texture", "PPtr<Texture2D>", surface.Key)));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        target.Write(writer);
        Assert.Equal(84, stream.Length);
    }

    [Theory]
    [InlineData(0, 1, 2)]
    [InlineData(16385, 1, 2)]
    [InlineData(128, 3, 2)]
    [InlineData(128, 1, 3)]
    public void RejectsInvalidRenderTargetSettings(int width, int samples, int dimension) =>
        Assert.Throws<InvalidDataException>(() => new RenderTargetAsset(Surface(width, samples, dimension), 1));

    [Fact]
    public void RejectsMissingOrAmbiguousCameraTargets()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var surface = Surface();
        root.AddSnapshot(Component(0, "Camera", F.Reference("m_TargetTexture", "PPtr<RenderTexture>", surface.Key)));
        Assert.Throws<InvalidDataException>(() => Plan(scene));
        root.AddSnapshot(surface);
        scene.AddTexture(surface.Key, "Collision", 1, 1, new byte[4]);
        Assert.Throws<InvalidDataException>(() => Plan(scene));
    }

    [Fact]
    public void SphereColliderHasOneRadiusBeforeItsCenter()
    {
        var sphere = ComponentLayout.Native(135)!;
        var box = ComponentLayout.Native(65)!;
        Assert.Equal(box.Fields.Take(7).Select(f => f.Name), sphere.Fields.Take(7).Select(f => f.Name));
        Assert.Equal(box.NativeSize - 8, sphere.NativeSize);
        Assert.Equal("m_Radius", sphere.Fields[^2].Name);
        Assert.Equal("m_Center", sphere.Fields[^1].Name);
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        root.AddSnapshot(Component(0, "SphereCollider", F.Scalar("m_Radius", "float", .25f)));
        var plan = Plan(scene);
        Assert.Single(plan.Components.ByOwner[plan.Nodes[root.Id].GameObject]);
    }

    [Fact]
    public void ClothResolvesOnlyMatchingColliderTypes()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Root");
        var sphere = Component(0, "SphereCollider");
        var capsule = Component(1, "CapsuleCollider");
        root.AddSnapshot(sphere);
        root.AddSnapshot(capsule);
        var plan = Plan(scene);
        var layout = ComponentLayout.Native(183)!;
        Assert.Equal("UnityEngine.ClothModule.dll", layout.Identity.Assembly);
        var pairs = layout.Fields.Single(f => f.Name == "m_SphereColliders").Element!;
        var first = pairs.Members[0];
        var item = layout.Fields.Single(f => f.Name == "m_CapsuleColliders").Element!;
        Assert.NotEqual(0, plan.Components.Resolve(plan, F.Reference(first.Name, first.Type, sphere.Key)));
        Assert.NotEqual(0, plan.Components.Resolve(plan, F.Reference(item.Name, item.Type, capsule.Key)));
        Assert.Throws<InvalidDataException>(() => plan.Components.Resolve(plan, F.Reference(first.Name, first.Type, capsule.Key)));
    }

    [Fact]
    public void SpringRequiresAnOwningBodyAndResolvesOnlyRigidbodies()
    {
        var scene = new SceneDocument();
        var root = scene.CreateGameObject("Avatar");
        var joint = root.CreateChild("Spring");
        var other = Component(0, "Rigidbody");
        root.AddSnapshot(other);
        var link = F.Reference("m_ConnectedBody", "PPtr<Rigidbody>", other.Key);
        joint.AddSnapshot(Component(1, "SpringJoint", link));
        Assert.Throws<InvalidDataException>(() => Plan(scene));
        joint.AddSnapshot(Component(2, "Rigidbody"));
        var plan = Plan(scene);
        Assert.Equal(Assert.Single(plan.Components.ByOwner[plan.Nodes[root.Id].GameObject]).Path,
            plan.Components.Resolve(plan, link));
        Assert.Throws<InvalidDataException>(() => plan.Components.Resolve(plan,
            F.Reference("m_ConnectedBody", "PPtr<Rigidbody>", "AvatarComponent.1")));
        joint.AddSnapshot(Component(3, "Rigidbody"));
        Assert.Throws<InvalidDataException>(() => Plan(scene));
    }

    [Fact]
    public void OnlyBreakLimitsAcceptPositiveInfinityOnSprings()
    {
        using var writer = new BinaryWriter(Stream.Null);
        var fields = ComponentLayout.Native(145)!.Fields;
        void Write(string name, float value) =>
            fields.Single(f => f.Name == name).Encode(writer, F.Scalar(name, "float", value));
        Write("m_BreakTorque", float.PositiveInfinity);
        Write("m_BreakForce", float.PositiveInfinity);
        Assert.Throws<InvalidDataException>(() => Write("m_BreakForce", float.NegativeInfinity));
        Assert.Throws<InvalidDataException>(() => Write("m_BreakTorque", float.NaN));
        Assert.Throws<InvalidDataException>(() => Write("m_Damper", float.PositiveInfinity));
    }
}
