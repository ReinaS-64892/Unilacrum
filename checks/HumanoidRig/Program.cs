// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Numerics;
using Unilacrum;
using Unilacrum.AssetBundle;

if (args is not [var directory]) throw new ArgumentException("Expected a fresh project directory.");
foreach (var fixture in new[] { "straight", "rolled", "compact", "minimal", "scaled", "tailored" })
{
    var scene = new SceneDocument();
    var skeleton = new List<SceneSkeletonBone>();
    var mapping = new List<SceneHumanBone>();
    var rotations = new Dictionary<string, Quaternion>();
    bool roll = fixture == "rolled", compact = fixture is "compact" or "minimal";
    SceneNode Add(string name, SceneNode? parent, Vector3 offset, bool mapped = true)
    {
        // Rotate the local bases without changing the T-pose joint positions.
        var node = scene.AddNode(name, name, parent?.Id);
        var rotation = roll && parent != null
            ? Quaternion.CreateFromYawPitchRoll(.41f * skeleton.Count, -.32f * skeleton.Count, .79f)
            : Quaternion.Identity;
        var inverse = parent == null ? Quaternion.Identity : Quaternion.Inverse(rotations[parent.Id]);
        node.LocalRotation = Quaternion.Normalize(inverse * rotation);
        node.LocalPosition = Vector3.Transform(offset, inverse);
        rotations.Add(name, rotation);
        skeleton.Add(new SceneSkeletonBone(name, node.LocalPosition, node.LocalRotation, Vector3.One, parent?.Name ?? ""));
        if (mapped) mapping.Add(new SceneHumanBone(name, name));
        return node;
    }
    var root = Add(fixture, null, Vector3.Zero, false);
    var anchor = roll ? Add("Anchor", root, new(.01f, .02f, .03f), false) : root;
    var hips = Add("Hips", anchor, new(0, .96f, 0));
    var spine = Add("Spine", hips, new(0, .17f, .01f));
    var chest = Add("Chest", spine, new(0, .18f, -.02f));
    var top = Add("UpperChest", chest, new(0, .12f, 0), !compact);
    var neck = Add("Neck", top, new(0, .155f, .015f));
    var head = Add("Head", neck, new(0, .13f, 0));
    if (!compact)
    {
        Add("Jaw", head, new(0, .03f, .07f));
        Add("LeftEye", head, new(-.03f, .07f, .09f));
        Add("RightEye", head, new(.03f, .07f, .09f));
    }
    foreach (string side in new[] { "Left", "Right" })
    {
        int x = side == "Left" ? -1 : 1;
        var shoulder = Add(side + "Shoulder", top, new(x * .06f, .12f, .01f));
        var arm = Add(side + "UpperArm", shoulder, new(x * .12f, 0, 0));
        var elbow = Add(side + "LowerArm", arm, new(x * .3f, -.012f, -.025f));
        var wrist = roll ? Add(side + "Twist", elbow, new(x * .12f, 0, .015f), false) : elbow;
        var hand = Add(side + "Hand", wrist, new(x * (roll ? .13f : .25f), 0, .016f));
        if (compact) continue;
        int finger = 0;
        foreach (string digit in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
        {
            string prefix = side + " " + digit + " ";
            var joint = Add(prefix + "Proximal", hand, new(x * .08f, 0, (2 - finger) * .02f));
            joint = Add(prefix + "Intermediate", joint, new(x * .035f, -.005f, finger == 0 ? .02f : 0));
            Add(prefix + "Distal", joint, new(x * .02f, -.003f, 0));
            finger++;
        }
    }
    foreach (string side in new[] { "Left", "Right" })
    {
        int x = side == "Left" ? -1 : 1;
        var thigh = Add(side + "UpperLeg", hips, new(x * .1f, -.06f, 0));
        var calf = Add(side + "LowerLeg", thigh, new(x * .01f, -.42f, .04f));
        var foot = Add(side + "Foot", calf, new(0, -.41f, -.04f));
        if (!compact) Add(side + "Toes", foot, new(0, -.035f, .14f));
    }
    if (fixture == "minimal")
        mapping.RemoveAll(b => b.HumanName is "Chest" or "Neck" or "LeftShoulder" or "RightShoulder");
    if (fixture == "scaled")
    {
        root.LocalPosition = new(.1f, .05f, -.3f);
        root.LocalScale = new(1.25f);
        root.LocalRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .32f);
        skeleton[0] = new SceneSkeletonBone(fixture, root.LocalPosition, root.LocalRotation, root.LocalScale);
    }
    if (fixture == "tailored")
    {
        mapping.RemoveAll(b => b.HumanName.StartsWith("Left ") || b.HumanName.EndsWith(" Distal") ||
            b.HumanName is "RightShoulder" or "LeftToes" or "RightEye");
        int arm = mapping.FindIndex(b => b.HumanName == "LeftUpperArm");
        mapping[arm] = new SceneHumanBone("LeftUpperArm", "LeftUpperArm", false,
            new(-30, -70, -20), new(50, 60, 75), new(.5f, .6f, .7f), .87f);
    }
    root.HumanoidAvatar = new SceneHumanoidAvatar(fixture, mapping, skeleton);
    using (var source = File.Open(Path.Combine(directory, fixture + ".ulac"), FileMode.CreateNew))
        ScenePackage.Write(source, scene);
    root.AddSnapshot(HumanoidRigBuilder.Build(scene));
    var shaderFile = Path.Combine(directory, "AvatarShader.ulac");
    if (fixture == "straight" && File.Exists(shaderFile))
    {
        using var file = File.OpenRead(shaderFile);
        root.AddSnapshot(ScenePackage.Read(file).Roots.Single().Snapshots["Unilacrum/AvatarDiffuse"]);
        scene.AddTexture("image", "Swatch", 2, 2,
            [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]);
        scene.AddMaterial("tint", new(.25f, 1, .5f), [new SceneTextureBinding("image", "DiffuseColor",
            "swatch.png", "", Matrix3x2.Identity, new Vector4(.5f, 1, .25f, 0))]);
        scene.AddMesh("triangle", [new(-.25f, .9f, 0), new(.25f, .9f, 0), new(0, 1.3f, 0)],
            [0, 1, 2], null, uv0: [Vector2.Zero, Vector2.UnitX, Vector2.UnitY]);
        var mesh = scene.AddNode("mesh", "Swatch", root.Id);
        mesh.MeshId = "triangle";
        mesh.MaterialId = "tint";
        var bounds = new SceneBounds(Vector3.UnitY, Vector3.One);
        mesh.SetDeformation([new SceneBone(hips.Id, Matrix4x4.CreateTranslation(-hips.LocalPosition))],
            Enumerable.Range(0, 3).Select(i => new SceneInfluence(i, 0, 1)), [], hips.Id,
            new SceneSkinnedRenderer(bounds, bounds, false));
    }
    using var output = File.Open(Path.Combine(directory, fixture + ".bundle"), FileMode.CreateNew);
    PrefabBundleWriter.Write(output, scene, fixture, BundleTarget.StandaloneWindows64, BundleCompression.Lzma,
        new AvatarProfile(new("Fixture.dll", "Fixture", "Descriptor"), new("Fixture.dll", "Fixture", "Pipeline"), Vector3.Zero));
}
