using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed partial class WorkshopApp
    {
        private readonly Image[] nodeMarks = new Image[FactoryTechnology.Count];
        private readonly Image[] nodeLines = new Image[FactoryTechnology.Count];
        private WorkshopTalentPan treePan;
        private Text talentFunds, talentName, talentDetail, talentCost, facilityText;
        private Button buyTalent;
        private int selectedTalent = -1;
        private bool returnToShop;
        private uint drawnNodes = uint.MaxValue;
        private long drawnMoney = long.MinValue;

        private void BuildTalentMap()
        {
            progressPanel = Full("Talent map", screen, Tone(0x101D29));
            var viewport = Full("Map viewport", progressPanel, Color.clear);
            viewport.GetComponent<Image>().raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var map = Box("Talent branches", viewport, Middle, Vector2.zero, new Vector2(1450, 930), null);
            treePan = viewport.gameObject.AddComponent<WorkshopTalentPan>();
            treePan.Content = map;
            Vector2[] positions = new Vector2[FactoryTechnology.Count];
            positions[0] = new(-285, 260);
            positions[1] = new(-285, 110);
            positions[2] = new(-285, -85);
            positions[3] = new(-530, -85);
            for (int branch = 0; branch < 6; branch++)
            {
                float y = 335 - branch * 134;
                for (int rank = 0; rank < 3; rank++)
                    positions[4 + branch * 3 + rank] = new(245 + rank * 218, y);
            }
            for (int i = 0; i < positions.Length; i++)
            {
                int parent = FactoryTechnology.Parent(i);
                Vector2 start = parent < 0 ? Vector2.zero : positions[parent];
                Vector2 span = positions[i] - start;
                var link = Box("Prerequisite", map, Middle, start + span * .5f, new Vector2(span.magnitude, 3), Control);
                link.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(span.y, span.x) * Mathf.Rad2Deg);
                nodeLines[i] = link.GetComponent<Image>();
            }
            var hub = Box("Workshop center", map, Middle, Vector2.zero, new Vector2(166, 74), Panel);
            CenterText(hub, "工坊", 30, Ice, Vector2.zero, hub.sizeDelta);
            for (int i = 0; i < positions.Length; i++)
            {
                int id = i;
                Vector2 size = new(174, 60);
                var card = Box("Talent node", map, Middle, positions[id], size, null);
                Click(card, FactoryTechnology.Name(id), Vector2.zero, size, () =>
                {
                    selectedTalent = id;
                    RefreshTalentMap(force: true);
                });
                nodeMarks[id] = Box("Node status", card, TopLeft, Vector2.zero, new Vector2(4, 60), Ice).GetComponent<Image>();
            }

            var header = Box("Talent header", progressPanel, TopLeft, Vector2.zero, new Vector2(0, 77), Panel);
            header.anchorMax = Vector2.one;
            TextAt(header, "天赋树", 33, Ink, new Vector2(28, -12), new Vector2(190, 55));
            talentFunds = TextAt(header, "", 25, Ice, new Vector2(220, -13), new Vector2(280, 52));
            var actions = Box("Map actions", header, Vector2.one, new Vector2(-131, -16), new Vector2(105, 45), null);
            Click(actions, "返回", Vector2.zero, new Vector2(103, 44), CloseProgress);

            var footer = Box("Talent details", progressPanel, Vector2.zero, new Vector2(0, 100), new Vector2(0, 100), Panel);
            footer.anchorMax = Vector2.right;
            talentName = TextAt(footer, "", 23, Ink, new Vector2(28, -8), new Vector2(215, 38));
            talentDetail = TextAt(footer, "", 19, Muted, new Vector2(245, -8), new Vector2(555, 38));
            talentCost = TextAt(footer, "", 17, Warm, new Vector2(28, -49), new Vector2(420, 38));
            progressNotice = TextAt(footer, "", 17, Warm, new Vector2(455, -49), new Vector2(410, 38));
            var buyAnchor = Box("Buy anchor", footer, Vector2.one, new Vector2(-211, -20), new Vector2(180, 54), null);
            buyTalent = Click(buyAnchor, "购买", Vector2.zero, new Vector2(180, 54), () =>
                world.Act(new WorkRequest { Action = Work.BuyNode, Level = selectedTalent }));

            progressPanel.gameObject.SetActive(false);
        }

        private void OpenProgress()
        {
            returnToShop = AutomationOpen;
            CloseWorkshopPanels();
            world.StopBuilding();
            selectedTalent = -1;
            treePan.ResetView();
            progressNotice.text = "";
            progressPanel.gameObject.SetActive(true);
            world.InputOpen = false;
            crosshair.gameObject.SetActive(false);
            SetCursor(false);
            RefreshTalentMap(force: true);
        }

        private void CloseProgress()
        {
            progressPanel.gameObject.SetActive(false);
            CloseWorkshopPanels();
            if (returnToShop)
                ToggleWorkshopPanel(false);
        }

        private void RefreshTalentMap(bool force = false)
        {
            uint nodes = room.Status.Nodes;
            long funds = room.Status.Money;
            if (!force && drawnNodes == nodes && drawnMoney == funds)
                return;
            drawnNodes = nodes;
            drawnMoney = funds;
            talentFunds.text = $"¥ {funds:N0}";
            for (int i = 0; i < nodeMarks.Length; i++)
            {
                bool owned = FactoryTechnology.Has(nodes, i);
                int previous = FactoryTechnology.Parent(i);
                bool available = previous < 0 || FactoryTechnology.Has(nodes, previous);
                nodeMarks[i].color = owned ? Accent : available ? Ice : Muted * .50f;
                nodeLines[i].color = owned ? Accent : available ? Hover : Control;
            }
            bool selected = selectedTalent >= 0;
            buyTalent.gameObject.SetActive(selected);
            talentName.text = selected ? FactoryTechnology.Name(selectedTalent) : "";
            talentDetail.text = selected ? FactoryTechnology.Detail(selectedTalent) : "";
            talentCost.text = "";
            if (!selected)
                return;
            int parent = FactoryTechnology.Parent(selectedTalent);
            bool hasNode = FactoryTechnology.Has(nodes, selectedTalent);
            bool hasParent = parent < 0 || FactoryTechnology.Has(nodes, parent);
            long cost = FactoryTechnology.Price(selectedTalent);
            talentCost.text = hasNode ? "已解锁" : hasParent ? $"¥{cost:N0}" : $"¥{cost:N0}　需先解锁{FactoryTechnology.Name(parent)}";
            buyTalent.interactable = !hasNode && hasParent && funds >= cost;
        }

        private void RefreshFacility()
        {
            int id = world.FocusedDevice;
            bool visible = !paused && !ProgressOpen && !AutomationOpen && !BagOpen &&
                room.FacilityStates.ContainsKey(id) && room.Layouts.ContainsKey(id);
            facilityText.gameObject.SetActive(visible);
            if (!visible)
                return;
            var state = room.FacilityStates[id];
            var layout = room.Layouts[id];
            string fluid = layout.Kind switch
            {
                Device.OilPump => $"原油 {state.FluidOut}",
                Device.Refinery => $"原油 {state.FluidIn}　燃油 {state.FluidOut}",
                Device.OilGenerator => $"燃油 {state.FluidIn}　输出 {state.Output} W",
                Device.WindTurbine => $"输出上限 {state.Output} W",
                _ => state.GridSupply == 0 ? "无可用电力" : state.Powered ? state.Demand > 0 ? "运行中" : "待机" : "供电不足"
            };
            string grid = layout.Kind == Device.OilPump ? "" : $"\n可供 {state.GridSupply} W / 需求 {state.GridDemand} W";
            facilityText.text = $"{WorkshopView.Label(layout.Kind)}　{fluid}{grid}";
        }
    }

    internal sealed class WorkshopTalentPan : MonoBehaviour, IBeginDragHandler, IDragHandler, IScrollHandler
    {
        internal RectTransform Content;
        private RectTransform Viewport => (RectTransform)transform;

        internal void ResetView()
        {
            Content.anchoredPosition = Vector2.zero;
            Content.localScale = Vector3.one * .92f;
        }

        public void OnBeginDrag(PointerEventData data) { }

        public void OnDrag(PointerEventData data)
        {
            if (data.button != PointerEventData.InputButton.Left)
                return;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(Viewport, data.position, data.pressEventCamera, out var current);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(Viewport, data.position - data.delta, data.pressEventCamera, out var previous);
            Content.anchoredPosition += current - previous;
            ClampPosition();
        }

        public void OnScroll(PointerEventData data)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(Viewport, data.position, data.enterEventCamera, out var cursor);
            float old = Content.localScale.x;
            float scale = Mathf.Clamp(old * Mathf.Pow(1.12f, Mathf.Clamp(data.scrollDelta.y, -2f, 2f)), .48f, 1.65f);
            Content.anchoredPosition = cursor + (Content.anchoredPosition - cursor) * (scale / old);
            Content.localScale = Vector3.one * scale;
            ClampPosition();
        }

        private void ClampPosition()
        {
            Vector2 bounds = Content.rect.size * Content.localScale.x * .5f + Viewport.rect.size * .32f;
            Vector2 position = Content.anchoredPosition;
            Content.anchoredPosition = new Vector2(Mathf.Clamp(position.x, -bounds.x, bounds.x),
                Mathf.Clamp(position.y, -bounds.y, bounds.y));
        }
    }
}

