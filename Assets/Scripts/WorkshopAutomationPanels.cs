using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed partial class WorkshopApp
    {
        private const int BagCell = 70;
        private const int BagLine = 2;
        private static readonly Device[] ShopDevices =
        {
            Device.Belt, Device.Crusher, Device.Feeder, Device.Ladder, Device.WoodPlatform,
            Device.WindTurbine, Device.Wire, Device.IndustrialArm, Device.IndustrialScanner, Device.IndustrialCrusher,
            Device.OilPump, Device.Refinery, Device.OilGenerator, Device.OilPipe
        };
        private static readonly string[] ShopDescriptions =
        {
            "运输石头，连接时自动过弯或补斜坡。敞开的末端会落料。",
            "自动粉碎传入的石头，每颗收入 1 块。销毁原石即获胜。",
            "正面靠近矿堆，每次抓取一颗石头送往后方出料口。",
            "靠近梯子后按 W 上爬，按 S 下爬。",
            "可站立的木平台，可悬空放置。",
            "无需燃料，通过电线向设备供电。", "每根最长 13 米。左键点选接口或添加拐点，右键撤回拐点。",
            "接电后批量从矿堆取石。", "接电后高速扫描传送带送来的石头。",
            "接电后高速粉碎，等级越高，每颗石头收入越多。", "放在固定油井上，每秒采出 2 单位原油。",
            "接电并接入原油，每秒炼出 2 单位燃油。", "消耗燃油补足风电未覆盖的负载。", "每根最长 13 米，从出料口接到进料口，右键撤回拐点。"
        };

        private RectTransform automationPanel, bagPanel, bagGrid, bagItems, dragCard, itemTooltip, progressPanel;
        private readonly List<Image> dragCells = new();
        private Image dragSlotPreview;
        private readonly Button[] shopBuyButtons = new Button[ShopDevices.Length];
        private readonly Text[] shopBuyLabels = new Text[ShopDevices.Length];
        private Text shopFunds, automationNotice, progressNotice, bagNotice, tooltipTitle, tooltipDetails;
        private RawImage dragIcon;
        private readonly List<RaycastResult> itemHits = new();
        private PointerEventData itemPointer;
        private readonly Texture2D[] itemIcons = new Texture2D[(int)WorkshopItem.OilPipe + 1];
        private InventoryItem draggedItem;
        private bool dragRotated;
        private InventoryItem[] renderedItems, lastWorkItems;
        private int dragSource = -1;
        private Vector2Int dragOffset;
        private float noticeUntil;

        internal bool WorkshopPanelShortcutPressed
        {
            get
            {
                var keyboard = Keyboard.current;
                return keyboard != null && (keyboard.tabKey.wasPressedThisFrame || keyboard.bKey.wasPressedThisFrame || keyboard.tKey.wasPressedThisFrame ||
                    keyboard.escapeKey.wasPressedThisFrame);
            }
        }

        private bool AutomationOpen => automationPanel.parent.gameObject.activeSelf;
        private bool ProgressOpen => progressPanel.gameObject.activeSelf;
        private bool BagOpen => bagPanel.parent.gameObject.activeSelf;
        private void BuildAutomationPanels()
        {
            itemPointer = new PointerEventData(EventSystem.current);
            BuildShop();
            BuildTalentMap();

            int gridSize = FactorySimulation.BagWidth * BagCell;
            bagPanel = PanelAt(screen, "Inventory", new Vector2(gridSize, gridSize));
            bagPanel.anchoredPosition = new Vector2(0, 32);
            bagGrid = Box("Backpack cells", bagPanel, TopLeft, Vector2.zero, new Vector2(gridSize, gridSize), null);
            DrawInventoryGrid(FactorySimulation.BagWidth, FactorySimulation.BagWidth);
            bagItems = Full("Inventory items", bagPanel, null);
            bagNotice = CenterText(bagPanel, "", 18, Warm, new Vector2(0, -340), new Vector2(gridSize, 38));
            dragCard = Box("Dragged item", bagPanel, TopLeft, Vector2.zero, new Vector2(BagCell, BagCell), Hover);
            dragIcon = AddItemIcon(dragCard, new Vector2(48, 48));
            dragSlotPreview = Full("Inventory slot preview", hotbar, Color.clear).GetComponent<Image>();
            CancelInventoryDrag();
            bagPanel.parent.gameObject.SetActive(false);

            itemTooltip = Box("Item information", screen, TopLeft, Vector2.zero, new Vector2(262, 123), Panel);
            Box("Information edge", itemTooltip, TopLeft, Vector2.zero, new Vector2(2, 123), Ice);
            tooltipTitle = TextAt(itemTooltip, "", 20, Ink, new Vector2(14, -6), new Vector2(234, 29));
            tooltipTitle.fontStyle = FontStyle.Bold;
            tooltipDetails = TextAt(itemTooltip, "", 16, Muted, new Vector2(14, -40), new Vector2(234, 77));
            tooltipDetails.alignment = TextAnchor.UpperLeft;
            itemTooltip.gameObject.SetActive(false);
            renderedItems = lastWorkItems = null;
            noticeUntil = 0;
        }

        private void BuildShop()
        {
            automationPanel = PanelAt(screen, "Shop", new Vector2(810, 570));
            TextAt(automationPanel, "商店", 33, Ink, new Vector2(26, -16), new Vector2(240, 50)).fontStyle = FontStyle.Bold;
            shopFunds = TextAt(automationPanel, "", 25, Ice, new Vector2(404, -17), new Vector2(285, 47));
            shopFunds.alignment = TextAnchor.MiddleRight;
            Click(automationPanel, "关闭", new Vector2(703, -24), new Vector2(81, 35), CloseWorkshopPanels);

            var scroll = Box("Shop scroll", automationPanel, TopLeft, new Vector2(26, -77), new Vector2(758, 422), null)
                .gameObject.AddComponent<ScrollRect>();
            var viewport = Box("Product viewport", (RectTransform)scroll.transform, TopLeft, Vector2.zero, new Vector2(738, 422), Color.clear);
            viewport.GetComponent<Image>().raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            var content = Box("Products", viewport, TopLeft, Vector2.zero, new Vector2(738, (ShopDevices.Length + 1) / 2 * 220 - 12), null);
            var track = Box("Vertical scrollbar", (RectTransform)scroll.transform, TopLeft, new Vector2(746, 0), new Vector2(12, 422), Control);
            track.GetComponent<Image>().raycastTarget = true;
            var slidingArea = Full("Sliding area", track, null);
            var handle = Full("Handle", slidingArea, Ice);
            handle.GetComponent<Image>().raycastTarget = true;
            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handle.GetComponent<Image>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.verticalScrollbar = scrollbar;
            scroll.scrollSensitivity = 32;

            for (int i = 0; i < ShopDevices.Length; i++)
            {
                Device device = ShopDevices[i];
                WorkshopItem kind = FactorySimulation.ItemFor(device);
                var card = Box(ItemName(kind), content, TopLeft, new Vector2(i % 2 * 375, -(i / 2) * 220), new Vector2(363, 208), Panel);
                var picture = Box("Product image", card, TopLeft, new Vector2(12, -12), new Vector2(339, 137), NightGlass);
                picture.GetComponent<Image>().raycastTarget = true;
                var icon = AddItemIcon(picture, new Vector2(132, 132));
                SetItemIcon(icon, kind, new Vector2(132, 132));
                var pointer = picture.gameObject.AddComponent<WorkshopInventoryPointer>();
                pointer.App = this;
                pointer.Item = new InventoryItem { Kind = kind };
                pointer.Scroll = scroll;
                TextAt(card, ItemName(kind), 22, Ink, new Vector2(16, -152), new Vector2(193, 50));
                shopBuyButtons[i] = Click(card, $"买入 ¥{FactorySimulation.BasePrice(device, 1):N0}", new Vector2(220, -159), new Vector2(127, 36),
                    () => world.Act(new WorkRequest { Action = Work.Buy, Device = device }));
                shopBuyLabels[i] = shopBuyButtons[i].GetComponentInChildren<Text>();
            }
            automationNotice = TextAt(automationPanel, "", 18, Warm, new Vector2(26, -509), new Vector2(758, 42));
            automationPanel.parent.gameObject.SetActive(false);
        }

        private RawImage AddItemIcon(RectTransform parent, Vector2 size)
        {
            var icon = Box("Item icon", parent, Middle, Vector2.zero, size, null).gameObject.AddComponent<RawImage>();
            icon.raycastTarget = false;
            return icon;
        }

        private void SetItemIcon(RawImage icon, WorkshopItem kind, Vector2 bounds)
        {
            if (kind != WorkshopItem.Empty)
                icon.texture = itemIcons[(int)kind] ??= Resources.Load<Texture2D>($"ItemIcons/{kind}");
            icon.enabled = kind != WorkshopItem.Empty && icon.texture != null;
            if (icon.enabled)
            {
                float scale = Mathf.Min(bounds.x / icon.texture.width, bounds.y / icon.texture.height);
                icon.rectTransform.sizeDelta = new Vector2(icon.texture.width, icon.texture.height) * scale;
            }
        }

        private void SetBagIcon(RawImage icon, InventoryItem item, Vector2 area)
        {
            Vector2 bounds = area - Vector2.one * 12;
            bool rotateIcon = item.Kind == WorkshopItem.Belt ? !item.Rotated : item.Rotated;
            if (rotateIcon)
                bounds = new Vector2(bounds.y, bounds.x);
            SetItemIcon(icon, item.Kind, bounds);
            Vector2Int footprint = FactorySimulation.Footprint(item.Kind);
            if (footprint.x != footprint.y)
                icon.rectTransform.sizeDelta = bounds;
            icon.rectTransform.localRotation = Quaternion.Euler(0, 0, rotateIcon ? -90 : 0);
        }

        private void DrawInventoryGrid(int columns, int rows)
        {
            int width = columns * BagCell;
            int height = rows * BagCell;
            for (int column = 0; column <= columns; column++)
            {
                int x = Mathf.Clamp(column * BagCell - BagLine / 2, 0, width - BagLine);
                Box("Vertical grid line", bagPanel, TopLeft, new Vector2(x, 0), new Vector2(BagLine, height), Control);
            }
            for (int row = 0; row <= rows; row++)
            {
                int y = Mathf.Clamp(row * BagCell - BagLine / 2, 0, height - BagLine);
                Box("Horizontal grid line", bagPanel, TopLeft, new Vector2(0, -y), new Vector2(width, BagLine), Control);
            }
        }

        private void RefreshBag()
        {
            var items = room.Result.Items;
            if (dragSource >= 0 || renderedItems == items)
                return;
            renderedItems = items;
            foreach (Transform child in bagItems)
            {
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }
            if (items == null)
                return;
            foreach (var item in items)
            {
                if (item.Slot < FactorySimulation.SlotCount)
                    continue;
                int slot = item.Slot - FactorySimulation.SlotCount;
                int width = FactorySimulation.BagWidth;
                var size = FactorySimulation.Footprint(item.Kind, item.Rotated);
                Vector2 at = new(slot % width * BagCell + BagLine, -(slot / width) * BagCell - BagLine);
                Vector2 dimensions = (Vector2)size * BagCell - Vector2.one * (2 * BagLine);
                var card = Box(ItemName(item.Kind), bagItems, TopLeft, at, dimensions, Panel);
                card.GetComponent<Image>().raycastTarget = true;
                Box("Item edge", card, TopLeft, Vector2.zero, new Vector2(2, dimensions.y), ItemColor(item.Kind));
                var icon = AddItemIcon(card, Vector2.zero);
                SetBagIcon(icon, item, dimensions);
                var pointer = card.gameObject.AddComponent<WorkshopInventoryPointer>();
                pointer.App = this;
                pointer.Item = item;
            }
        }

        private void RefreshAutomation()
        {
            if (lastWorkItems != room.Result.Items)
            {
                lastWorkItems = room.Result.Items;
                if (!string.IsNullOrEmpty(room.Result.Notice))
                {
                    automationNotice.text = bagNotice.text = progressNotice.text = room.Result.Notice;
                    noticeUntil = Time.unscaledTime + 4;
                }
            }
            if (Time.unscaledTime >= noticeUntil)
                automationNotice.text = bagNotice.text = progressNotice.text = "";
            if (BagOpen)
                RefreshBag();
            if (AutomationOpen)
                shopFunds.text = $"¥ {room.Status.Money:N0}";
            if (AutomationOpen)
            {
                for (int i = 0; i < ShopDevices.Length; i++)
                {
                    Device device = ShopDevices[i];
                    bool unlocked = FactoryTechnology.CanUse(room.Status.Nodes, device);
                    shopBuyButtons[i].interactable = unlocked;
                    shopBuyLabels[i].text = unlocked ? $"买入 ¥{FactorySimulation.BasePrice(device, 1):N0}" :
                        FactoryTechnology.Name(FactoryTechnology.Branch(device));
                }
            }
            if (ProgressOpen)
                RefreshTalentMap();
        }

        private void ToggleWorkshopPanel(bool inventory)
        {
            if (inventory ? BagOpen : AutomationOpen)
            {
                CloseWorkshopPanels();
                return;
            }
            CancelInventoryDrag();
            itemTooltip.gameObject.SetActive(false);
            world.StopBuilding();
            automationPanel.parent.gameObject.SetActive(!inventory);
            SetBagOpen(inventory);
            EventSystem.current.SetSelectedGameObject(null);
            world.InputOpen = false;
            crosshair.gameObject.SetActive(false);
            RefreshAutomation();
            SetCursor(false);
        }

        private void CloseWorkshopPanels()
        {
            CancelInventoryDrag();
            automationPanel.parent.gameObject.SetActive(false);
            SetBagOpen(false);
            itemTooltip.gameObject.SetActive(false);
            EventSystem.current.SetSelectedGameObject(null);
            world.InputOpen = true;
            crosshair.gameObject.SetActive(true);
            SetCursor(true);
        }

        internal void BeginInventoryDrag(InventoryItem item, RectTransform source, PointerEventData pointer)
        {
            if (pointer.button != PointerEventData.InputButton.Left || !BagOpen || item.Kind == WorkshopItem.Empty ||
                world.ItemAt(item.Slot) != item.Kind)
                return;
            dragSource = item.Slot;
            draggedItem = item;
            dragRotated = item.Rotated;
            itemTooltip.gameObject.SetActive(false);
            dragOffset = Vector2Int.zero;
            if (item.Slot >= FactorySimulation.SlotCount &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(source, pointer.pressPosition, pointer.pressEventCamera, out var start))
                dragOffset = new Vector2Int(Mathf.FloorToInt((start.x + BagLine) / BagCell),
                    Mathf.FloorToInt((-start.y + BagLine) / BagCell));
            UpdateDragAppearance();
            dragCard.gameObject.SetActive(true);
            MoveInventoryDrag(pointer);
        }

        private void UpdateDragAppearance()
        {
            var size = FactorySimulation.Footprint(draggedItem.Kind, dragRotated);
            dragCard.sizeDelta = (Vector2)size * BagCell;
            var item = draggedItem;
            item.Rotated = dragRotated;
            SetBagIcon(dragIcon, item, dragCard.sizeDelta);
        }

        internal void MoveInventoryDrag(PointerEventData pointer)
        {
            if (pointer.button == PointerEventData.InputButton.Left)
                PositionInventoryDrag(pointer.position);
        }

        private void PositionInventoryDrag(Vector2 pointer)
        {
            if (dragSource >= 0 && RectTransformUtility.ScreenPointToLocalPointInRectangle(bagPanel, pointer, null, out var local))
            {
                dragCard.anchoredPosition = local + new Vector2(bagPanel.rect.width / 2, -bagPanel.rect.height / 2) +
                    new Vector2(-dragOffset.x - .5f, dragOffset.y + .5f) * BagCell;
                PreviewInventoryDrag(pointer);
            }
        }

        private int InventoryDragTarget(Vector2 pointer, out Vector2Int origin)
        {
            origin = default;
            for (int i = 0; i < slotFrames.Length; i++)
                if (RectTransformUtility.RectangleContainsScreenPoint(slotFrames[i].rectTransform, pointer))
                    return i;
            if (!RectTransformUtility.RectangleContainsScreenPoint(bagGrid, pointer) ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(bagGrid, pointer, null, out var local))
                return -1;
            int width = FactorySimulation.BagWidth;
            origin = new Vector2Int(Mathf.FloorToInt(local.x / BagCell), Mathf.FloorToInt(-local.y / BagCell)) - dragOffset;
            var target = dragSource < FactorySimulation.SlotCount ? PointedItem(pointer) : null;
            if (target != null && target.Item.Slot >= FactorySimulation.SlotCount)
            {
                int cell = target.Item.Slot - FactorySimulation.SlotCount;
                origin = new Vector2Int(cell % width, cell / width);
            }
            return origin.x >= 0 && origin.x < width && origin.y >= 0 && origin.y < width
                ? FactorySimulation.SlotCount + origin.y * width + origin.x : -1;
        }

        private void PreviewInventoryDrag(Vector2 pointer)
        {
            int to = InventoryDragTarget(pointer, out var origin);
            bool allowed = to >= 0 && FactorySimulation.CanMoveItem(room.Result.Items, draggedItem, to, dragRotated, out _);
            Color tint = allowed ? new Color(.24f, .95f, .45f, .43f) : new Color(1f, .25f, .23f, .48f);
            bool onHotbar = to >= 0 && to < FactorySimulation.SlotCount;
            if (onHotbar)
            {
                dragSlotPreview.rectTransform.SetParent(slotFrames[to].rectTransform, false);
                dragSlotPreview.color = tint;
            }
            dragSlotPreview.gameObject.SetActive(onHotbar);
            int used = 0;
            if (!onHotbar && RectTransformUtility.RectangleContainsScreenPoint(bagGrid, pointer))
            {
                int width = FactorySimulation.BagWidth;
                var size = FactorySimulation.Footprint(draggedItem.Kind, dragRotated);
                for (int y = Mathf.Max(0, origin.y); y < Mathf.Min(width, origin.y + size.y); y++)
                    for (int x = Mathf.Max(0, origin.x); x < Mathf.Min(width, origin.x + size.x); x++)
                    {
                        if (used == dragCells.Count)
                            dragCells.Add(Box("Inventory cell preview", bagPanel, TopLeft, Vector2.zero,
                                Vector2.one * (BagCell - 2 * BagLine), tint).GetComponent<Image>());
                        var cell = dragCells[used++];
                        cell.color = tint;
                        cell.rectTransform.anchoredPosition = new Vector2(x * BagCell + BagLine, -y * BagCell - BagLine);
                        cell.gameObject.SetActive(true);
                    }
            }
            for (int i = used; i < dragCells.Count; i++)
                dragCells[i].gameObject.SetActive(false);
        }

        internal void EndInventoryDrag(InventoryItem item, PointerEventData pointer)
        {
            if (pointer.button != PointerEventData.InputButton.Left || dragSource != item.Slot)
                return;
            int to = InventoryDragTarget(pointer.position, out _);
            if (to >= 0 && (to != item.Slot || dragRotated != item.Rotated) &&
                FactorySimulation.CanMoveItem(room.Result.Items, item, to, dragRotated, out _))
                MoveItem(item, to, dragRotated);
            else if (to < 0 && !RectTransformUtility.RectangleContainsScreenPoint(bagPanel, pointer.position) &&
                !RectTransformUtility.RectangleContainsScreenPoint(hotbar, pointer.position))
                DropInventoryItem(item);
            CancelInventoryDrag();
        }

        private void DropInventoryItem(InventoryItem item) =>
            world.Act(new WorkRequest { Action = Work.Drop, From = item.Slot, Item = item.Kind });

        private void MoveItem(InventoryItem item, int to, bool rotated) =>
            world.Act(new WorkRequest { Action = Work.MoveItem, From = item.Slot, To = to, Item = item.Kind, Rotated = rotated });

        private void SetBagOpen(bool active)
        {
            var shade = bagPanel.parent;
            shade.gameObject.SetActive(active);
            hotbar.SetParent(active ? shade : hud, false);
            foreach (var frame in slotFrames)
                frame.raycastTarget = active;
            RefreshHud();
        }

        private WorkshopInventoryPointer PointedItem(Vector2 position)
        {
            itemHits.Clear();
            itemPointer.position = position;
            EventSystem.current.RaycastAll(itemPointer, itemHits);
            return itemHits.Count == 0 ? null : itemHits[0].gameObject.GetComponentInParent<WorkshopInventoryPointer>();
        }

        private void UpdateItemInteraction(Keyboard keyboard, Mouse mouse)
        {
            if ((!BagOpen && !AutomationOpen) || mouse == null)
            {
                itemTooltip.gameObject.SetActive(false);
                return;
            }
            Vector2 position = mouse.position.ReadValue();
            if (dragSource >= 0)
            {
                if ((keyboard?.rKey.wasPressedThisFrame ?? false) || mouse.rightButton.wasPressedThisFrame)
                {
                    Vector2Int size = FactorySimulation.Footprint(draggedItem.Kind, dragRotated);
                    if (size.x != size.y)
                    {
                        dragOffset = dragRotated ? new Vector2Int(dragOffset.y, size.x - 1 - dragOffset.x) :
                            new Vector2Int(size.y - 1 - dragOffset.y, dragOffset.x);
                        dragRotated = !dragRotated;
                        UpdateDragAppearance();
                    }
                }
                PositionInventoryDrag(position);
                return;
            }

            var pointed = PointedItem(position);
            if (BagOpen && keyboard != null && Application.isFocused && !WorkshopPanelShortcutPressed)
            {
                if (keyboard.rKey.wasPressedThisFrame)
                    world.Act(new WorkRequest { Action = Work.SortBag });
                else if (keyboard.qKey.wasPressedThisFrame && pointed != null && pointed.Item.Kind != WorkshopItem.Empty)
                    DropInventoryItem(pointed.Item);
            }

            bool show = pointed != null && pointed.Item.Kind != WorkshopItem.Empty;
            itemTooltip.gameObject.SetActive(show);
            if (!show || !RectTransformUtility.ScreenPointToLocalPointInRectangle(screen, position, null, out var local))
                return;
            var item = pointed.Item;
            tooltipTitle.text = ItemName(item.Kind);
            Vector2Int footprint = FactorySimulation.Footprint(item.Kind, item.Rotated);
            string description = item.Kind == WorkshopItem.Stone ? StoneDescription(item.Slot) :
                ItemDescription(FactorySimulation.DeviceFor(item.Kind));
            tooltipDetails.text = $"{footprint.x} × {footprint.y}\n{description}";
            itemTooltip.SetAsLastSibling();
            itemTooltip.anchoredPosition = new Vector2(
                Mathf.Clamp(local.x - screen.rect.xMin + 16, 0, screen.rect.width - itemTooltip.rect.width),
                Mathf.Clamp(local.y - screen.rect.yMax + 12, itemTooltip.rect.height - screen.rect.height, 0));
        }

        private string StoneDescription(int slot)
        {
            if (slot < FactorySimulation.SlotCount && room.Result.Slots != null)
                return room.Result.Slots[slot];
            return "矿石样本";
        }

        private static string ItemDescription(Device device)
        {
            int index = System.Array.IndexOf(ShopDevices, device);
            return index >= 0 ? ShopDescriptions[index] :
                device == Device.Scanner ? "扫描石头样本，识别原石。" : "处理石头，每颗收入 1 块。";
        }

        internal void ClickInventoryItem(InventoryItem item)
        {
            if (!BagOpen || dragSource >= 0 || item.Kind == WorkshopItem.Empty || world.ItemAt(item.Slot) != item.Kind)
                return;
            if (Keyboard.current?.shiftKey.isPressed ?? false)
                MoveItem(item, -1, item.Rotated);
            else if (item.Slot >= FactorySimulation.SlotCount && item.Kind >= WorkshopItem.Arm)
            {
                CloseWorkshopPanels();
                world.BeginPlacement(item);
            }
        }

        private void CancelInventoryDrag()
        {
            dragSource = -1;
            dragCard.gameObject.SetActive(false);
            dragSlotPreview.gameObject.SetActive(false);
            foreach (var cell in dragCells)
                cell.gameObject.SetActive(false);
        }

        private static string ItemName(WorkshopItem item) => item == WorkshopItem.Stone ? "石头" : WorkshopView.Label(FactorySimulation.DeviceFor(item));

        private static Color ItemColor(WorkshopItem item) => item switch
        {
            WorkshopItem.Arm => Warm,
            WorkshopItem.Belt => Muted,
            WorkshopItem.Dissolver => Accent,
            _ => Ice
        };
    }
}
