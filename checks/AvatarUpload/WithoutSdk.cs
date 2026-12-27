// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System;
using System.Linq;
using UnityEditor.Compilation;
using UnityEngine;

// The standalone distribution must import without the SDK, .NET tools
// or any other package supplying references for the optional assembly.
public static class WithoutSdk
{
    public static void Check()
    {
        var names = CompilationPipeline.GetAssemblies(AssembliesType.Editor).Select(a => a.name).ToList();
        if (!names.Contains("Unilacrum.ScriptBindings.Editor") || names.Contains("Unilacrum.VRChat.Editor") ||
            names.Any(n => n.StartsWith("VRC.", StringComparison.Ordinal)) || UnilacrumScriptBindings.SdkPaths().Any())
            throw new InvalidOperationException("Unexpected assemblies in a project with no VRChat SDK.");
        Debug.Log("ULAC_UPLOAD_NO_SDK_OK");
    }
}
