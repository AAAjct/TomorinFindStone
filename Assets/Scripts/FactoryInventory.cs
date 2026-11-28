using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Entities;

namespace Tomorin
{
    public enum WorkshopItem : byte { Empty, Stone, Arm, Scanner, Crusher, Belt, Dissolver, Ladder, WoodPlatform, IndustrialArm, IndustrialScanner, IndustrialCrusher, WindTurbine, OilPump, Refinery, OilGenerator, Wire, OilPipe }

    [Serializable]
    public struct InventoryItem
    {
        public byte Slot;
        public WorkshopItem Kind;
        public bool Rotated;
    }

    public sealed partial class FactorySimulation
    {
        internal const int BagWidth = 9;
        internal const int InventorySize = SlotCount + BagWidth * BagWidth;

        private readonly Dictionary<string, EquipmentSave> equipment = new();
        private readonly Dictionary<int, EquipmentSave> carriedEquipment = new();
        internal readonly Dictionary<long, DroppedStone> EquipmentDrops = new();
        internal long NextEquipmentDrop = -1;

        [Serializable]
        public struct InventoryStoneSave
        {
            public byte Slot;
            public StoneRange Stone;
            public long ScanReady;
        }

        [Serializable]
        public sealed class EquipmentSave
        {
            public string Owner;
            public InventoryItem[] Items;
            public InventoryStoneSave[] Stones;
        }

        internal static WorkshopItem ItemFor(Device device) => (WorkshopItem)((int)device + (int)WorkshopItem.Arm);
        internal static Device DeviceFor(WorkshopItem item) => (Device)((int)item - (int)WorkshopItem.Arm);

        internal static Vector2Int Footprint(WorkshopItem kind) => kind switch
        {
            WorkshopItem.Arm => new Vector2Int(2, 2),
            WorkshopItem.Scanner => new Vector2Int(3, 2),
            WorkshopItem.Crusher => new Vector2Int(2, 2),
            WorkshopItem.Belt => new Vector2Int(1, 2),
            WorkshopItem.Dissolver => new Vector2Int(5, 5),
            WorkshopItem.Ladder => new Vector2Int(1, 2),
            WorkshopItem.WoodPlatform => new Vector2Int(2, 2),
            _ => Vector2Int.one
        };

        internal void AttachEquipment(int player, string owner)
        {
            if (!equipment.TryGetValue(owner, out var profile))
                equipment.Add(owner, profile = new EquipmentSave { Owner = owner, Items = new InventoryItem[InventorySize] });
            carriedEquipment.Add(player, profile);
            foreach (var sample in profile.Stones ?? Array.Empty<InventoryStoneSave>())
                Hold(player, sample.Slot, new HeldStone { Stone = sample.Stone, ScanReady = sample.ScanReady });
            profile.Stones = null;
        }

        internal void DetachEquipment(int player)
        {
            if (!carriedEquipment.Remove(player, out var profile))
                return;

            profile.Stones = CaptureSamples(player);
            foreach (var sample in profile.Stones)
            {
                held.Remove((player, sample.Slot), out Entity entity);
                ecs.DestroyEntity(entity);
            }
        }

        private InventoryStoneSave[] CaptureSamples(int player)
        {
            var samples = new List<InventoryStoneSave>();
            for (byte slot = 0; slot < InventorySize; slot++)
            {
                if (!held.TryGetValue((player, slot), out Entity entity))
                    continue;
                var sample = ecs.GetComponentData<HeldStone>(entity);
                samples.Add(new InventoryStoneSave { Slot = slot, Stone = sample.Stone, ScanReady = sample.ScanReady });
            }
            return samples.ToArray();
        }

        private void RestoreEquipment(FactorySave save)
        {
            foreach (var profile in save.Equipment ?? Array.Empty<EquipmentSave>())
            {
                var items = new InventoryItem[InventorySize];
                foreach (var savedItem in profile.Items ?? Array.Empty<InventoryItem>())
                {
                    var item = savedItem;
                    if (item.Slot < InventorySize &&
                        item.Kind is >= WorkshopItem.Arm and <= WorkshopItem.OilPipe)
                    {
                        // Version 1 used a horizontal belt as the default orientation.
                        if (save.Version == 1 && item.Kind == WorkshopItem.Belt)
                            item.Rotated = !item.Rotated;
                        items[item.Slot] = item;
                    }
                }
                var stones = new List<InventoryStoneSave>();
                var slots = new HashSet<byte>();
                foreach (var sample in profile.Stones ?? Array.Empty<InventoryStoneSave>())
                    if (sample.Slot < InventorySize && items[sample.Slot].Kind == WorkshopItem.Empty &&
                        sample.Stone.Count == 1 && sample.Stone.First >= 0 && sample.Stone.First < save.Mine.Total &&
                        slots.Add(sample.Slot))
                        stones.Add(sample);
                equipment[profile.Owner] = new EquipmentSave { Owner = profile.Owner, Items = items, Stones = stones.ToArray() };
            }

            foreach (var drop in save.EquipmentDrops ?? Array.Empty<DroppedStone>())
            {
                EquipmentDrops[drop.Id] = drop;
                NextEquipmentDrop = Math.Min(NextEquipmentDrop, drop.Id - 1);
            }
        }

