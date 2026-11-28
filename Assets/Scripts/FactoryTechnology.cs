using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace Tomorin
{
    internal static class FactoryTechnology
    {
        internal const int Move = 4, Jump = 7, Productivity = 10, Industry = 13, Wind = 16, Oil = 19;
        internal const int Count = 22;
        private static readonly long[] Prices =
        {
            120, 900, 75000, 4000000, 60, 350, 1800, 65, 400, 2100, 100, 900, 6000,
            35, 1500, 25000, 25, 850, 12000, 500, 3500, 45000
        };
        private static readonly string[] Names =
        {
            "快速扫描", "扩容", "基础设备 II", "基础设备 III", "移动速度", "跳跃高度",
            "生产力", "工业设备", "风力发电", "油力发电"
        };
        private static readonly string[] Ranks = { "I", "II", "III" };
        private static readonly float[] MoveScale = { 1, 1.10f, 1.20f, 1.30f };
        private static readonly float[] JumpScale = { 1, 1.10f, 1.20f, 1.35f };

        internal static bool Has(uint nodes, int id) => id >= 0 && id < Count && (nodes & (1u << id)) != 0;
        internal static int Rank(uint nodes, int branch) =>
            Has(nodes, branch + 2) ? 3 : Has(nodes, branch + 1) ? 2 : Has(nodes, branch) ? 1 : 0;
        internal static int Parent(int id) => id < Move ? id == 3 ? 2 : -1 :
            id == Oil ? Wind : (id - Move) % 3 == 0 ? -1 : id - 1;
        internal static long Price(int id) => Prices[id];
        internal static string Name(int id) => id < Move ? Names[id] :
            $"{Names[4 + (id - Move) / 3]} {Ranks[(id - Move) % 3]}";
        internal static float Speed(uint nodes) => MoveScale[Rank(nodes, Move)];
        internal static float Height(uint nodes) => JumpScale[Rank(nodes, Jump)];
        internal static uint Legacy(int tech, int talents) =>
            (uint)(talents & 3) | (tech >= 2 ? 4u : 0) | (tech >= 3 ? 8u : 0);

        internal static string Detail(int id)
        {
            int rank = (id - Move) % 3;
            if (id < Move)
                return id switch { 0 => "手动扫描缩短至 0.4 秒", 1 => "石料缓冲容量翻倍", _ => "解锁基础设备升级" };
            return ((id - Move) / 3) switch
            {
                0 => $"步行和跑步速度 +{(rank + 1) * 10}%",
                1 => $"跳跃高度 +{(rank == 2 ? 35 : (rank + 1) * 10)}%",
                2 => $"工业机械臂每轮取料 +{(rank == 2 ? 100 : (rank + 1) * 25)}%",
                3 => $"工业机械臂每轮 {FactorySimulation.IndustrialBatch(rank + 1)} 颗，粉碎每颗 ¥{FactorySimulation.IndustrialPayout(rank + 1)}",
                4 => $"风机输出 {FactorySimulation.WindWatts(rank + 1)} W" + (rank == 0 ? "，解锁电线" : ""),
                _ => $"油机输出 {FactorySimulation.OilWatts(rank + 1)} W" + (rank == 0 ? "，解锁采油机、炼油机和油管" : "")
            };
        }

        internal static int Branch(Device kind) => kind switch
        {
            Device.IndustrialArm or Device.IndustrialScanner or Device.IndustrialCrusher => Industry,
            Device.WindTurbine or Device.Wire => Wind,
            Device.OilPump or Device.Refinery or Device.OilGenerator or Device.OilPipe => Oil,
            _ => -1
        };
        internal static bool CanUse(uint nodes, Device kind, int level = 1) =>
            Branch(kind) < 0 || Has(nodes, Branch(kind) + level - 1);
    }

    public sealed partial class FactorySimulation
    {
        internal static readonly Vector3[] OilWells = { new(-12, 0, 5), new(12, 0, 5), new(21, 0, -5) };
        private static readonly int[] WindCapacity = { 60, 140, 300 };
        private static readonly int[] OilCapacity = { 120, 300, 720 };
        private static readonly int[] ArmBatch = { 4, 12, 36 };
        private static readonly int[] CrusherPayout = { 2, 3, 5 };
        private static readonly int[] IndustrialRates = { 80, 1600, 8000 };
        private static readonly int[] IndustrialDemand = { 12, 24, 48 };
        private static readonly int[] CrusherDemand = { 18, 36, 72 };
        private const int FluidCapacity = 20, FuelEnergy = 360 * TickRate;
        internal const float LinkReach = 13f;
        internal const float MaxLinkLength = 13f, MinLinkSegmentLength = .15f;
        internal const float LinkLengthTolerance = .001f;
        internal const int MaxLinkWaypoints = 8;
        internal const int MaxLinks = 384;
        private int linkCount;
        private readonly Dictionary<int, Vector3[]> linkWaypoints = new();
        private readonly Dictionary<int, int> gridParents = new();
        private readonly Dictionary<int, int> windBudget = new(), oilBudget = new(), gridDemand = new(), gridSupply = new(), initialOil = new();
        private readonly Dictionary<int, int> oilAvailable = new();
        private readonly Dictionary<int, FacilityState> facilities = new();
        internal IReadOnlyDictionary<int, FacilityState> Facilities => facilities;
        internal event Action<int, long, ProductionCue> Produced;

        internal static int WindWatts(int level) => WindCapacity[level - 1];
        internal static int OilWatts(int level) => OilCapacity[level - 1];
        internal static int IndustrialBatch(int level) => ArmBatch[level - 1];
        internal static int IndustrialPayout(int level) => CrusherPayout[level - 1];
        internal static bool IsArm(Device kind) => kind is Device.Feeder or Device.IndustrialArm;
        internal static bool IsCrusher(Device kind) => kind is Device.Crusher or Device.IndustrialCrusher;
        internal static bool IsScanner(Device kind) => kind is Device.Scanner or Device.IndustrialScanner;
        internal static bool IsLink(Device kind) => kind is Device.Wire or Device.OilPipe;
        internal static bool IsGenerator(Device kind) => kind is Device.WindTurbine or Device.OilGenerator;
        internal static bool IsFluid(Device kind) => kind is Device.OilPump or Device.Refinery or Device.OilGenerator;
        internal static bool UsesPower(Device kind) =>
            kind is Device.Refinery or Device.IndustrialArm or Device.IndustrialScanner or Device.IndustrialCrusher;
        internal static bool CanUpgrade(Device kind) =>
            !IsLink(kind) && kind is not (Device.Belt or Device.Ladder or Device.WoodPlatform or Device.OilPump or Device.Refinery);
        internal static Vector3 Socket(DeviceLayout layout, bool oil, bool output) => oil
            ? layout.Position + layout.Rotation * new Vector3(0, .4f, output ? .83f : -.83f)
            : layout.Position + layout.Rotation * new Vector3(0, 1.05f, .25f);
        internal static bool CanLinkFrom(Device link, Device station) => link == Device.Wire
            ? IsGenerator(station) || UsesPower(station) : station is Device.OilPump or Device.Refinery;
        internal static bool ValidLink(Device link, Device from, Device to) => link == Device.Wire
            ? CanLinkFrom(link, from) && CanLinkFrom(link, to)
            : (from, to) is (Device.OilPump, Device.Refinery) or (Device.Refinery, Device.OilGenerator);
        internal static bool CanStartLink(Device kind, DeviceLayout source, IEnumerable<DeviceLayout> layouts) =>
            IsLink(source.Kind)
                ? source.Kind == kind && source.LinkTo == 0 && !layouts.Any(link => link.LinkFrom == source.Id)
                : CanLinkFrom(kind, source.Kind) && (kind != Device.OilPipe ||
                    !layouts.Any(link => link.Kind == kind && link.LinkFrom == source.Id));

        internal static bool CanFinishLink(Device kind, DeviceLayout origin, DeviceLayout target,
            IEnumerable<DeviceLayout> layouts, Func<int, DeviceLayout> find)
        {
            if (origin.Id == 0 || target.Id == 0 || target.Id == origin.Id || !ValidLink(kind, origin.Kind, target.Kind))
                return false;
            foreach (var link in layouts)
            {
                if (link.Kind != kind || link.LinkTo == 0)
                    continue;
                if (kind == Device.OilPipe && link.LinkTo == target.Id)
                    return false;
                if (kind == Device.Wire && (link.LinkTo == target.Id || link.LinkTo == origin.Id))
                {
                    int other = LinkOrigin(kind, find(link.LinkFrom), find).Id;
                    if (other == (link.LinkTo == target.Id ? origin.Id : target.Id))
                        return false;
                }
            }
            return true;
        }

        internal static DeviceLayout LinkOrigin(Device kind, DeviceLayout source, Func<int, DeviceLayout> find)
        {
            while (source.Id != 0 && source.Kind == kind && source.LinkTo == 0 && source.LinkFrom < source.Id)
                source = find(source.LinkFrom);
            return source.Id != 0 && CanLinkFrom(kind, source.Kind) ? source : default;
        }

        private DeviceLayout LinkDevice(int id) => ContainsDevice(id) ? Layout(id) : default;

        internal static bool WithinLinkReach(Vector3 a, Vector3 b) => (a - b).sqrMagnitude <= LinkReach * LinkReach;
        internal Vector3[] GetLinkWaypoints(int id) => linkWaypoints.GetValueOrDefault(id);

        internal static float LinkThickness(Device kind) => kind == Device.Wire ? .055f : .12f;
        private static float LinkRadius(Device kind) => LinkThickness(kind) * .71f;

        internal static bool OverlapsExistingUtility(DeviceLayout placement, Vector3 start, Vector3 end,
            DeviceLayout line, Vector3[] waypoints)
        {
            float radius = LinkRadius(line.Kind);
            foreach (var (lineStart, lineEnd) in line.Sections(waypoints))
                if (placement.OverlapsUtility(start, end, lineStart, lineEnd, radius))
                    return true;
            return false;
        }

        internal static bool LinkSectionBlocked(StonePile quarry, IEnumerable<DeviceLayout> layouts,
            Func<int, Vector3[]> routes, Device kind, Vector3 start, Vector3 end, int source, int target)
        {
            float radius = LinkRadius(kind);
            float verticalClearance = LinkThickness(kind) * .5f;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, end) / StonePile.Cell));
            for (int i = 0; i <= steps; i++)
            {
                Vector3 point = Vector3.Lerp(start, end, (float)i / steps);
                if (point.y - verticalClearance < (quarry?.SurfaceHeight(point, radius) ?? 0))
                    return true;
            }

            foreach (var other in layouts.Concat(ManualStations))
            {
                if (IsLink(other.Kind))
                {
                    foreach (var (a, b) in other.Sections(routes?.Invoke(other.Id)))
                    {
                        Vector3 lineStart = start, lineEnd = end;
                        if (source != 0 && (source == other.Id || source == other.LinkFrom || source == other.LinkTo) &&
                            (start == a || start == b))
                            lineStart = Vector3.MoveTowards(start, end, .22f);
                        if (target != 0 && (target == other.LinkFrom || target == other.LinkTo) && (end == a || end == b))
                            lineEnd = Vector3.MoveTowards(end, start, .22f);
                        if (LinksOverlap(lineStart, lineEnd, a, b, radius + LinkRadius(other.Kind)))
                            return true;
                    }
                }
                else if (other.Id == 0 || other.Id != source && other.Id != target)
                    foreach (var (a, b) in other.Sections())
                        if (other.OverlapsUtility(a, b, start, end, radius))
                            return true;
            }
            return false;
        }

        private static bool LinksOverlap(Vector3 start, Vector3 end, Vector3 a, Vector3 b, float clearance)
        {
            float limit = clearance * clearance;
            Vector3 u = end - start, v = b - a, offset = start - a;
            float uu = u.sqrMagnitude, vv = v.sqrMagnitude, uv = Vector3.Dot(u, v);
            float determinant = uu * vv - uv * uv;
            if (determinant > .000001f)
            {
                float du = Vector3.Dot(u, offset), dv = Vector3.Dot(v, offset);
                float s = (uv * dv - vv * du) / determinant, t = (uu * dv - uv * du) / determinant;
                if (s >= 0 && s <= 1 && t >= 0 && t <= 1 && (offset + s * u - t * v).sqrMagnitude < limit)
                    return true;
            }
            bool Near(Vector3 point, Vector3 origin, Vector3 span, float length)
            {
                Vector3 delta = point - origin;
                float along = Mathf.Clamp01(Vector3.Dot(delta, span) / Mathf.Max(.000001f, length));
                return (delta - along * span).sqrMagnitude < limit;
            }
            return Near(start, a, v, vv) || Near(end, a, v, vv) || Near(a, start, u, uu) || Near(b, start, u, uu);
        }
        internal static bool TryOilWell(Vector3 position, out Vector3 well)
        {
            foreach (Vector3 candidate in OilWells)
                if ((candidate - position).sqrMagnitude <= 1.5f * 1.5f)
                {
                    well = candidate;
                    return true;
                }
            well = default;
            return false;
        }

        internal string BuyNode(int id)
        {
            var mine = Mine;
            if (id < 0 || id >= FactoryTechnology.Count || FactoryTechnology.Has(mine.Nodes, id))
                return "这个节点已解锁或不可用。";
            int parent = FactoryTechnology.Parent(id);
            if (parent >= 0 && !FactoryTechnology.Has(mine.Nodes, parent))
                return $"需要先解锁{FactoryTechnology.Name(parent)}。";
            long cost = FactoryTechnology.Price(id);
            if (mine.Money < cost)
                return $"还需 {cost - mine.Money:N0} 资金。";
            mine.Money -= cost;
            mine.Nodes |= 1u << id;
            if (id is 0 or 1)
                mine.Talents |= 1 << id;
            if (id is 2 or 3)
                mine.Tech = id;
            ecs.SetComponentData(mineEntity, mine);
            Produced?.Invoke(0, 0, ProductionCue.Unlock);
            return $"已解锁{FactoryTechnology.Name(id)}。";
        }

        internal string Connect(int player, int slot, Device kind, int from, int to, Vector3 freeEnd, Vector3 worker,
            Vector3[] waypoints)
        {
            var mine = Mine;
            if (!IsLink(kind) || !FactoryTechnology.CanUse(mine.Nodes, kind) || ItemAt(player, slot) != ItemFor(kind) ||
                from == 0 || from == to || !ContainsDevice(from) || to != 0 && !ContainsDevice(to) || linkCount >= MaxLinks)
                return "无法连接这两个接口。";
            var source = Layout(from);
            var target = LinkDevice(to);
            var existing = simulationOrder.Select(Layout);
            var origin = LinkOrigin(kind, source, LinkDevice);
            bool oil = kind == Device.OilPipe;
            Vector3 start = IsLink(source.Kind) ? source.End : Socket(source, oil, true);
            Vector3 end = to == 0 ? freeEnd : Socket(target, oil, false);
            if (!CanStartLink(kind, source, existing) || origin.Id == 0 ||
                (to == 0 ? !Quarry.WithinBuildBounds(end) : !CanFinishLink(kind, origin, target, existing, LinkDevice)) ||
                !WithinLinkReach(worker, start) || !WithinLinkReach(worker, end))
                return "接口类型或连接距离不符合要求。";
            var layout = new DeviceLayout { Id = mine.NextId, Kind = kind, Level = 1, Position = start, End = end,
                LinkFrom = from, LinkTo = to };
            if (waypoints is { Length: > MaxLinkWaypoints })
                return "线路拐点过多。";
            if (waypoints != null)
            {
                foreach (Vector3 waypoint in waypoints)
                    if (!Quarry.WithinBuildBounds(waypoint) || !WithinLinkReach(worker, waypoint))
                        return "线路拐点超出建造范围。";
            }
            float length = 0;
            foreach (var (segmentStart, segmentEnd) in layout.Sections(waypoints))
            {
                float segmentLength = Vector3.Distance(segmentStart, segmentEnd);
                if (segmentLength < MinLinkSegmentLength)
                    return "线路有一段过短。";
                length += segmentLength;
            }
            if (length > MaxLinkLength + LinkLengthTolerance)
                return $"每根线路总长不能超过 {MaxLinkLength:0} 米。";
            int section = 0;
            foreach (var (segmentStart, segmentEnd) in layout.Sections(waypoints))
            {
                if (LinkSectionBlocked(Quarry, existing, GetLinkWaypoints, kind, segmentStart, segmentEnd,
                    section == 0 ? from : 0, section == (waypoints?.Length ?? 0) ? to : 0))
                    return "线路与设备或地形相交。";
                section++;
            }
            AddDevice(layout, BasePrice(kind, 1), Array.Empty<StoneRange>());
            if (waypoints is { Length: > 0 })
                linkWaypoints.Add(layout.Id, waypoints);
            mine.NextId++;
            RemoveEquipment(player, slot, ItemFor(kind));
            ecs.SetComponentData(mineEntity, mine);
            LayoutRevision++;
            return "";
        }

        private int GridRoot(int id)
        {
            while (gridParents.TryGetValue(id, out int parent) && parent != id)
                id = parent;
            return id;
        }

        private void RunUtilities(MineState mine)
        {
            gridParents.Clear();
            windBudget.Clear();
            oilBudget.Clear();
            initialOil.Clear();
            gridDemand.Clear();
            gridSupply.Clear();
            oilAvailable.Clear();
            facilities.Clear();
            foreach (int id in simulationOrder)
            {
                var layout = Layout(id);
                if (layout.Kind == Device.Wire && layout.LinkTo != 0)
                    gridParents[GridRoot(layout.LinkTo)] = GridRoot(LinkOrigin(Device.Wire, Layout(layout.LinkFrom), LinkDevice).Id);
            }
            foreach (int id in simulationOrder)
            {
                var state = ecs.GetComponentData<DeviceState>(nodes[id]);
                var layout = state.Layout;
                int root = GridRoot(id);
                if (layout.Kind == Device.WindTurbine)
                    AddWatts(windBudget, root, WindWatts(layout.Level));
                if (layout.Kind == Device.OilGenerator)
                {
                    int watts = Math.Min(OilWatts(layout.Level), state.FluidIn * FuelEnergy + state.Energy);
                    oilAvailable[id] = watts;
                    AddWatts(oilBudget, root, watts);
                }
                if (!UsesPower(layout.Kind))
                    continue;
                bool active = layout.Kind switch
                {
                    Device.Refinery => state.FluidIn > 0 && state.FluidOut < FluidCapacity,
                    Device.IndustrialArm => state.Stock > 0 || !layout.Paused && mine.Drawn < mine.Total &&
                        (!nodes.TryGetValue(layout.Next, out var next) ||
                         ecs.GetComponentData<DeviceState>(next).Stock < Capacity(Layout(layout.Next), mine.Talents)),
                    _ => state.Stock > 0
                };
                int demand = active ? DeviceWatts(layout) : 0;
                facilities[id] = new FacilityState { Id = id, Demand = demand, Powered = !active };
                AddWatts(gridDemand, root, demand);
            }
            foreach (var pair in windBudget)
                AddWatts(gridSupply, pair.Key, pair.Value);
            foreach (var pair in oilBudget)
            {
                initialOil[pair.Key] = pair.Value;
                AddWatts(gridSupply, pair.Key, pair.Value);
            }

            AllocatePower(refineries: true);
            AllocatePower(refineries: false);
            bool fluidStep = mine.Tick % (TickRate / 2) == 0;
            foreach (int id in simulationOrder)
            {
                Entity entity = nodes[id];
                var state = ecs.GetComponentData<DeviceState>(entity);
                var layout = state.Layout;
                if (layout.Kind == Device.OilGenerator)
                {
                    int root = GridRoot(id);
                    int watts = Math.Min(oilAvailable[id], oilBudget.GetValueOrDefault(root));
                    if (watts > 0)
                    {
                        if (state.Energy < watts)
                        {
                            state.FluidIn--;
                            state.Energy += FuelEnergy;
                        }
                        state.Energy -= watts;
                        oilBudget[root] -= watts;
                    }
                    ReportFacility(id, state, watts, state.FluidIn > 0 || state.Energy > 0);
                    if (watts > 0 && mine.Tick % TickRate == 0)
                        Produced?.Invoke(id, 0, ProductionCue.Generator);
                }
                else if (layout.Kind == Device.WindTurbine)
                {
                    ReportFacility(id, state, WindWatts(layout.Level), true);
                    if (gridDemand.GetValueOrDefault(GridRoot(id)) > 0 && mine.Tick % TickRate == 0)
                        Produced?.Invoke(id, 0, ProductionCue.Generator);
                }
                else if (layout.Kind == Device.OilPump)
                {
                    if (fluidStep && state.FluidOut < FluidCapacity)
                        state.FluidOut++;
                    ReportFacility(id, state, 0, true);
                }
                else if (layout.Kind == Device.Refinery && fluidStep && facilities[id].Powered &&
                    state.FluidIn > 0 && state.FluidOut < FluidCapacity)
                {
                    state.FluidIn--;
                    state.FluidOut++;
                }
                else
                    continue;
                ecs.SetComponentData(entity, state);
            }

            if (!fluidStep)
                return;
            foreach (int id in simulationOrder)
            {
                var layout = Layout(id);
                if (layout.Kind != Device.OilPipe || layout.LinkTo == 0)
                    continue;
                int origin = LinkOrigin(Device.OilPipe, Layout(layout.LinkFrom), LinkDevice).Id;
                Entity source = nodes[origin], target = nodes[layout.LinkTo];
                var sender = ecs.GetComponentData<DeviceState>(source);
                var receiver = ecs.GetComponentData<DeviceState>(target);
                if (sender.FluidOut <= 0 || receiver.FluidIn >= FluidCapacity)
                    continue;
                sender.FluidOut--;
                receiver.FluidIn++;
                ecs.SetComponentData(source, sender);
                ecs.SetComponentData(target, receiver);
            }
        }

        private void AllocatePower(bool refineries)
        {
            foreach (int id in simulationOrder)
            {
                if (!facilities.TryGetValue(id, out var status) || (Layout(id).Kind == Device.Refinery) != refineries)
                    continue;
                int root = GridRoot(id);
                int wind = windBudget.GetValueOrDefault(root);
                int oil = oilBudget.GetValueOrDefault(root);
                status.GridSupply = gridSupply.GetValueOrDefault(root);
                status.GridDemand = gridDemand.GetValueOrDefault(root);
                if (wind + oil >= status.Demand)
                {
                    status.Powered = true;
                    int renewable = Math.Min(wind, status.Demand);
                    windBudget[root] = wind - renewable;
                    oilBudget[root] = oil - (status.Demand - renewable);
                }
                facilities[id] = status;
            }
            if (refineries)
                return;
            foreach (var pair in initialOil)
                oilBudget[pair.Key] = pair.Value - oilBudget.GetValueOrDefault(pair.Key);
        }

        private void ReportFacility(int id, DeviceState state, int output, bool powered)
        {
            int root = GridRoot(id);
            facilities[id] = new FacilityState { Id = id, Powered = powered, Output = output, FluidIn = state.FluidIn,
                FluidOut = state.FluidOut, GridSupply = gridSupply.GetValueOrDefault(root), GridDemand = gridDemand.GetValueOrDefault(root) };
        }

        private static int DeviceWatts(DeviceLayout layout) => layout.Kind switch
        {
            Device.Refinery => 12,
            Device.IndustrialCrusher => CrusherDemand[layout.Level - 1],
            _ => IndustrialDemand[layout.Level - 1]
        };

        private static void AddWatts(Dictionary<int, int> totals, int grid, int watts) =>
            totals[grid] = totals.GetValueOrDefault(grid) + watts;
    }

    public struct FacilityState
    {
        public int Id, Demand, Output, GridSupply, GridDemand, FluidIn, FluidOut;
        public bool Powered;
    }

    public enum ProductionCue : byte { Coin, Arm, Crush, Generator, Unlock }
}

