// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using VRC.SDK3.Dynamics.Contact.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

public static class DynamicsSample
{
    public static void Create(Transform root, Transform head, SkinnedMeshRenderer skin)
    {
        GameObject Child(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            return child;
        }
        var chain = Child(head, "Chain");
        var baseBody = Child(root, "BaseBody").AddComponent<Rigidbody>();
        baseBody.isKinematic = true;
        baseBody.gameObject.SetActive(false);
        var bob = Child(baseBody.transform, "Bob");
        var mass = bob.AddComponent<Rigidbody>();
        mass.mass = 1.25f;
        mass.useGravity = false;
        mass.interpolation = RigidbodyInterpolation.Interpolate;
        mass.constraints = RigidbodyConstraints.FreezeRotationX;
        mass.excludeLayers = 1 << 31;
        var joint = bob.AddComponent<SpringJoint>();
        joint.connectedBody = baseBody;
        joint.autoConfigureConnectedAnchor = false;
        joint.connectedAnchor = Vector3.up * .125f;
        joint.spring = 42f;
        joint.damper = 3.5f;
        joint.breakTorque = 10;
        joint.enableCollision = true;
        var box = bob.AddComponent<BoxCollider>();
        box.center = Vector3.right * .25f;
        box.size = new Vector3(.25f, .5f, .125f);
        box.isTrigger = true;
        box.enabled = false;
        var frame = new GameObject("FixedFrame");
        frame.transform.localPosition = Vector3.forward * 3;
        frame.transform.localScale = Vector3.one * 2;
        Child(frame.transform, "Pivot").transform.localPosition = Vector3.up * .5f;
        // A mixed prefab must not bring in an unrelated branch when only
        // its nested Pivot is referenced by the scene.
        if (!HumanoidSample.UseLayers)
            Child(frame.transform, "Unrelated").AddComponent<BoxCollider>().gameObject.SetActive(false);
        var asset = PrefabUtility.SaveAsPrefabAsset(frame, "Assets/FixedFrame.prefab");
        Object.DestroyImmediate(frame);
        // Test a direct prefab-root reference for prefab input and a nested
        // source that requires its parent for the scene input.
        var anchor = HumanoidSample.UseLayers ? asset.transform : asset.transform.Find("Pivot");
        for (int i = 0; i < 2; i++)
        {
            var follower = Child(root, "Follower" + i).AddComponent<ParentConstraint>();
            follower.AddSource(new ConstraintSource { sourceTransform = anchor, weight = 1 });
            follower.SetTranslationOffset(0, Vector3.right * i);
            follower.locked = true;
            follower.constraintActive = true;
        }
        Child(chain.transform, "Tip").transform.localPosition = new Vector3(0, .1f, 0);
        var ignored = Child(chain.transform, "Ignored");
        var attachments = Child(root, "Colliders");
        var small = attachments.AddComponent<VRCPhysBoneCollider>();
        var large = attachments.AddComponent<VRCPhysBoneCollider>();
        small.radius = .03125f;
        small.rootTransform = head;
        small.enabled = false;
        large.radius = .0625f;
        large.rootTransform = skin.rootBone;
        large.position = new Vector3(.25f, .125f, 0);
        var bone = Child(root, "Dynamics").AddComponent<VRCPhysBone>();
        bone.rootTransform = chain.transform;
        bone.ignoreTransforms.Add(ignored.transform);
        bone.colliders.Add(large);
        bone.colliders.Add(small);
        bone.pull = .375f;
        bone.pullCurve = AnimationCurve.Linear(0, .25f, 1, .75f);
        bone.endpointPosition = Vector3.up * .125f;
        bone.parameter = "SampleMotion";

        var sender = Child(root, "Sender").AddComponent<VRCContactSender>();
        sender.rootTransform = head;
        sender.collisionTags.Add("Sample");
        sender.radius = .25f;
        var receiver = Child(root, "Receiver").AddComponent<VRCContactReceiver>();
        receiver.rootTransform = skin.rootBone;
        receiver.collisionTags.Add("Sample");
        receiver.parameter = "SampleContact";
        receiver.allowOthers = false;
        receiver.allowSelf = true;
        receiver.gameObject.SetActive(false);

        var descriptor = root.GetComponent<VRCAvatarDescriptor>();
        descriptor.collider_head.transform = head;
        descriptor.collider_head.radius = .0625f;
        descriptor.collider_head.height = .15625f;
        descriptor.collider_head.position = Vector3.up * .03125f;

        var position = Child(root, "Follower").AddComponent<VRCPositionConstraint>();
        position.Sources.Add(new VRCConstraintSource(head, .75f));
        position.Sources.Add(new VRCConstraintSource(skin.rootBone, .25f));
        position.PositionOffset = Vector3.forward * .125f;
        position.GlobalWeight = .625f;
        position.AffectsPositionY = false;
        position.Locked = true;
        position.IsActive = true;

        var parent = Child(root, "ParentFollower").AddComponent<VRCParentConstraint>();
        parent.Sources.Add(new VRCConstraintSource(head, .875f, Vector3.forward, Vector3.up));
        var rotation = Child(root, "RotationFollower").AddComponent<VRCRotationConstraint>();
        rotation.Sources.Add(new VRCConstraintSource(head, .5f));
        rotation.RotationOffset = Vector3.forward * 15;
        var scale = Child(root, "ScaleFollower").AddComponent<VRCScaleConstraint>();
        for (int i = 0; i < 17; i++)
            scale.Sources.Add(new VRCConstraintSource(Child(root, "Scale" + i).transform, .5f));
        var aim = Child(root, "AimFollower").AddComponent<VRCAimConstraint>();
        aim.Sources.Add(new VRCConstraintSource(skin.rootBone, .75f));
        aim.AimAxis = Vector3.right;
        var look = Child(root, "LookFollower").AddComponent<VRCLookAtConstraint>();
        look.Sources.Add(new VRCConstraintSource(head, .625f));
        look.WorldUpTransform = skin.rootBone;
        look.UseUpTransform = true;
        look.Roll = 17;

        var hat = Child(head, "Hat");
        var chop = root.gameObject.AddComponent<VRCHeadChop>();
        chop.targetBones = new[] { new VRCHeadChop.HeadChopBone { transform = hat.transform, scaleFactor = .5f } };
    }

