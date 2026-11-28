using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Tomorin
{
    public sealed class SaveSlotPointer : MonoBehaviour, IPointerClickHandler
    {
        internal Action RightClick;

        public void OnPointerClick(PointerEventData data)
        {
            if (data.button == PointerEventData.InputButton.Right)
                RightClick?.Invoke();
        }
    }
}
