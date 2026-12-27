// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
using System.IO;
using UnityEngine;
using Unilacrum;
using Unilacrum.Unity;

public sealed class UnilacrumLoader : MonoBehaviour
{
    [SerializeField] private TextAsset package;
    [SerializeField] private Shader solidColorShader;
    private ExportResult instance;

    private void Start()
    {
        if (!package)
        {
            Debug.LogError("Assign a .ulac.bytes file.", this);
            return;
        }
        using var stream = new MemoryStream(package.bytes, writable: false);
        instance = UnityScene.Export(ScenePackage.Read(stream), transform, solidColorShader);
    }

    private void OnDestroy() => instance?.Dispose();
}
