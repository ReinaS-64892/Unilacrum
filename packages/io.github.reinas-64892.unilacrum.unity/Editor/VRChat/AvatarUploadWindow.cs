// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception
#if UNITY_EDITOR && ULAC_VRC_BASE && ULAC_VRC_AVATARS
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VRC.Core;
using VRC.SDKBase.Editor.Api;

namespace Unilacrum.VRChat
{
    public sealed class AvatarUploadWindow : EditorWindow
    {
        const string Title = "Unilacrum Avatar";
        const string Menu = "Tools/Unilacrum/Build and Upload Selected Avatar...";
        static readonly string[] Outputs = {
            "Unilacrum の出力をそのまま使用",
            "Unity で再ビルド（原本を参照）",
            "Unity で再ビルド（ロードしたメッシュ・材質を保持）"
        };
        internal AvatarOutput Output { get; set; }
        [SerializeField] GameObject target;
        [SerializeField] string avatarName;
        [SerializeField] string description;
        string status;
        MessageType severity;
        Vector2 scroll;
        CancellationTokenSource operation;

        [MenuItem(Menu)]
        static void Open()
        {
            var selected = AvatarBuilder.Selected();
            if (!selected)
            {
                EditorUtility.DisplayDialog(Title,
                    "Hierarchy で、VRCAvatarDescriptor が付いた有効なアバターのルートを 1 つ選択してください。", "OK");
                return;
            }
            var window = GetWindow<AvatarUploadWindow>(false, Title);
            if (window.operation != null) return;
            window.minSize = new Vector2(440, 320);
            window.target = selected;
            window.avatarName = selected.name;
            window.description = "";
            window.Output = AvatarOutput.Writer;
            window.status = "";
            window.scroll = Vector2.zero;
        }

        void OnDisable() => operation?.Cancel();

        void OnGUI()
        {
            using var view = new EditorGUILayout.ScrollViewScope(scroll);
            scroll = view.scrollPosition;
            GUILayout.Space(8);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Avatar", target, typeof(GameObject), true);
            if (!target)
            {
                EditorGUILayout.HelpBox("対象がありません。Hierarchy で選択してメニューを開き直してください。", MessageType.Warning);
                return;
            }
            var manager = target.GetComponent<PipelineManager>();
            bool create = !manager || string.IsNullOrEmpty(manager.blueprintId);
            EditorGUILayout.LabelField("Blueprint ID", create ? "未設定" : manager.blueprintId);
            using (new EditorGUI.DisabledScope(operation != null || AvatarBuilder.Busy))
            {
                if (create)
                {
                    avatarName = EditorGUILayout.TextField("名前", avatarName);
                    description = EditorGUILayout.TextField("説明", description);
                    EditorGUILayout.HelpBox("新規作成は非公開です。アップロードを選ぶとサムネイルの選択後に ID を予約します。", MessageType.Info);
                }
                else
                    EditorGUILayout.HelpBox("既存アバターは公開範囲を維持して Windows 版だけを更新します。予約済みの新規 ID ではサムネイルを選択します。", MessageType.Info);
                EditorGUILayout.LabelField("検査・送信する出力");
                Output = (AvatarOutput)EditorGUILayout.Popup((int)Output, Outputs);
                if (Output == AvatarOutput.Writer)
                    GUILayout.Label("SDK でビルド → Unilacrum で再生成 → 別の Unity Editor で読み込み検査");
                else
                    EditorGUILayout.HelpBox("切り分け用です。今回生成した Bundle を読み込み、一時 Prefab から Unity で再ビルドして別の Editor で検査します。\n" +
                        (Output == AvatarOutput.UnityLoaded
                            ? "メッシュ・材質・テクスチャ・リグはロードした値を使います。コントローラーは前処理後のものを使い、シェーダーのソースと音声はプロジェクトから参照します。"
                            : "メッシュ・材質・リグなどは同じビルドの原本を使います。前処理で生成されたものは一時 Prefab 内に保持します。"), MessageType.Info);
                GUILayout.Space(6);
                if (GUILayout.Button("ビルドと検査のみ", GUILayout.Height(28))) _ = StartBuild(false);
                using (new EditorGUI.DisabledScope(create && string.IsNullOrWhiteSpace(avatarName)))
                    if (GUILayout.Button("ビルドしてアップロード…", GUILayout.Height(28))) _ = StartBuild(true);
            }
            if (!string.IsNullOrEmpty(status)) EditorGUILayout.HelpBox(status, severity);
            if (operation != null && !operation.IsCancellationRequested && GUILayout.Button("キャンセル"))
            {
                operation.Cancel();
                Report("キャンセルを要求しました。実行中の処理が終了するまでお待ちください。");
            }
        }

        void Report(string text, MessageType type = MessageType.Info)
        {
            if (!this) return;
            status = text;
            severity = type;
            Repaint();
        }

