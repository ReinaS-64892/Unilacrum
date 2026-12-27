// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VRC.Core;
using VRC.SDKBase;
using VRC.SDKBase.Editor.Api;

namespace Unilacrum.VRChat
{
    // Network operations are confined to this SDK adapter. Offline tests use
    // an in-memory destination and never enter the SDK's publishing APIs.
    internal interface IAvatarService
    {
        string Publisher { get; }
        Task<VRCAvatar> Get(string id, CancellationToken cancel);
        Task<VRCAvatar> Reserve(VRCAvatar data, CancellationToken cancel);
        Task CheckConsent(PipelineManager manager, VRCAvatar data);
        Task<VRCAvatar> Send(VRCAvatar data, string bundle, string thumbnail, Action<string, float> progress,
            CancellationToken cancel);
    }

    internal sealed class SdkAvatarService : IAvatarService
    {
        public string Publisher
        {
            get
            {
                var user = APIUser.CurrentUser;
                if (user == null || !user.canPublishAvatars || string.IsNullOrEmpty(user.id))
                    throw new InvalidOperationException("Log into the VRChat SDK with an account that can publish avatars.");
                return user.id;
            }
        }

        public Task<VRCAvatar> Get(string id, CancellationToken cancel) =>
            VRCApi.GetAvatar(id, forceRefresh: true, cancellationToken: cancel);

        public Task<VRCAvatar> Reserve(VRCAvatar data, CancellationToken cancel) =>
            VRCApi.CreateAvatarRecord(data, cancellationToken: cancel);

        public Task CheckConsent(PipelineManager manager, VRCAvatar data) =>
            VRCCopyrightAgreement.CheckCopyrightAgreement(manager, data);

        public Task<VRCAvatar> Send(VRCAvatar data, string bundle, string thumbnail, Action<string, float> progress,
            CancellationToken cancel) => data.PendingUpload
                ? VRCApi.CreateNewAvatar(data.ID, data, bundle, thumbnail, progress, cancel)
                : VRCApi.UpdateAvatarBundle(data.ID, data, bundle, progress, cancel);
    }

    internal sealed class AvatarPublication
    {
        readonly GameObject root;
        readonly IAvatarService service;
        readonly string owner;
        readonly VRCAvatar original;

        public string Blueprint => original.ID;
        public bool NeedsThumbnail => original.PendingUpload;

        AvatarPublication(GameObject root, IAvatarService service, string owner, VRCAvatar original)
        {
            this.root = root;
            this.service = service;
            this.owner = owner;
            this.original = original;
        }

        public static void ValidateId(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.StartsWith("avtr_", StringComparison.Ordinal) ||
                !Guid.TryParseExact(id.Substring(5), "D", out var guid) || guid == Guid.Empty ||
                id != $"avtr_{guid:D}")
                throw new InvalidDataException("Invalid avatar blueprint ID.");
        }

        public static async Task<AvatarPublication> Open(GameObject root, string blueprint, IAvatarService service,
            string name, string description, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            AvatarBuilder.CheckTarget(root, blueprint);
            string owner = service.Publisher;
            bool creating = string.IsNullOrEmpty(blueprint);
            string destination = blueprint;
            if (creating)
            {
                if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("An avatar name is required.");
                // A reservation can be a partial response. Confirm it against
                // a fresh read before changing the scene or starting the build.
                var reserved = await service.Reserve(new VRCAvatar {
                    Name = name.Trim(), Description = description ?? "", ReleaseStatus = "private", Tags = new List<string>()
                }, cancel);
                destination = reserved.ID;
                cancel.ThrowIfCancellationRequested();
                AvatarBuilder.CheckTarget(root, blueprint);
                if (owner != service.Publisher)
                    throw new InvalidOperationException("The SDK account changed during reservation.");
            }
            ValidateId(destination);
            var record = await service.Get(destination, cancel);
            cancel.ThrowIfCancellationRequested();
            AvatarBuilder.CheckTarget(root, blueprint);
            if (record.ID != destination || owner != service.Publisher || record.AuthorId != owner ||
                string.IsNullOrEmpty(record.ReleaseStatus) || (record.PendingUpload && record.ReleaseStatus != "private") ||
                (creating && !record.PendingUpload))
                throw new InvalidOperationException("Could not confirm the avatar ID, owner or publication status.");
            if (creating)
            {
                // Keep the confirmed private ID for retry if the build is cancelled.
                var manager = root.GetComponent<PipelineManager>();
                Undo.RecordObject(manager, "Assign reserved VRChat avatar ID");
                manager.blueprintId = destination;
                PrefabUtility.RecordPrefabInstancePropertyModifications(manager);
            }
            return new AvatarPublication(root, service, owner, record);
        }

        void Check(VRCAvatar remote, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            AvatarBuilder.CheckTarget(root, Blueprint);
            if (owner != service.Publisher || remote.AuthorId != owner || remote.ID != Blueprint ||
                remote.PendingUpload != NeedsThumbnail || remote.Version != original.Version ||
                remote.ReleaseStatus != original.ReleaseStatus)
                throw new InvalidOperationException("The SDK account, avatar owner, version or visibility changed. Build again.");
        }

        // Read the public response fields. Avatar metadata or an Android
        // package can change without the Windows upload having succeeded.
        static IEnumerable<(string Url, int Version)> WindowsPackages(VRCAvatar avatar)
        {
            if (avatar.UnityPackages == null) yield break;
            foreach (var package in avatar.UnityPackages)
                if (package.Platform == "standalonewindows" && !string.IsNullOrEmpty(package.AssetUrl))
                    yield return (package.AssetUrl, package.AssetVersion);
        }

        public async Task Send(BuildWorkspace.VerifiedAvatar bundle, string thumbnail, Func<VRCAvatar, long, bool> confirm,
            Action<string, float> progress, CancellationToken cancel)
        {
            Check(original, cancel);
            if (NeedsThumbnail && !File.Exists(thumbnail))
                throw new InvalidDataException("A new avatar requires a thumbnail.");
            bundle.Check(Blueprint);
            if (!confirm(original, bundle.Length)) throw new OperationCanceledException();
            Check(original, cancel);
            await service.CheckConsent(root.GetComponent<PipelineManager>(), original);
            Check(original, cancel);
            var remote = await service.Get(Blueprint, cancel);
            Check(remote, cancel);
            bundle.Check(Blueprint);
            var before = new HashSet<(string, int)>(WindowsPackages(remote));
            if (!before.SetEquals(WindowsPackages(original)))
                throw new InvalidOperationException("The Windows bundle changed during this build. Build again.");
            var result = await service.Send(remote, bundle.BundlePath, NeedsThumbnail ? thumbnail : null, progress, cancel);
            bool Updated(VRCAvatar data) => data.ID == Blueprint && data.AuthorId == owner && !data.PendingUpload &&
                data.ReleaseStatus == original.ReleaseStatus && WindowsPackages(data).Any(item => !before.Contains(item));
            if (result.ID != Blueprint || !Updated(result) && !Updated(await service.Get(Blueprint, cancel)))
                throw new InvalidOperationException("The SDK did not confirm a new avatar bundle. Check the SDK before retrying.");
        }
    }
}
#endif