        private EquipmentSave[] SaveEquipment()
        {
            var saved = new List<EquipmentSave>();
            var activeSamples = new Dictionary<string, InventoryStoneSave[]>();
            foreach (var player in carriedEquipment)
                activeSamples.Add(player.Value.Owner, CaptureSamples(player.Key));

            foreach (var profile in equipment.Values)
            {
                var items = new List<InventoryItem>();
                foreach (var item in profile.Items)
                    if (item.Kind != WorkshopItem.Empty)
                        items.Add(item);
                var stones = activeSamples.TryGetValue(profile.Owner, out var samples) ? samples : profile.Stones;
                if (items.Count != 0 || stones is { Length: > 0 })
                    saved.Add(new EquipmentSave { Owner = profile.Owner, Items = items.ToArray(), Stones = stones });
            }
            return saved.ToArray();
        }

        internal static Vector2Int Footprint(WorkshopItem kind, bool rotated)
        {
            Vector2Int size = Footprint(kind);
            return rotated ? new Vector2Int(size.y, size.x) : size;
        }

        private InventoryItem EntryAt(int player, int slot)
        {
            if (slot < 0 || slot >= InventorySize)
                return default;
            if (held.ContainsKey((player, slot)))
                return new InventoryItem { Slot = (byte)slot, Kind = WorkshopItem.Stone };
            return carriedEquipment.TryGetValue(player, out var profile) ? profile.Items[slot] : default;
        }

        internal WorkshopItem ItemAt(int player, int slot) => EntryAt(player, slot).Kind;

        internal InventoryItem[] Inventory(int player)
        {
            var items = new List<InventoryItem>();
            for (int slot = 0; slot < InventorySize; slot++)
            {
                var item = EntryAt(player, slot);
                if (item.Kind != WorkshopItem.Empty)
                    items.Add(item);
            }
            return items.ToArray();
        }

        private static Vector2Int BagPosition(int slot) =>
            new((slot - SlotCount) % BagWidth, (slot - SlotCount) / BagWidth);

        private static InventoryItem EntryAt(InventoryItem[] items, int slot)
        {
            if (items != null)
                foreach (var item in items)
                    if (item.Slot == slot)
                        return item;
            return default;
        }

        private static bool Fits(InventoryItem[] items, WorkshopItem item, int slot, bool rotated = false, int ignore = -1, int otherIgnore = -1)
        {
            if (slot < 0 || slot >= InventorySize)
                return false;
            if (slot < SlotCount)
                return slot == ignore || slot == otherIgnore || EntryAt(items, slot).Kind == WorkshopItem.Empty;
            Vector2Int point = BagPosition(slot);
            Vector2Int size = Footprint(item, rotated);
            if (point.x + size.x > BagWidth || point.y + size.y > BagWidth)
                return false;
            var area = new RectInt(point, size);
            if (items == null)
                return true;
            foreach (var occupied in items)
            {
                int other = occupied.Slot;
                if (other < SlotCount || other == ignore || other == otherIgnore)
                    continue;
                if (occupied.Kind != WorkshopItem.Empty &&
                    area.Overlaps(new RectInt(BagPosition(other), Footprint(occupied.Kind, occupied.Rotated))))
                    return false;
            }
            return true;
        }

        private int FindSlot(int player, WorkshopItem item, int preferred = -1)
        {
            var items = Inventory(player);
            if (Fits(items, item, preferred))
                return preferred;
            for (int slot = 0; slot < InventorySize; slot++)
                if (Fits(items, item, slot))
                    return slot;
            return -1;
        }

        internal static int QuickMoveTarget(InventoryItem[] items, InventoryItem item)
        {
            bool intoBag = item.Slot < SlotCount;
            for (int slot = intoBag ? SlotCount : 0; slot < (intoBag ? InventorySize : SlotCount); slot++)
                if (Fits(items, item.Kind, slot, item.Rotated))
                    return slot;
            return -1;
        }

        internal static bool CanMoveItem(InventoryItem[] items, InventoryItem source, int to, bool rotated, out int returnSlot)
        {
            int from = source.Slot;
            returnSlot = from;
            if (!Fits(items, source.Kind, to, rotated, from, to))
                return false;
            var target = from == to ? default : EntryAt(items, to);
            if (target.Kind == WorkshopItem.Empty)
                return true;
            if (from >= SlotCount && to >= SlotCount &&
                new RectInt(BagPosition(to), Footprint(source.Kind, rotated))
                    .Overlaps(new RectInt(BagPosition(from), Footprint(target.Kind, target.Rotated))))
                return false;
            if (!Fits(items, target.Kind, from, target.Rotated, from, to))
            {
                if (from >= SlotCount && to < SlotCount)
                {
                    for (returnSlot = SlotCount; returnSlot < InventorySize; returnSlot++)
                        if (Fits(items, target.Kind, returnSlot, target.Rotated, from, to))
                            break;
                }
                else
                    returnSlot = InventorySize;
            }
            return returnSlot < InventorySize;
        }

