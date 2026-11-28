using UnityEngine;

#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
#endif

[DisallowMultipleComponent]
public class TestAnimForModel : MonoBehaviour
{
}

#if UNITY_EDITOR
[CustomEditor(typeof(TestAnimForModel))]
internal sealed class TestAnimForModelEditor : Editor
{
    private Animator model;
    private AnimationClip clip;
    private AnimationModeDriver driver;
    private bool playing;
    private double playStart;
    private float time;

    public override void OnInspectorGUI()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            EditorGUILayout.HelpBox("请退出 Play Mode 后预览动画。", MessageType.Info);
            return;
        }

        var preview = (TestAnimForModel)target;
        var models = preview.GetComponentsInChildren<Animator>()
            .Where(animator => animator.runtimeAnimatorController != null)
            .ToArray();
        if (models.Length == 0)
        {
            StopPreview();
            EditorGUILayout.HelpBox("请添加带有 Animator Controller 的角色模型。", MessageType.Info);
            return;
        }

        int modelIndex = Mathf.Max(0, Array.IndexOf(models, model));
        string[] modelNames = models.Select(animator => animator.gameObject == preview.gameObject
            ? animator.name
            : AnimationUtility.CalculateTransformPath(animator.transform, preview.transform)).ToArray();
        Animator selectedModel = models[EditorGUILayout.Popup("模型", modelIndex, modelNames)];
        if (selectedModel != model)
        {
            StopPreview();
            model = selectedModel;
            clip = null;
        }

        var clips = model.runtimeAnimatorController.animationClips
            .Where(animation => animation != null && animation.length > 0)
            .Distinct()
            .OrderBy(animation => animation.name)
            .ToArray();
        if (clips.Length == 0)
        {
            StopPreview();
            EditorGUILayout.HelpBox("当前模型的 Animator Controller 没有可预览的动画。", MessageType.Info);
            return;
        }

        int clipIndex = Mathf.Max(0, Array.IndexOf(clips, clip));
        AnimationClip selectedClip = clips[EditorGUILayout.Popup("动画", clipIndex, clips.Select(animation => animation.name).ToArray())];
        if (selectedClip != clip)
        {
            StopPreview();
            clip = selectedClip;
        }

        bool anotherPreview = driver == null && AnimationMode.InAnimationMode();
        if (anotherPreview)
            EditorGUILayout.HelpBox("请先停止 Unity 中正在进行的其他动画预览。", MessageType.Info);

        using (new EditorGUI.DisabledScope(anotherPreview))
        {
            EditorGUI.BeginChangeCheck();
            float selectedTime = EditorGUILayout.Slider("时间（秒）", time, 0, clip.length);
            if (EditorGUI.EndChangeCheck() && StartPreview())
            {
                playing = false;
                SamplePose(selectedTime);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(playing ? "暂停" : "播放"))
                {
                    if (playing)
                        playing = false;
                    else if (StartPreview())
                    {
                        if (time >= clip.length)
                            SamplePose(0);
                        playStart = EditorApplication.timeSinceStartup - time;
                        playing = true;
                    }
                }

                using (new EditorGUI.DisabledScope(driver == null))
                {
                    if (GUILayout.Button("停止"))
                        StopPreview();
                }
            }
        }
    }

    private bool StartPreview()
    {
        if (driver != null)
            return true;
        if (AnimationMode.InAnimationMode())
            return false;

        driver = CreateInstance<AnimationModeDriver>();
        driver.hideFlags = HideFlags.HideAndDontSave;
        AnimationMode.StartAnimationMode(driver);
        EditorApplication.update += UpdatePreview;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        AssemblyReloadEvents.beforeAssemblyReload += StopPreview;
        EditorSceneManager.sceneSaving += OnSceneSaving;
        EditorSceneManager.sceneClosing += OnSceneClosing;
        return true;
    }

    private void UpdatePreview()
    {
        if (!AnimationMode.InAnimationMode(driver) || model == null || !model.gameObject.activeInHierarchy ||
            model.runtimeAnimatorController == null || clip == null)
        {
            StopPreview();
            return;
        }

        if (playing)
        {
            float elapsed = (float)(EditorApplication.timeSinceStartup - playStart);
            SamplePose(Mathf.Repeat(elapsed, clip.length));
            Repaint();
        }
    }

    private void SamplePose(float sampleTime)
    {
        AnimationMode.BeginSampling();
        try
        {
            AnimationMode.SampleAnimationClip(model.gameObject, clip, sampleTime);
        }
        finally
        {
            AnimationMode.EndSampling();
        }

        time = sampleTime;
        SceneView.RepaintAll();
    }

    private void StopPreview()
    {
        if (driver == null)
            return;

        EditorApplication.update -= UpdatePreview;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        AssemblyReloadEvents.beforeAssemblyReload -= StopPreview;
        EditorSceneManager.sceneSaving -= OnSceneSaving;
        EditorSceneManager.sceneClosing -= OnSceneClosing;
        if (AnimationMode.InAnimationMode(driver))
            AnimationMode.StopAnimationMode(driver);
        DestroyImmediate(driver);
        driver = null;
        playing = false;
        time = 0;
        SceneView.RepaintAll();
        Repaint();
    }

    private void OnDisable() => StopPreview();

    private void OnPlayModeChanged(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.ExitingEditMode)
            StopPreview();
    }

    private void OnSceneSaving(Scene scene, string path)
    {
        if (model != null && model.gameObject.scene == scene)
            StopPreview();
    }

    private void OnSceneClosing(Scene scene, bool removingScene)
    {
        if (model != null && model.gameObject.scene == scene)
            StopPreview();
    }
}
#endif
