// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using UnityEngine;
using Unilacrum.Verification;

// Compiled alongside the verifier in the disposable test project only.
public static class VerifierChecks
{
    public static void Create()
    {
        GeneratedSample.CheckTexture();
        var before = new[] { ("Material.name", "private-a"), ("Material.shader", "private-b"),
            ("Material.rawRenderQueue", "-1"), ("Shader.Queue", "private-c"),
            ("Material.inheritedRenderQueue", "2000") };
        var after = before[..];
        after[4].Item2 = "3000";
        if (VerifyUpload.Compare(before, before) != 0 || VerifyUpload.Compare(before, after) != 1)
            throw new InvalidDataException("Expected one derived queue warning.");
        void Reject((string, string)[] changed, string field)
        {
            try { VerifyUpload.Compare(before, changed); }
            catch (InvalidDataException e) when (e.Message.Contains(field) && !e.Message.Contains("private")) { return; }
            throw new InvalidDataException("Missing or unsafe field diagnostic for " + field);
        }
        for (int i = 0; i < 4; ++i)
        {
            var changed = after[..];
            changed[i].Item2 = "private-changed";
            Reject(changed, before[i].Item1);
        }
        Reject(after[..4], "Material.inheritedRenderQueue");
        Debug.Log("ULAC_VERIFIER_CHECKS_OK");
        HumanoidSample.Create();
    }
}
