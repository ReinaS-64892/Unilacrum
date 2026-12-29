// SPDX-License-Identifier: AGPL-3.0-or-later
using Unilacrum;
using Unilacrum.AssetBundle;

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
    var scene = ScenePackage.Read(input, ScenePackage.ExtendedAvatarSceneLimit);
    var root = scene.Roots.Single();
    string containerId = Environment.GetEnvironmentVariable("ULAC_AVATAR_ID");
    var profile = Environment.GetEnvironmentVariable("ULAC_ANONYMOUS_CHECK") == "1"
        ? AvatarProfile.ForAnonymousCheck(root, containerId) : AvatarProfile.ForUpload(root, containerId);
    using (var output = File.Open("writing.tmp", FileMode.CreateNew, FileAccess.Write))
        AvatarBundleWriter.Write(output, scene, profile);
    File.Move("writing.tmp", "upload.vrca");
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Unilacrum could not produce the avatar ({e.GetType().Name}): {e.Message}");
    return 1;
}
