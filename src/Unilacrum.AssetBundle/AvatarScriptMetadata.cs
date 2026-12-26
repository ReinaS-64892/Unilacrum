using System;
using System.Globalization;

namespace Unilacrum.AssetBundle
{
    internal readonly struct AvatarScriptMetadata
    {
        internal const string SdkVersion = "3.11.0-beta.3";
        internal readonly byte[] ScriptId;
        internal readonly byte[] TypeHash;

        AvatarScriptMetadata(byte[] scriptId, byte[] typeHash)
            => (ScriptId, TypeHash) = (scriptId, typeHash);

        static byte[] Bytes(string hex)
        {
            var bytes = new byte[16];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }

        // Win64 player metadata observed on self-authored Humanoid and controller
        // fixtures. The managed type hash also appears in MonoScript.m_PropertiesHash.
        // A structural hash alone cannot distinguish classes with identical fields.
        internal static AvatarScriptMetadata Resolve(AvatarProfile.Script script, string assemblyName,
            TypeTree tree, BundleTarget target, string unityVersion, string? sdkVersion)
        {
            var structure = tree.StructureHash;
            AvatarScriptMetadata Fallback() => new AvatarScriptMetadata(script.Identifier, structure);
            if (target != BundleTarget.StandaloneWindows64 || unityVersion != "6000.0.67f1" ||
                sdkVersion != SdkVersion || assemblyName != script.Assembly)
                return Fallback();

            // Guard against legacy layouts and changes to the emitted fields.
            AvatarScriptMetadata Match(string layout, string scriptId, string typeHash)
                => structure.AsSpan().SequenceEqual(Bytes(layout))
                    ? new AvatarScriptMetadata(Bytes(scriptId), Bytes(typeHash)) : Fallback();

            return (script.Assembly, script.Namespace, script.Name) switch
            {
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCAimConstraint") =>
                    Match("e1225dfe643b9bad5dbbc103bf205e76", "5b3910720806b96d4861811deec195d9", "d2d7150d53a39e5878a782714f89e1a6"),
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCLookAtConstraint") =>
                    Match("cc7b31eeddbc96c73126a473cba4dbee", "625f75fd76298fce7fe57413d7eab5df", "380a0fc9041295fb480e60ee1c0c6cf3"),
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCParentConstraint") =>
                    Match("0a4bc52b962b22398b6bb51b99742557", "9af329077c002262727201c4c070f641", "1a7a8639d2a2e2d2bf2cd86f550e6587"),
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCPositionConstraint") =>
                    Match("1951a62817dbafdcdad07a3d405c13c0", "64015f7ce84a66f694f7428f78bebcac", "9efa88c61f9e42fbdd2242ec87b2521b"),
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCRotationConstraint") =>
                    Match("cc9dda2b2be74b87da7fbc31bb46c550", "6bfcea08aebf9744e2876b9aa07f67f5", "c863e86a36c0a988635ec1e4deab8e2a"),
                ("VRC.SDK3.Dynamics.Constraint.dll", "VRC.SDK3.Dynamics.Constraint.Components", "VRCScaleConstraint") =>
                    Match("9eeb87b5c433838285a3838a45841b79", "478fe6d5b93e80219d6065d92e323c76", "408e5aeee4c27204b10628878ee65ebb"),
                ("VRC.SDK3.Dynamics.Contact.dll", "VRC.SDK3.Dynamics.Contact.Components", "VRCContactReceiver") =>
                    Match("a4d97b362b855eec5015a9b8aa6f0c68", "aa4fdd44c0d92e1ac71f32b9a46e57db", "c455849708708837f65f3b817d97af26"),
                ("VRC.SDK3.Dynamics.Contact.dll", "VRC.SDK3.Dynamics.Contact.Components", "VRCContactSender") =>
                    Match("35a08149980e7a1334f636dc4893e9c4", "ff94aca9b4bf989ada4fac9ab00ceb96", "7ac05d05d2ddf06923b3520219cc047a"),
                ("VRC.SDK3.Dynamics.PhysBone.dll", "VRC.SDK3.Dynamics.PhysBone.Components", "VRCPhysBone") =>
                    Match("2267a2a4a77e7d6c134637a1bd676ec4", "dc9e979997178d0db96e9c70f19423e7", "abf931167cd84b27ad20602e30013027"),
                ("VRC.SDK3.Dynamics.PhysBone.dll", "VRC.SDK3.Dynamics.PhysBone.Components", "VRCPhysBoneCollider") =>
                    Match("8653d570d93dba5c67e4b1bf3a9467fd", "1d91c25ba1f5f9ad910556fc195ee68a", "1e626378d569737455aaa60d509caead"),
                ("VRCCore-Editor.dll", "VRC.Core", "PipelineManager") =>
                    Match("da7b4f6f01b020e0462f2d0e3b42af86", "223e24e4337e1158e0d042d7848d4b12", "3607af82c896f922ab108a0c63b749dd"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAnimatorLayerControl") =>
                    Match("001f378c7c904ec1b3bf41714a7250ae", "30ca54ba0f3729fe6e7cad355644a42f", "33446045e65f747020e7a361847dfd27"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAnimatorLocomotionControl") =>
                    Match("3a62672aa14ab045a65304c1f6385e49", "14ceece650c980540d76ed16e96f7134", "989b96eb1ed0b1e4da517bc8e942b5d1"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAnimatorTemporaryPoseSpace") =>
                    Match("77455b5f7e971b1aad503f8ddd097c42", "93fe5dd22b4de254d8419bee25941947", "43646ad5511b01907363ce33c22037a2"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAnimatorTrackingControl") =>
                    Match("608f627f0232083dec104996868b3a24", "beb3f861d298f92f960c26bac7cd0286", "91287618f5688423221f70f9c5d9f99b"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarDescriptor") =>
                    Match("5298ca291231e071b2832199047eb777", "91784a14121bf7d0e7999b7776b4a379", "e1e512adecbc0a9d42c380cb7c705f0e"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCAvatarParameterDriver") =>
                    Match("a81033a151afefc5bc3b5e7d45587a8c", "a02062468d7ab73732d32193bebeb9d7", "917641b8d848f252434a8f6c71e88004"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCHeadChop") =>
                    Match("5e8ee2b7cf64e56b44aff196e1013e51", "7cc9d7eb9bae5e9175782c61bee49ce5", "f8a637fb9353d99503e1962e90fa5fa6"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCPlayableLayerControl") =>
                    Match("ca6c967c70ca90eb40f4760bd7ec4f72", "106150bc557164afcb9ef7c23f128b57", "6b9b54da1fbf2120393aac8b23c9128c"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCSpatialAudioSource") =>
                    Match("d4a30c3b954b6f63440217d1db1fd638", "b3a1fde90c7193ade04e763bd2a3e44b", "55c549215924539a77e58e416f84dd64"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.Components", "VRCStation") =>
                    Match("d4995e02312b51450719fb7741ea99aa", "ffcd5c151d471bc9f8584545eeac8049", "107912ffd338c7fdd317a5427e18cc82"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.ScriptableObjects", "VRCExpressionParameters") =>
                    Match("a75917105f5a0ad9342f4f81b36629e6", "d768bd5367d84c1115193b1ed0adb6ac", "e1ae503cedf453693705022318b3e941"),
                ("VRCSDK3A.dll", "VRC.SDK3.Avatars.ScriptableObjects", "VRCExpressionsMenu") =>
                    Match("4c3e43280fb2c8299619768064239f59", "d5eff0a34be66deb12f53d62d5de7f0f", "ffafb2fc965d8640f3a4366bf3ea128a"),
                ("VRCSDKBase.dll", "VRC.SDK3", "VRCTestMarker") =>
                    Match("751e5bae2a317288c2ab58d66687092b", "869ab16330b7ad37b7d619e485943437", "23c38dbd848b9cf3af3568bb5878a195"),
                _ => Fallback()
            };
        }
    }
}
