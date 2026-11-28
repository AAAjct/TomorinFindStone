using System;
using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed class WorkshopMenu : MonoBehaviour
    {
        [SerializeField] private Button single, multiplayer, openSettings, quit;
        private Image blackout;
        private Tween fade;

        internal bool IsLeaving { get; private set; }

        internal void Bind(WorkshopApp app)
        {
            var overlay = new GameObject("Menu fade", typeof(RectTransform), typeof(Canvas),
                typeof(GraphicRaycaster), typeof(Image));
            var rect = (RectTransform)overlay.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;

            var canvas = overlay.GetComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 2;
            blackout = overlay.GetComponent<Image>();
            blackout.color = Color.black;

            foreach (var button in new[] { single, multiplayer, openSettings, quit })
                button.gameObject.AddComponent<WorkshopButtonMotion>();

            single.onClick.AddListener(app.ShowSaveSlots);
            multiplayer.onClick.AddListener(app.ShowJoin);
            openSettings.onClick.AddListener(app.ShowSettings);
            quit.onClick.AddListener(() => FadeOut(Quit));
            FadeIn();
        }

        internal void FadeIn()
        {
            IsLeaving = false;
            FadeTo(0, .65f, Ease.OutCubic, () => blackout.raycastTarget = false);
        }

        internal void FadeOut(Action complete)
        {
            if (IsLeaving)
                return;

            IsLeaving = true;
            EventSystem.current.SetSelectedGameObject(null);
            FadeTo(1, .42f, Ease.InOutSine, complete);
        }

        private void FadeTo(float opacity, float duration, Ease ease, Action complete)
        {
            fade?.Kill();
            blackout.raycastTarget = true;
            fade = blackout.DOFade(opacity, duration).SetEase(ease).SetUpdate(true)
                .SetRecyclable(false).OnComplete(() => complete());
        }

        private void OnDestroy() => fade?.Kill();

        private static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}

