// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using UnityEditor;
using UnityEditor.XR.Management;
using UnityEngine.XR.Management;

// Only used by the disposable projects created by project.sh.
public static class LocalAvatarProject
{
    public static void Configure()
    {
        // Without a project binding the SDK tries to create the settings
        // inside its protected package during the first Editor update.
        const string asset = "Packages/com.vrchat.base/Editor/XR/XRGeneralSettings.asset";
        if (EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(
            XRGeneralSettings.k_SettingsKey, out var current) && current) return;
        var settings = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(asset);
        if (settings)
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, settings, true);
    }
}