        static byte[] ChooseThumbnail()
        {
            string path = EditorUtility.OpenFilePanelWithFilters("サムネイルを選択（中央を 4:3 に切り抜き）", "",
                new[] { "PNG / JPEG", "png,jpg,jpeg" });
            if (string.IsNullOrEmpty(path)) throw new OperationCanceledException();
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            var result = new Texture2D(800, 600, TextureFormat.RGBA32, false);
            try
            {
                if (!source.LoadImage(File.ReadAllBytes(path))) throw new InvalidDataException("画像を読み込めません。");
                source.wrapMode = TextureWrapMode.Clamp;
                float ratio = source.width / (float)source.height / (800f / 600);
                float u = Mathf.Min(1, 1 / ratio), v = Mathf.Min(1, ratio);
                var pixels = new Color32[800 * 600];
                for (int y = 0; y < 600; y++)
                    for (int x = 0; x < 800; x++)
                        pixels[y * 800 + x] = source.GetPixelBilinear(.5f + ((x + .5f) / 800 - .5f) * u,
                            .5f + ((y + .5f) / 600 - .5f) * v);
                result.SetPixels32(pixels);
                return result.EncodeToPNG();
            }
            finally
            {
                DestroyImmediate(source);
                DestroyImmediate(result);
            }
        }

        static bool Confirm(VRCAvatar avatar, long length, AvatarOutput output)
        {
            string action = avatar.PendingUpload ? "新規作成" : "Windows 版を更新";
            return EditorUtility.DisplayDialog(Title,
                $"Unity での読み込み検査に成功しました。\n\n{avatar.Name}\n{avatar.ID}\n" +
                $"公開範囲　{avatar.ReleaseStatus}\n{Outputs[(int)output]}\nサイズ　{length / 1048576d:F2} MiB\n\n" +
                $"このアバターを VRChat にアップロードしますか？", action, "キャンセル");
        }

        internal async Task<bool> StartBuild(bool upload)
        {
            if (operation != null || AvatarBuilder.Busy || !target) return false;
            if (AvatarBuilder.Selected() != target)
            {
                Report("選択が変わりました。表示中のアバターを選び直すか、Tools メニューを開き直してください。", MessageType.Warning);
                return false;
            }
            operation = new CancellationTokenSource();
            var cancel = operation.Token;
            var output = Output;
            try
            {
                AvatarBuilder.CheckScene(target);
                var manager = target.GetComponent<PipelineManager>();
                byte[] thumbnail = null;
                if (upload && (!manager || string.IsNullOrEmpty(manager.blueprintId)))
                {
                    thumbnail = ChooseThumbnail();
                    if (!EditorUtility.DisplayDialog(Title,
                        $"「{avatarName}」の名前と説明を VRChat に送信し、非公開 ID を予約してシーンに設定します。\n" +
                        "ビルドや検査を中止した場合も ID は再試行用に残ります。\n" +
                        "画像と Bundle は読み込み検査と最終確認の後に送信します。", "ID を予約", "キャンセル"))
                        throw new OperationCanceledException();
                }
                if (!manager) manager = Undo.AddComponent<PipelineManager>(target);
                string id = manager.blueprintId;
                AvatarPublication publication = null;
                if (upload)
                {
                    EditorWindow.GetWindow<VRCSdkControlPanel>();
                    Report("VRChat SDK で送信先と所有者を確認しています。");
                    publication = await AvatarPublication.Open(target, id, new SdkAvatarService(), avatarName, description, cancel);
                    id = publication.Blueprint;
                    if (publication.NeedsThumbnail && thumbnail == null) thumbnail = ChooseThumbnail();
                }

                async Task Send(BuildWorkspace.VerifiedAvatar bundle)
                {
                    string image = null;
                    if (thumbnail != null)
                    {
                        image = Path.Combine(Path.GetDirectoryName(bundle.BundlePath), "thumbnail.png");
                        File.WriteAllBytes(image, thumbnail);
                    }
                    Report("検査に成功しました。送信先と SDK の同意画面を確認してください。");
                    IProgress<float> progress = new Progress<float>(f =>
                    {
                        if (operation?.Token == cancel) Report($"VRChat にアップロード中　{f:P0}");
                    });
                    await publication.Send(bundle, image, (avatar, size) => Confirm(avatar, size, output),
                        (_, value) => progress.Report(value), cancel);
                }

                await AvatarBuilder.BuildAndVerify(target, id, message => Report(message), upload ? Send : null, cancel, output);
                Report(Outputs[(int)output] + "\n" + (upload ? "Windows 版アバターのアップロードが完了しました。" :
                    "読み込み検査に成功しました。アップロードは行っていません。"));
                return true;
            }
            catch (OperationCanceledException) { Report("キャンセルしました。", MessageType.Warning); }
            catch (Exception e)
            {
                Debug.LogException(e);
                Report(e.GetBaseException().Message, MessageType.Error);
            }
            finally
            {
                operation.Dispose();
                operation = null;
                if (this) Repaint();
            }
            return false;
        }
    }
}
#endif