    public static void Verify(GameObject instance, Transform hips, Transform head)
    {
        T Single<T>() where T : Component => instance.GetComponentsInChildren<T>(true).Single();
        var joint = Single<SpringJoint>();
        var mass = joint.GetComponent<Rigidbody>();
        var box = joint.GetComponent<BoxCollider>();
        if (!mass || mass.mass != 1.25f || mass.useGravity || mass.interpolation != RigidbodyInterpolation.Interpolate ||
            mass.constraints != RigidbodyConstraints.FreezeRotationX || mass.excludeLayers.value != 1 << 31 ||
            !joint.connectedBody || joint.connectedBody != instance.transform.Find("BaseBody").GetComponent<Rigidbody>() ||
            !joint.connectedBody.isKinematic || joint.autoConfigureConnectedAnchor || joint.connectedAnchor != Vector3.up * .125f ||
            joint.spring != 42f || joint.damper != 3.5f || joint.breakTorque != 10 || !joint.enableCollision ||
            !float.IsPositiveInfinity(joint.breakForce) || !box || !box.isTrigger || box.enabled ||
            box.size != new Vector3(.25f, .5f, .125f) || box.center != Vector3.right * .25f)
            throw new InvalidDataException("Incorrect Rigidbody, SpringJoint or BoxCollider.");
        Debug.Log("HUMANOID_PHYSICS_OK");
        var followers = instance.GetComponentsInChildren<ParentConstraint>(true);
        if (followers.Length != 2 || followers.Any(f => f.sourceCount != 1))
            throw new InvalidDataException("Missing external constraint sources.");
        var pivot = followers[0].GetSource(0).sourceTransform;
        if (!pivot || pivot.IsChildOf(instance.transform) || pivot.root.name != "FixedFrame" ||
            pivot.root.childCount != 1 || pivot.root.GetChild(0).name != "Pivot" ||
            pivot.root.GetChild(0).localPosition != Vector3.up * .5f ||
            pivot.position != new Vector3(0, HumanoidSample.UseLayers ? 0 : 1, 3) ||
            followers[1].GetSource(0).sourceTransform != pivot || followers[1].GetTranslationOffset(0) != Vector3.right)
            throw new InvalidDataException("Incorrect shared external constraint reference.");
        Debug.Log("HUMANOID_ANCHORS_OK");
        var bone = Single<VRCPhysBone>();
        var colliders = instance.GetComponentsInChildren<VRCPhysBoneCollider>(true);
        if (colliders.Length != 2 || !bone.enabled || bone.rootTransform != head.Find("Chain") ||
            bone.ignoreTransforms.Single() != head.Find("Chain/Ignored") || bone.colliders.Count != 2 ||
            bone.colliders[0] != colliders[1] || bone.colliders[1] != colliders[0] ||
            colliders[0].rootTransform != head || colliders[0].enabled || colliders[0].radius != .03125f ||
            colliders[1].rootTransform != hips || !colliders[1].enabled || colliders[1].radius != .0625f ||
            colliders[1].position != new Vector3(.25f, .125f, 0))
            throw new InvalidDataException("Incorrect PhysBone roots or shared-owner collider references.");
        if (bone.pull != .375f || bone.pullCurve.length != 2 || bone.pullCurve.Evaluate(.5f) != .5f ||
            bone.endpointPosition != Vector3.up * .125f || bone.parameter != "SampleMotion")
            throw new InvalidDataException("Incorrect PhysBone settings.");
        var receiver = Single<VRCContactReceiver>();
        var sender = Single<VRCContactSender>();
        if (receiver.gameObject.activeSelf || receiver.rootTransform != hips || sender.rootTransform != head ||
            sender.radius != .25f || !sender.collisionTags.Contains("Sample") || !receiver.collisionTags.Contains("Sample") ||
            receiver.allowOthers || !receiver.allowSelf || receiver.parameter != "SampleContact")
            throw new InvalidDataException("Incorrect contacts.");
        var position = Single<VRCPositionConstraint>();
        if (!position.IsActive || position.GlobalWeight != .625f || position.Sources.Count != 2 ||
            position.Sources[0].SourceTransform != head || position.Sources[0].Weight != .75f ||
            position.Sources[1].SourceTransform != hips || position.Sources[1].Weight != .25f ||
            position.PositionOffset != Vector3.forward * .125f || position.AffectsPositionY)
            throw new InvalidDataException("Incorrect constraint sources or settings.");
        var source = Single<VRCParentConstraint>().Sources[0];
        var rotation = Single<VRCRotationConstraint>();
        var scale = Single<VRCScaleConstraint>();
        var aim = Single<VRCAimConstraint>();
        var look = Single<VRCLookAtConstraint>();
        if (source.SourceTransform != head || source.Weight != .875f || source.ParentPositionOffset != Vector3.forward ||
            source.ParentRotationOffset != Vector3.up || rotation.RotationOffset != Vector3.forward * 15 ||
            scale.Sources.Count != 17 || scale.Sources[16].SourceTransform != instance.transform.Find("Scale16") ||
            aim.Sources[0].SourceTransform != hips || aim.AimAxis != Vector3.right ||
            look.WorldUpTransform != hips || !look.UseUpTransform || look.Roll != 17)
            throw new InvalidDataException("Incorrect parent, rotation, scale, aim or look-at constraints.");
        var target = Single<VRCHeadChop>().targetBones.Single();
        if (target.transform != head.Find("Hat") || target.scaleFactor != .5f)
            throw new InvalidDataException("Incorrect VRCHeadChop target.");
        var avatar = Single<VRCAvatarDescriptor>();
        var collider = avatar.collider_head;
        if (collider.transform != head || collider.radius != .0625f || collider.height != .15625f ||
            collider.position != Vector3.up * .03125f)
            throw new InvalidDataException("Incorrect descriptor head collider.");
        using var descriptor = new SerializedObject(avatar);
        using var ids = descriptor.FindProperty("networkIDs");
        bool found = false;
        for (int i = 0; i < ids.arraySize; i++)
        {
            using var pair = ids.GetArrayElementAtIndex(i);
            using var owner = pair.FindPropertyRelative("gameObject");
            if (owner.objectReferenceValue == bone.gameObject) found = true;
        }
        if (!found) throw new InvalidDataException("Missing PhysBone network ID.");
        Debug.Log("HUMANOID_DYNAMICS_OK");
    }
}
