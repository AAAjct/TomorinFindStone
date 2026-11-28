using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed class WorkshopInventoryPointer : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler, IInitializePotentialDragHandler
    {
        internal WorkshopApp App;
        internal InventoryItem Item;
        internal ScrollRect Scroll;

        public void OnInitializePotentialDrag(PointerEventData data)
        {
            if (Scroll != null)
                Scroll.OnInitializePotentialDrag(data);
        }

        public void OnBeginDrag(PointerEventData data)
        {
            if (Scroll != null)
                Scroll.OnBeginDrag(data);
            else
                App.BeginInventoryDrag(Item, (RectTransform)transform, data);
        }

        public void OnPointerClick(PointerEventData data)
        {
            if (Scroll == null && !data.dragging && data.button == PointerEventData.InputButton.Left)
                App.ClickInventoryItem(Item);
        }

        public void OnDrag(PointerEventData data)
        {
            if (Scroll != null)
                Scroll.OnDrag(data);
            else
                App.MoveInventoryDrag(data);
        }

        public void OnEndDrag(PointerEventData data)
        {
            if (Scroll != null)
                Scroll.OnEndDrag(data);
            else
                App.EndInventoryDrag(Item, data);
        }
    }
}
