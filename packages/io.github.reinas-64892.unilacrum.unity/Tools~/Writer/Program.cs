// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;
using System.Text.RegularExpressions;

// The Editor starts this process in a fresh private directory. No SDK output
// or network access is needed. Keep the destination ID off the command line.
if (args.Length != 0 || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ULAC_AVATAR_ID")))
{
    Console.Error.WriteLine("Run from the Unilacrum Unity Editor package.");
    return 2;
}

try
{
    using var input = File.OpenRead("capture.ulac");
    var scene = ScenePackage.Read(input, ScenePackage.AvatarSceneLimit);
    var root = scene.Roots.Single();
    string containerId = Environment.GetEnvironmentVariable("ULAC_AVATAR_ID");
    var profile = Environment.GetEnvironmentVariable("ULAC_ANONYMOUS_CHECK") == "1"
        ? AvatarProfile.ForAnonymousCheck(root, containerId) : AvatarProfile.ForUpload(root, containerId);
    if (root.Snapshots.TryGetValue("AvatarPacking", out var layout))
    {
        string name = layout["name"].GetValue<string>();
        if (profile.BlueprintId.Length == 0 ||
            !Regex.IsMatch(name, @"\Aprefab-id-v1_" + Regex.Escape(profile.BlueprintId) + @"_[0-9]{10}\z"))
            throw new InvalidDataException("Build report does not match the requested avatar.");
        root.Name = name;
    }
    else root.Name = $"prefab-id-v1_{containerId}_{Random.Shared.NextInt64(10_000_000_000L):D10}";
    using (var output = File.Open("writing.tmp", FileMode.CreateNew, FileAccess.Write))
    {
        PrefabBundleWriter.Write(output, scene, root.Name + ".prefab.unity3d",
            BundleTarget.StandaloneWindows64, BundleCompression.LzmaAuto, profile);
        if (output.Length > 200L * 1024 * 1024)
            throw new InvalidDataException("Compressed avatar exceeds the PC download limit.");
    }
    File.Move("writing.tmp", "upload.vrca");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Unilacrum could not produce the avatar ({e.GetType().Name}): {e.Message}");
    return 1;
}
