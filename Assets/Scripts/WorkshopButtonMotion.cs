using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tomorin
{
    [RequireComponent(typeof(Button))]
    internal sealed class WorkshopButtonMotion : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler
    {
        private Button button;
        private Vector3 restScale;
        private Tween motion;
        private bool hovered;

        private void Awake()
        {
            button = GetComponent<Button>();
            restScale = transform.localScale;
            var colors = button.colors;
            colors.pressedColor = colors.normalColor;
            button.colors = colors;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            hovered = true;
            if (button.IsInteractable())
                Animate(1.035f, .16f);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            hovered = false;
            Animate(1f, .16f);
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && button.IsInteractable())
                Animate(.975f, .09f);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left)
                Animate(hovered && button.IsInteractable() ? 1.035f : 1f, .16f);
        }

        private void Animate(float scale, float duration)
        {
            motion?.Kill();
            motion = transform.DOScale(restScale * scale, duration).SetEase(Ease.OutCubic)
                .SetUpdate(true).SetRecyclable(false);
        }

        private void OnDisable()
        {
            motion?.Kill();
            hovered = false;
            transform.localScale = restScale;
        }
    }
}