        internal string MoveItem(int player, int from, int to, WorkshopItem expected, bool rotated)
        {
            var source = EntryAt(player, from);
            if (source.Kind == WorkshopItem.Empty || source.Kind != expected)
                return "";
            Vector2Int size = Footprint(source.Kind);
            source.Rotated = rotated && size.x != size.y;
            var items = Inventory(player);
            if (to == -1)
                to = QuickMoveTarget(items, source);
            if (!CanMoveItem(items, source, to, source.Rotated, out int returnSlot))
                return "目标格子没有足够空间。";
            var target = from == to ? default : EntryAt(items, to);

            held.Remove((player, from), out var sourceStone);
            var targetStone = default(Entity);
            if (from != to)
                held.Remove((player, to), out targetStone);
            var equipmentSlots = carriedEquipment[player].Items;
            equipmentSlots[from] = equipmentSlots[to] = default;
            PutInventoryItem(player, to, source, sourceStone);
            if (target.Kind != WorkshopItem.Empty)
                PutInventoryItem(player, returnSlot, target, targetStone);
            return "";
        }

        private void PutInventoryItem(int player, int slot, InventoryItem item, Entity stone)
        {
            if (item.Kind == WorkshopItem.Stone)
                held.Add((player, slot), stone);
            else
            {
                item.Slot = (byte)slot;
                carriedEquipment[player].Items[slot] = item;
            }
        }

        internal string SortBag(int player)
        {
            var bag = new List<InventoryItem>();
            foreach (var item in Inventory(player))
                if (item.Slot >= SlotCount)
                    bag.Add(item);
            bag.Sort((left, right) =>
            {
                Vector2Int a = Footprint(left.Kind), b = Footprint(right.Kind);
                int byArea = (b.x * b.y).CompareTo(a.x * a.y);
                if (byArea != 0)
                    return byArea;
                int byKind = left.Kind.CompareTo(right.Kind);
                return byKind != 0 ? byKind : left.Slot.CompareTo(right.Slot);
            });

            var packed = new List<RectInt>(bag.Count);
            for (int i = 0; i < bag.Count; i++)
            {
                var item = bag[i];
                Vector2Int size = Footprint(item.Kind, item.Rotated);
                for (int slot = SlotCount; slot < InventorySize; slot++)
                {
                    var area = new RectInt(BagPosition(slot), size);
                    if (area.xMax > BagWidth || area.yMax > BagWidth || packed.Exists(other => other.Overlaps(area)))
                        continue;
                    packed.Add(area);
                    break;
                }
                if (packed.Count == i)
                    return "背包空间不足，无法重新排列。";
            }

            var stones = new Entity[bag.Count];
            var equipmentSlots = carriedEquipment[player].Items;
            for (int i = 0; i < bag.Count; i++)
            {
                int slot = bag[i].Slot;
                held.Remove((player, slot), out stones[i]);
                equipmentSlots[slot] = default;
            }
            for (int i = 0; i < bag.Count; i++)
                PutInventoryItem(player, SlotCount + packed[i].y * BagWidth + packed[i].x, bag[i], stones[i]);
            return "";
        }

        internal bool StoreEquipment(int player, WorkshopItem item)
        {
            if (!carriedEquipment.ContainsKey(player))
                return false;
            int slot = FindSlot(player, item);
            if (slot < 0)
                return false;
            PutInventoryItem(player, slot, new InventoryItem { Kind = item }, default);
            return true;
        }

        internal bool RemoveEquipment(int player, int slot, WorkshopItem item)
        {
            if (item < WorkshopItem.Arm || ItemAt(player, slot) != item)
                return false;
            carriedEquipment[player].Items[slot] = default;
            return true;
        }

        internal string Buy(int player, Device kind, bool canDrop, out bool overflow)
        {
            overflow = false;
            if (kind > Device.OilPipe || kind is Device.Scanner or Device.Dissolver || !carriedEquipment.ContainsKey(player))
                return "该商品不可购买。";
            var mine = Mine;
            if (!FactoryTechnology.CanUse(mine.Nodes, kind))
                return "请先在天赋树解锁该商品。";
            long price = BasePrice(kind, 1);
            if (mine.Money < price)
                return $"还需 {price - mine.Money:N0} 资金。";
            if (!StoreEquipment(player, ItemFor(kind)))
            {
                if (!canDrop)
                    return "没有可存放物品的格子，请靠近地面再购买。";
                overflow = true;
            }
            mine.Money -= price;
            ecs.SetComponentData(mineEntity, mine);
            return overflow ? "购买成功，物品已掉在地上。" : "购买成功。";
        }
    }
}
