using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Unity.Entities;
using UnityEngine;

namespace Tomorin
{
    public enum Device : byte { Feeder, Scanner, Crusher, Belt, Dissolver, Ladder, WoodPlatform, IndustrialArm, IndustrialScanner, IndustrialCrusher, WindTurbine, OilPump, Refinery, OilGenerator, Wire, OilPipe }
    public enum Work : byte { Take, Scan, Crush, Build, Upgrade, Remove, Toggle, Research, Talent, Pick, Drop, SelectSlot, Buy, MoveItem, Dissolve, SortBag, PickDrop, BuyNode, Connect }

    [Serializable]
    public struct DeviceLayout
    {
        public int Id, Next, Level, LinkFrom, LinkTo;
        public Device Kind;
        public Vector3 Position, End, JoinControl, JoinEnd, BeforeJoinStart, BeforeJoinEnd;
        public float Yaw, Pitch, JoinLength;
        public bool Paused;

        internal Quaternion Rotation => Quaternion.Euler(Pitch, Yaw, 0);
        public Vector3 Input => Kind == Device.Belt ? Position : Position + Rotation * new Vector3(0, .75f, -1);
        internal Vector3 BeltIntake => HasHopper ? Position + Rotation * new Vector3(0, 1.29f, -.54f) : Input;
        public Vector3 Output => Kind == Device.Belt ? End : Position + Rotation * new Vector3(0, .75f, 1);
        internal Vector3 StraightStart => JoinLength > 0 ? JoinEnd : Position;
        internal float BeltLength => JoinLength + Vector3.Distance(StraightStart, End);
        internal Vector3 OutputDirection => Kind == Device.Belt
            ? Vector3.ProjectOnPlane(End - StraightStart, Vector3.up).normalized
            : Rotation * Vector3.forward;
        internal bool IsStructure => Kind is Device.Ladder or Device.WoodPlatform;
        internal bool HasHopper => FactorySimulation.IsCrusher(Kind) || Kind == Device.Dissolver;
        internal bool HasInput => !IsStructure && !FactorySimulation.IsLink(Kind) && !FactorySimulation.IsGenerator(Kind) &&
            !FactorySimulation.IsFluid(Kind) && !FactorySimulation.IsArm(Kind);
        internal bool HasOutput => !IsStructure && !FactorySimulation.IsLink(Kind) && !FactorySimulation.IsGenerator(Kind) &&
            !FactorySimulation.IsFluid(Kind) && !FactorySimulation.IsCrusher(Kind) && Kind != Device.Dissolver;

        internal const float LadderHeight = 2.75f;
        internal const float LadderCollisionDepth = .14f;
        internal const float PlatformThickness = .18f;
        internal const float MaxDevicePitch = 90f;
        internal static Vector2 BodySize(Device kind) => kind switch
        {
            Device.Ladder => new Vector2(1.08f, LadderCollisionDepth),
            Device.WoodPlatform => new Vector2(2f, 2f),
            Device.Feeder => Vector2.one * 1.46f,
            Device.WindTurbine => new Vector2(2.4f, 1.5f),
            _ => Vector2.one * 1.67f
        };
        internal static Vector2 PlacementHalfSize(Device kind) => kind is Device.Ladder or Device.WoodPlatform or Device.Feeder
            ? BodySize(kind) * .5f : Vector2.one * .85f;

        internal float SideExtent(Vector3 direction)
        {
            Quaternion inverse = Quaternion.Inverse(Rotation);
            Vector3 local = inverse * direction;
            Vector2 half = BodySize(Kind) * .5f;
            return Mathf.Abs(local.x) * half.x + Mathf.Abs(local.z) * half.y;
        }

        internal float TopHeight => Position.y + SideExtent(Vector3.up) + Mathf.Max(0, (Rotation * Vector3.up).y) * BodyHeight;

        internal static bool SnapWoodPlatform(IEnumerable<DeviceLayout> layouts, int aimed, ref DeviceLayout placement,
            Ray aimRay, float aimDistance, bool hasSurface, Predicate<DeviceLayout> valid)
        {
            const float snapDistance = 1.15f;
            Vector2 size = BodySize(Device.WoodPlatform);
            float bestScore = float.PositiveInfinity;
            DeviceLayout snapped = placement;
            foreach (var other in layouts)
            {
                if (other.Kind != Device.WoodPlatform ||
                    ((placement.Pitch != 0 || other.Pitch != 0) && Quaternion.Angle(placement.Rotation, other.Rotation) > 5))
                    continue;

                Quaternion inverse = Quaternion.Inverse(other.Rotation);
                Vector3 local = inverse * (placement.Position - other.Position);
                var localRay = new Ray(inverse * (aimRay.origin - other.Position), inverse * aimRay.direction);
                bool nearSurface = (hasSurface || other.Id == aimed) && Mathf.Abs(local.y) <= .65f;
                for (int face = 0; face < 4; face++)
                {
                    Vector3 outward = Quaternion.Euler(0, face * 90, 0) * Vector3.forward;
                    float side = Vector3.Dot(local, outward);
                    Vector3 edge = outward * size.x;
                    float distance = (local - edge).sqrMagnitude;
                    float lateral = Mathf.Abs(Vector3.Dot(local, Vector3.Cross(Vector3.up, outward)));
                    float depth = side - size.x;
                    bool alongside = lateral <= size.x * .5f &&
                        depth * depth + local.y * local.y <= snapDistance * snapDistance;
                    bool aimingAtEdge = other.Id == aimed && side >= .55f;
                    var bounds = new Bounds(edge + Vector3.up * (PlatformThickness * .5f),
                        new Vector3(size.x, PlatformThickness + .3f, size.y));
                    bool rayHit = bounds.IntersectRay(localRay, out float rayDistance) &&
                        rayDistance >= .05f && rayDistance <= aimDistance;
                    if (!rayHit && (!nearSurface || !aimingAtEdge && !alongside && distance > snapDistance * snapDistance))
                        continue;

                    // Prefer a footprint under the crosshair, then use the nearest surface snap.
                    float score = rayHit ? rayDistance - aimDistance : distance;
                    if (score >= bestScore)
                        continue;
                    DeviceLayout candidate = placement;
                    candidate.Position = other.Position + other.Rotation * edge;
                    candidate.Yaw = Mathf.Repeat(other.Yaw + 90 * Mathf.Round(Mathf.DeltaAngle(other.Yaw, placement.Yaw) / 90), 360);
                    candidate.Pitch = other.Pitch;
                    if (!valid(candidate))
                        continue;
                    bestScore = score;
                    snapped = candidate;
                }
            }
            placement = snapped;
            return float.IsFinite(bestScore);
        }

        private const float BeltDepth = .18f;
        private const float BeltRailHeight = .13f;
        internal const float BeltHalfWidth = .47f;
        internal const float MinBeltLength = .45f, MaxBeltLength = 9f;
        internal const float HopperRimHeight = .91f;
        internal float BodyHeight => Kind switch
        {
            Device.Crusher or Device.IndustrialCrusher => HopperRimHeight,
            Device.Dissolver => 1.13f,
            Device.Scanner or Device.IndustrialScanner => 1.19f,
            Device.WindTurbine => 3.84f,
            Device.Ladder => LadderHeight,
            Device.WoodPlatform => PlatformThickness,
            _ => 1.5f
        };

        internal bool NearPortHeight(Vector3 point, bool output, bool beltsOnly = false) =>
            Mathf.Abs(point.y - (output ? Output.y : InputSnapPoint(point.y).y)) <=
            (Kind == Device.Belt && !beltsOnly ? .125f : .24f);

        internal Vector3 InputSnapPoint(float height)
        {
            Vector3 input = Input;
            if (!HasHopper)
                return input;
            Vector3 intake = BeltIntake;
            return Mathf.Abs(height - intake.y) < Mathf.Abs(height - input.y) ? intake : input;
        }

        internal int FindIncomingBelt(IEnumerable<DeviceLayout> layouts)
        {
            int belt = FindPort(layouts, Input, output: true, beltsOnly: true);
            return belt == 0 && HasHopper ? FindPort(layouts, BeltIntake, output: true, beltsOnly: true) : belt;
        }

        internal static int FindPort(IEnumerable<DeviceLayout> layouts, Vector3 point, bool output,
            int aimed = 0, int exclude = 0, bool beltsOnly = false, Predicate<DeviceLayout> eligible = null)
        {
            float nearest = float.PositiveInfinity;
            int found = 0;
            foreach (var layout in layouts)
            {
                if (layout.Id == exclude || (beltsOnly && layout.Kind != Device.Belt) ||
                    !(output ? layout.HasOutput && layout.Next == 0 : layout.HasInput))
                    continue;
                Vector3 port = output ? layout.Output : layout.InputSnapPoint(point.y);
                Vector3 offset = port - point;
                float distance = offset.sqrMagnitude;
                bool nearby = distance < .65f * .65f && layout.NearPortHeight(point, output, beltsOnly);
                if (layout.Id != aimed && (!nearby || distance >= nearest))
                    continue;
                if (!output && layouts.Any(other => other.Next == layout.Id))
                    continue;
                if (eligible != null && !eligible(layout))
                    continue;
                if (layout.Id == aimed)
                    return aimed;
                nearest = distance;
                found = layout.Id;
            }
            return found;
        }

        internal static bool ValidBelt(Vector3 start, Vector3 end)
        {
            Vector3 span = end - start;
            return span.sqrMagnitude >= MinBeltLength * MinBeltLength && span.sqrMagnitude <= MaxBeltLength * MaxBeltLength + .001f &&
                Mathf.Abs(span.y) <= new Vector2(span.x, span.z).magnitude * .7f;
        }

        internal bool CanJoinBelts(DeviceLayout input, DeviceLayout output)
        {
            if (input.Id != 0)
            {
                input.End = BeltIntake;
                if (!ValidBelt(input.StraightStart, input.End) || !ClearsHopper(input))
                    return false;
            }
            return output.Id == 0 || ValidBelt(Output, output.End) && BeltLeavesOutput(Output, output.End);
        }

        internal bool ClearsHopper(DeviceLayout belt)
        {
            if (HasHopper)
                foreach (var (start, end) in belt.Sections())
                    if (IntersectsBelt(start, end, HopperRimHeight))
                        return false;
            return true;
        }

        internal bool BeltLeavesOutput(Vector3 start, Vector3 end) =>
            Kind == Device.Belt || !HasOutput || Vector3.Dot(end - start, OutputDirection) > .05f &&
            !IntersectsBelt(start, end, BodyHeight);

        internal bool BeltEntersInput(DeviceLayout belt) =>
            HasHopper ? ClearsHopper(belt) : Kind == Device.Belt || !HasInput ||
                Vector3.Dot(belt.End - belt.StraightStart, OutputDirection) > .05f &&
                !IntersectsBelt(belt.StraightStart, belt.End, BodyHeight);

        private bool IntersectsBelt(Vector3 beltStart, Vector3 beltEnd, float bodyHeight)
        {
            Quaternion inverse = Quaternion.Inverse(Rotation);
            Vector3 start = inverse * (beltStart - Position);
            Vector3 end = inverse * (beltEnd - Position);
            Vector3 span = end - start;
            Vector3 side = inverse * (Vector3.Cross(Vector3.up, beltEnd - beltStart).normalized * BeltHalfWidth);
            // A belt can cross above or below the machine body if its deck and rails clear it.
            Vector2 size = BodySize(Kind);
            Vector3 padding = Abs(side) + Abs(inverse * Vector3.up) * ((BeltDepth + BeltRailHeight) * .5f);
            Vector3 center = Vector3.up * (bodyHeight * .5f) + inverse * Vector3.up * ((BeltDepth - BeltRailHeight) * .5f);
            var bounds = new Bounds(center, new Vector3(size.x, bodyHeight, size.y) + 2 * padding);
            return HitsBounds(start, span, bounds);
        }

        internal bool OverlapsUtility(Vector3 start, Vector3 end, Vector3 lineStart, Vector3 lineEnd, float radius)
        {
            Quaternion inverse;
            Bounds bounds;
            Vector3 padding = Vector3.one * (radius * 2);
            if (Kind == Device.Belt)
            {
                Vector3 span = end - start;
                if (span.sqrMagnitude <= .000001f)
                    span = End - Position;
                if (span.sqrMagnitude <= .000001f)
                    span = Vector3.forward;
                inverse = Quaternion.Inverse(Quaternion.LookRotation(span));
                Vector3 up = inverse * Vector3.up;
                bounds = new Bounds(inverse * ((end - start) * .5f) + up * ((BeltRailHeight - BeltDepth) * .5f),
                    new Vector3(.94f, 0, (end - start).magnitude) + Abs(up) * (BeltRailHeight + BeltDepth) + padding);
            }
            else
            {
                inverse = Quaternion.Inverse(Rotation);
                Vector2 size = BodySize(Kind);
                bounds = new Bounds(Vector3.up * (BodyHeight * .5f), new Vector3(size.x, BodyHeight, size.y) + padding);
            }
            return HitsBounds(inverse * (lineStart - start), inverse * (lineEnd - lineStart), bounds);
        }

        private static bool HitsBounds(Vector3 start, Vector3 span, Bounds bounds) => bounds.Contains(start) ||
            (bounds.IntersectRay(new Ray(start, span.normalized), out float distance) && distance <= span.magnitude);

        internal bool OverlapsSection(Vector3 start, Vector3 end, DeviceLayout other)
        {
            bool belt = Kind == Device.Belt;
            bool otherBelt = other.Kind == Device.Belt;
            if (!belt && !otherBelt)
            {
                if (Pitch != 0 || other.Pitch != 0)
                    return TiltedBodiesOverlap(other);
                if (Position.y >= other.Position.y + other.BodyHeight || other.Position.y >= Position.y + BodyHeight)
                    return false;
                return BodiesOverlap(other) || !IsStructure && !other.IsStructure &&
                    new Vector2(Position.x - other.Position.x, Position.z - other.Position.z).sqrMagnitude < 3.25f;
            }
            if (!otherBelt)
                return other.IntersectsBelt(start, end, other.BodyHeight);
            foreach (var (otherStart, otherEnd) in other.Sections())
            {
                if (belt ? BeltSectionsOverlap(start, end, otherStart, otherEnd) : IntersectsBelt(otherStart, otherEnd, BodyHeight))
                    return true;
            }
            return false;
        }

        private bool BodiesOverlap(DeviceLayout other)
        {
            var rotation = Quaternion.Euler(0, Yaw, 0);
            var otherRotation = Quaternion.Euler(0, other.Yaw, 0);
            Vector3 x = rotation * Vector3.right, z = rotation * Vector3.forward;
            Vector3 ox = otherRotation * Vector3.right, oz = otherRotation * Vector3.forward;
            Vector2 size = BodySize(Kind) * .5f, otherSize = BodySize(other.Kind) * .5f;
            Vector3 offset = other.Position - Position;
            bool Overlaps(Vector3 axis) =>
                Mathf.Abs(Vector3.Dot(offset, axis)) + .01f <
                size.x * Mathf.Abs(Vector3.Dot(x, axis)) + size.y * Mathf.Abs(Vector3.Dot(z, axis)) +
                otherSize.x * Mathf.Abs(Vector3.Dot(ox, axis)) + otherSize.y * Mathf.Abs(Vector3.Dot(oz, axis));
            return Overlaps(x) && Overlaps(z) && Overlaps(ox) && Overlaps(oz);
        }

        private bool TiltedBodiesOverlap(DeviceLayout other)
        {
            var a = Rotation;
            var b = other.Rotation;
            Vector2 size = BodySize(Kind), otherSize = BodySize(other.Kind);
            Vector3 x = a * Vector3.right, y = a * Vector3.up, z = a * Vector3.forward;
            Vector3 ox = b * Vector3.right, oy = b * Vector3.up, oz = b * Vector3.forward;
            float height = BodyHeight, otherHeight = other.BodyHeight;
            Vector3 offset = other.Position + oy * (otherHeight * .5f) - Position - y * (height * .5f);
            bool Overlaps(Vector3 axis)
            {
                if (axis.sqrMagnitude < .000001f)
                    return true;
                Vector3 unit = axis.normalized;
                float extent = size.x * Mathf.Abs(Vector3.Dot(x, unit)) + height * Mathf.Abs(Vector3.Dot(y, unit)) +
                    size.y * Mathf.Abs(Vector3.Dot(z, unit)) + otherSize.x * Mathf.Abs(Vector3.Dot(ox, unit)) +
                    otherHeight * Mathf.Abs(Vector3.Dot(oy, unit)) + otherSize.y * Mathf.Abs(Vector3.Dot(oz, unit));
                return Mathf.Abs(Vector3.Dot(offset, unit)) + .005f < extent * .5f;
            }
            return Overlaps(x) && Overlaps(y) && Overlaps(z) && Overlaps(ox) && Overlaps(oy) && Overlaps(oz) &&
                Overlaps(Vector3.Cross(x, ox)) && Overlaps(Vector3.Cross(x, oy)) && Overlaps(Vector3.Cross(x, oz)) &&
                Overlaps(Vector3.Cross(y, ox)) && Overlaps(Vector3.Cross(y, oy)) && Overlaps(Vector3.Cross(y, oz)) &&
                Overlaps(Vector3.Cross(z, ox)) && Overlaps(Vector3.Cross(z, oy)) && Overlaps(Vector3.Cross(z, oz));
        }

        private static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

        private static bool BeltSectionsOverlap(Vector3 start, Vector3 end, Vector3 otherStart, Vector3 otherEnd)
        {
            const float height = BeltDepth + BeltRailHeight;
            Vector3 span = otherEnd - otherStart;
            Vector2 horizontal = new(span.x, span.z);
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, end) * 4));
            for (int i = 0; i <= steps; i++)
            {
                Vector3 offset = Vector3.Lerp(start, end, (float)i / steps) - otherStart;
                Vector2 flat = new(offset.x, offset.z);
                float t = Mathf.Clamp01(Vector2.Dot(flat, horizontal) / Mathf.Max(.0001f, horizontal.sqrMagnitude));
                if (Mathf.Abs(offset.y - span.y * t) < height && (flat - horizontal * t).sqrMagnitude < .42f * .42f)
                    return true;
            }
            return false;
        }

        internal Vector3 JoinPoint(float t) =>
            Vector3.Lerp(Vector3.Lerp(Position, JoinControl, t), Vector3.Lerp(JoinControl, JoinEnd, t), t);

        internal Vector3 BeltPoint(float phase)
        {
            float distance = Mathf.Clamp01(phase) * BeltLength;
            if (distance < JoinLength)
                return JoinPoint(distance / JoinLength);
            return Vector3.Lerp(StraightStart, End, (distance - JoinLength) /
                Mathf.Max(.001f, Vector3.Distance(StraightStart, End)));
        }

        internal Vector3 BeltStonePoint(float phase) => BeltPoint(phase) + Vector3.up * .10f;
        internal Quaternion BeltStoneRotation => Quaternion.Euler(11, Id * 37, 0);

        internal static bool JoinBelts(ref DeviceLayout left, ref DeviceLayout right)
        {
            Vector3 incoming = left.End - left.StraightStart;
            Vector3 outgoing = right.End - right.Position;
            Vector3 inDirection = incoming.normalized;
            Vector3 outDirection = outgoing.normalized;
            float turn = Vector3.Dot(inDirection, outDirection);
            float rise = Mathf.Abs(left.End.y - right.Position.y);
            if (turn < -.7f)
                return false;
            if (rise < .025f && turn > .995f)
            {
                right.Position = left.End;
                right.JoinLength = 0;
                return true;
            }
            float cornerRun = Mathf.Lerp(.5f, 1.7f, Mathf.InverseLerp(.995f, 0, turn));
            float run = Mathf.Max(cornerRun, rise / .52f);
            float trimIn = Mathf.Min(incoming.magnitude * .58f, Mathf.Max(.28f, run * .5f));
            float trimOut = Mathf.Min(outgoing.magnitude * .70f, Mathf.Max(.28f, run - trimIn));
            if (rise >= .025f && trimIn + trimOut < rise / .65f)
                return false;

            Vector3 oldEnd = left.End;
            left.End -= inDirection * trimIn;
            right.BeforeJoinStart = right.Position;
            right.BeforeJoinEnd = oldEnd;
            right.JoinEnd = right.Position + outDirection * trimOut;
            right.JoinControl = (oldEnd + right.Position) * .5f;
            right.Position = left.End;
            right.JoinLength = 0;
            Vector3 last = right.Position;
            for (int i = 1; i <= 8; i++)
            {
                Vector3 point = right.JoinPoint(i / 8f);
                right.JoinLength += Vector3.Distance(last, point);
                last = point;
            }
            return true;
        }

        internal IEnumerable<(Vector3 Start, Vector3 End)> Sections(IReadOnlyList<Vector3> waypoints = null)
        {
            if (FactorySimulation.IsLink(Kind))
            {
                Vector3 previous = Position;
                if (waypoints != null)
                    foreach (Vector3 waypoint in waypoints)
                    {
                        yield return (previous, waypoint);
                        previous = waypoint;
                    }
                yield return (previous, End);
                yield break;
            }
            if (Kind != Device.Belt)
            {
                yield return (Position, Position);
                yield break;
            }
            Vector3 start = Position;
            if (JoinLength > 0)
            {
                for (int i = 1; i <= 8; i++)
                {
                    Vector3 end = JoinPoint(i / 8f);
                    yield return (start, end);
                    start = end;
                }
            }
            yield return (start, End);
        }
    }

    [Serializable]
    public struct StoneRange : IBufferElementData
    {
        public long First, Count, Ready;
        public bool Scanned;
    }

    [Serializable]
    public struct MineState : IComponentData
    {
        public long Total, Target, Seed, Drawn, NextStone, Scanned, Crushed, Money, Tick, Discovery;
        public int Tech, Talents, NextId;
        public uint Nodes;
        public bool TargetDestroyed;
    }

    internal struct DeviceState : IComponentData
    {
        public DeviceLayout Layout;
        public long Stock, Investment;
        public int FluidIn, FluidOut, Energy, Carry;
        public bool Blocked;
    }

    internal struct HeldStone : IComponentData
    {
        public StoneRange Stone;
        public long ScanReady;
    }

    [Serializable]
    public sealed class FactorySave
    {
        [Serializable]
        public sealed class DeviceSave
        {
            public DeviceLayout Layout;
            public Vector3[] LinkWaypoints;
            public long Investment;
            public StoneRange[] Stones;
            public int FluidIn, FluidOut, Energy, Carry;
        }

        [Serializable]
        public struct PlayerPositionSave
        {
            public string Owner;
            public Vector3 Position;
            public float Yaw, Pitch;
            public byte Slot;
            public bool Crouching;
        }

        internal const int CurrentVersion = 8;
        public int Version = CurrentVersion;
        public MineState Mine;
        public long[] PickedStones;
        public StoneRange[] Returned;
        public DeviceSave[] Devices;
        public FactorySimulation.EquipmentSave[] Equipment;
        public PlayerPositionSave[] PlayerPositions;
        public DroppedStone[] EquipmentDrops;
        public bool StarterCrusherIntegrated;
        public StoneRange[] StarterCrusher;
    }

    public sealed partial class FactorySimulation : IDisposable
    {
        public const long Surface = 1024;
        public const int MaxDevices = 192;
        public const int MaxBelts = 384;
        public const int TickRate = 10;
        internal const float BeltSpeed = 2f;
        internal const int StarterCrushTicks = 5;
        public static readonly long[] Sizes = { 100_000_000, 500_000_000, 1_000_000_000 };
        public static readonly Vector3 TakePoint = new(0, 1, 15);
        public static readonly Vector3 ScanPoint = new(-2.3f, 1, 13);
        internal static readonly DeviceLayout[] ManualStations =
        {
            new() { Kind = Device.Scanner, Position = new Vector3(TakePoint.x, 0, TakePoint.z) },
            new() { Kind = Device.Scanner, Position = new Vector3(ScanPoint.x, 0, ScanPoint.z) }
        };
        private static readonly DeviceLayout StarterCrusherLayout = new()
        {
            Id = -1, Kind = Device.Crusher, Level = 1, Position = new Vector3(2.3f, 0, 13.7f)
        };
        public static readonly Vector3 SpawnPoint = new(0, .06f, 9);
        private static readonly long[] Rates = { 40, 800, 4000 };

        private readonly World world = new("Factory authority", WorldFlags.Game);
        private readonly EntityManager ecs;
        private readonly Entity mineEntity;
        private readonly Dictionary<int, Entity> nodes = new();
        private readonly List<int> simulationOrder = new();
        private readonly Dictionary<string, FactorySave.PlayerPositionSave> playerPositions = new();

        internal void SavePlayerPosition(FactorySave.PlayerPositionSave player) => playerPositions[player.Owner] = player;

        internal bool TryPlayerPosition(string owner, out FactorySave.PlayerPositionSave player) =>
            playerPositions.TryGetValue(owner, out player);
        internal const int SlotCount = 9;
        private readonly Dictionary<(int Player, int Slot), Entity> held = new();
        private readonly Dictionary<long, List<StoneRange>> dropped = new();
        private readonly SortedSet<long> picked = new();
        private int stationCount, beltCount;
        private StonePile quarry;

        public MineState Mine => ecs.GetComponentData<MineState>(mineEntity);
        internal StonePile Quarry => quarry ??= new StonePile(Mine.Total);
        internal ISet<long> PickedStones => picked;
        public IReadOnlyList<int> Devices => simulationOrder;
        internal float[] DeviceProgress(int id, long tick)
        {
            Entity entity = nodes[id];
            var device = ecs.GetComponentData<DeviceState>(entity);
            if (device.Stock == 0 || IsScanner(device.Layout.Kind) ||
                facilities.TryGetValue(id, out var power) && !power.Powered)
                return Array.Empty<float>();
            var buffer = ecs.GetBuffer<StoneRange>(entity);
            float delay = TravelTicks(device.Layout);
            if (device.Layout.Kind != Device.Belt)
                return new[] { Mathf.Clamp01(1 - (buffer[0].Ready - tick) / delay) };

            int stride = Mathf.Max(1, Mathf.RoundToInt(TickRate * .6f / BeltSpeed));
            var samples = new List<float>();
            long last = long.MinValue;
            for (int i = 0; i < buffer.Length; i++)
            {
                long ready = buffer[i].Ready;
                if (i != 0 && (ready <= tick || ready % stride != 0 || ready == last))
                    continue;
                samples.Add(Mathf.Clamp01(1 - (ready - tick) / delay));
                last = ready;
            }
            return samples.ToArray();
        }

        public int LayoutRevision { get; private set; }
        public long Throughput { get; private set; }
        public int Blocked { get; private set; }
        public int FirstBlocked { get; private set; }
        public long ActiveSamples => held.Count;
        internal event Action<DeviceLayout, StoneRange> StoneEjected;
        internal event Action<DeviceLayout, long> DeviceContentsDropped;
        internal event Action<DeviceLayout, DeviceLayout, long> HopperFed;
        internal event Action<DeviceLayout, long> CrusherImpact;

        public FactorySimulation(long size, FactorySave save = null, int? fixedTarget = null)
        {
            if (Array.IndexOf(Sizes, size) < 0)
                throw new ArgumentOutOfRangeException(nameof(size));

            ecs = world.EntityManager;
            if (save == null && !fixedTarget.HasValue)
                quarry = new StonePile(size);
            mineEntity = ecs.CreateEntity();
            ecs.AddComponentData(mineEntity, new MineState
            {
                Total = size, Target = save?.Mine.Target ?? fixedTarget ?? quarry.ChooseTarget(),
                Seed = RandomNumberGenerator.GetInt32(int.MaxValue),
                Tech = 1, NextId = 1, Money = 100
            });
            ecs.AddBuffer<StoneRange>(mineEntity);
            if (save == null)
                return;
            foreach (var player in save.PlayerPositions ?? Array.Empty<FactorySave.PlayerPositionSave>())
                if (!string.IsNullOrEmpty(player.Owner))
                    playerPositions[player.Owner] = player;
            if (save.Version is < 1 or > FactorySave.CurrentVersion || save.Mine.Total != size || save.Mine.Target < Surface ||
                save.Mine.Target >= size || save.Mine.Drawn < 0 || save.Mine.Drawn > size)
                throw new InvalidDataException("无法读取这个矿堆档位的存档。");

            var savedMine = save.Mine;
            if (save.PickedStones == null || (save.PickedStones.Length == 0 && savedMine.NextStone == 0))
                savedMine.NextStone = savedMine.Drawn;
            else
                picked.UnionWith(save.PickedStones);
            if (savedMine.NextStone < 0 || savedMine.NextStone > savedMine.Total ||
                savedMine.NextStone + picked.Count != savedMine.Drawn ||
                (picked.Count > 0 && (picked.Min <= savedMine.NextStone || picked.Max >= savedMine.Total)))
                throw new InvalidDataException("矿堆取样记录无效。");
            if (save.Version < 3)
                savedMine.Nodes = FactoryTechnology.Legacy(savedMine.Tech, savedMine.Talents);
            ecs.SetComponentData(mineEntity, savedMine);
            var returned = ecs.GetBuffer<StoneRange>(mineEntity);
            foreach (var stone in save.Returned)
                Add(ref returned, stone);
            foreach (var node in save.Devices)
                AddDevice(node.Layout, node.Investment, node.Stones, node);
            var continuedLinks = new HashSet<int>();
            foreach (int id in simulationOrder)
            {
                var layout = Layout(id);
                if (!IsLink(layout.Kind))
                    continue;
                var source = LinkDevice(layout.LinkFrom);
                var origin = LinkOrigin(layout.Kind, source, LinkDevice);
                if (origin.Id == 0 || IsLink(source.Kind) && (source.Id >= id || source.End != layout.Position ||
                    !continuedLinks.Add(source.Id)) || layout.LinkTo != 0 && (!ContainsDevice(layout.LinkTo) ||
                    layout.LinkTo == origin.Id || !ValidLink(layout.Kind, origin.Kind, Layout(layout.LinkTo).Kind)))
                    throw new InvalidDataException("设备连线记录无效。");
            }
            if (!save.StarterCrusherIntegrated)
                AddDevice(StarterCrusherLayout, 0, save.StarterCrusher ?? Array.Empty<StoneRange>());
            if (save.Version < 5)
                foreach (int id in simulationOrder)
                {
                    Entity entity = nodes[id];
                    var state = ecs.GetComponentData<DeviceState>(entity);
                    if (state.Layout.Kind != Device.Belt || !ContainsDevice(state.Layout.Next))
                        continue;
                    var receiver = Layout(state.Layout.Next);
                    if (receiver.HasHopper)
                    {
                        state.Layout.End = receiver.BeltIntake;
                        ecs.SetComponentData(entity, state);
                    }
                }
            RestoreEquipment(save);
        }

        public void Dispose() => world.Dispose();

        public bool ContainsDevice(int id) => nodes.ContainsKey(id);
        public DeviceLayout Layout(int id) => ecs.GetComponentData<DeviceState>(nodes[id]).Layout;
        public string HeldLabel(int connection, int slot = 0)
        {
            if (!held.TryGetValue((connection, slot), out var entity))
                return "";
            HeldStone sample = ecs.GetComponentData<HeldStone>(entity);
            return sample.ScanReady != 0 ? "扫描中…" :
                sample.Stone.Scanned ? Composition(Mine.Seed, sample.Stone.First) : "未扫描的样本";
        }

        public static string Composition(long seed, long id)
        {
            uint value = unchecked((uint)(id ^ seed) * 2654435761u);
            value ^= value >> 15;
            uint silica = 36 + value % 40;
            uint iron = 5 + (value >> 9) % 17;
            return $"硅酸盐 {silica}%　铁 {iron}%　其他 {100 - silica - iron}%";
        }

        public string Take(int connection, int slot = 0)
        {
            slot = FindSlot(connection, WorkshopItem.Stone, slot);
            if (slot < 0)
                return "物品栏和背包已满。";
            MineState mine = Mine;
            var returned = ecs.GetBuffer<StoneRange>(mineEntity);
            StoneRange sample;
            if (returned.Length > 0)
                sample = Pop(ref returned, 1);
            else
            {
                if (mine.Drawn >= mine.Total)
                    return "矿堆已采完。";
                sample = Draw(ref mine, 1);
                ecs.SetComponentData(mineEntity, mine);
            }

            return Hold(connection, slot, sample);
        }

        internal string Pick(int connection, long id, out bool removed, int slot = 0)
        {
            removed = false;
            slot = FindSlot(connection, WorkshopItem.Stone, slot);
            if (slot < 0)
                return "物品栏和背包已满。";
            var mine = Mine;
            if (id < mine.NextStone || id >= mine.Total || !picked.Add(id))
                return "这颗石头已经被取走。";

            removed = true;
            mine.Drawn++;
            AdvancePastPicked(ref mine);
            ecs.SetComponentData(mineEntity, mine);
            return Hold(connection, slot, new StoneRange { First = id, Count = 1 });
        }

        private string Hold(int connection, int slot, StoneRange sample)
        {
            Hold(connection, slot, new HeldStone { Stone = sample });
            return "已取样，前往扫描台。";
        }

        private void Hold(int connection, int slot, HeldStone sample)
        {
            var entity = ecs.CreateEntity();
            ecs.AddComponentData(entity, sample);
            held.Add((connection, slot), entity);
        }

        private StoneRange Draw(ref MineState mine, long limit)
        {
            long end = picked.Count == 0 ? mine.Total : picked.Min;
            long count = Math.Min(limit, end - mine.NextStone);
            var range = new StoneRange { First = mine.NextStone, Count = count };
            mine.NextStone += count;
            mine.Drawn += count;
            AdvancePastPicked(ref mine);
            return range;
        }

        private void AdvancePastPicked(ref MineState mine)
        {
            while (picked.Remove(mine.NextStone))
                mine.NextStone++;
        }

        public string StartScan(int connection, int slot = 0)
        {
            if (!held.TryGetValue((connection, slot), out Entity entity))
                return "手中没有样本。";
            HeldStone sample = ecs.GetComponentData<HeldStone>(entity);
            if (sample.Stone.Scanned || sample.ScanReady != 0)
                return HeldLabel(connection, slot);
            var mine = Mine;
            sample.ScanReady = mine.Tick + ((mine.Talents & 1) != 0 ? 4 : 9);
            ecs.SetComponentData(entity, sample);
            return "正在扫描成分。";
        }

        internal string Crush(int connection, int slot, out long stoneId, int crusher)
        {
            stoneId = -1;
            if (!held.TryGetValue((connection, slot), out Entity entity))
                return "手中没有样本。";
            var stone = ecs.GetComponentData<HeldStone>(entity).Stone;
            if (!QueueCrusher(crusher, stone))
                return "粉碎机已满。";
            stoneId = stone.First;
            held.Remove((connection, slot));
            ecs.DestroyEntity(entity);
            return "石头已投入粉碎机。";
        }

        private bool QueueCrusher(int id, StoneRange stone)
        {
            if (!nodes.TryGetValue(id, out var entity))
                return false;
            var device = ecs.GetComponentData<DeviceState>(entity);
            var mine = Mine;
            if (!IsCrusher(device.Layout.Kind) || stone.Count > Capacity(device.Layout, mine.Talents) - device.Stock)
                return false;
            var buffer = ecs.GetBuffer<StoneRange>(entity);
            Enqueue(ref device, ref buffer, stone.First, stone.Count, stone.Scanned, mine.Tick);
            ecs.SetComponentData(entity, device);
            return true;
        }

        internal bool AcceptGroundStone(long id, int crusher, out long first, out bool empty)
        {
            first = -1;
            empty = false;
            if (!dropped.TryGetValue(id, out var stones) || !nodes.TryGetValue(crusher, out var entity))
                return false;
            var device = ecs.GetComponentData<DeviceState>(entity);
            var mine = Mine;
            long room = Capacity(device.Layout, mine.Talents) - device.Stock;
            if (room <= 0)
                return false;
            var buffer = ecs.GetBuffer<StoneRange>(entity);
            first = stones[^1].First;
            while (room > 0 && stones.Count > 0)
            {
                var range = stones[^1];
                long count = Math.Min(room, range.Count);
                Enqueue(ref device, ref buffer, range.First, count, range.Scanned, mine.Tick);
                room -= count;
                if (range.Count == count)
                    stones.RemoveAt(stones.Count - 1);
                else
                {
                    range.First += count;
                    range.Count -= count;
                    stones[^1] = range;
                }
            }
            ecs.SetComponentData(entity, device);
            empty = stones.Count == 0;
            if (empty)
                dropped.Remove(id);
            return true;
        }

        internal bool Drop(int connection, int slot, out long id)
        {
            id = 0;
            if (!held.Remove((connection, slot), out var entity))
                return false;
            StoneRange stone = ecs.GetComponentData<HeldStone>(entity).Stone;
            id = NextEquipmentDrop--;
            StoreGroundStones(id, stone);
            ecs.DestroyEntity(entity);
            return true;
        }

        internal void StoreGroundStones(long id, StoneRange batch)
        {
            if (!dropped.TryGetValue(id, out var stones))
            {
                dropped.Add(id, new List<StoneRange> { batch });
                return;
            }
            var last = stones[^1];
            if (last.First + last.Count == batch.First && last.Scanned == batch.Scanned)
            {
                last.Count += batch.Count;
                stones[^1] = last;
            }
            else
                stones.Add(batch);
        }

        internal void MergeGroundStones(long from, long to)
        {
            if (!dropped.Remove(from, out var stones))
                return;
            var newer = dropped[to];
            dropped[to] = stones;
            foreach (var batch in newer)
                StoreGroundStones(to, batch);
        }

        internal string InsertStone(int connection, int slot, int id)
        {
            if (!nodes.TryGetValue(id, out var entity))
                return "设备已不存在。";
            var device = ecs.GetComponentData<DeviceState>(entity);
            if (device.Layout.Kind != Device.Dissolver)
                return "请靠近浆解石。";
            if (!held.TryGetValue((connection, slot), out var sampleEntity))
                return "请先选中一颗石头。";
            var mine = Mine;
            if (device.Stock >= Capacity(device.Layout, mine.Talents))
                return "浆解石已满。";
            var sample = ecs.GetComponentData<HeldStone>(sampleEntity).Stone;
            var buffer = ecs.GetBuffer<StoneRange>(entity);
            Enqueue(ref device, ref buffer, sample.First, sample.Count, sample.Scanned, mine.Tick);
            ecs.SetComponentData(entity, device);
            held.Remove((connection, slot));
            ecs.DestroyEntity(sampleEntity);
            return "已投入石头，正在浆解。";
        }

        internal bool PickDropped(int connection, int slot, long id, out bool removed)
        {
            removed = false;
            if (!dropped.TryGetValue(id, out var stones))
                return false;
            slot = FindSlot(connection, WorkshopItem.Stone, slot);
            if (slot < 0)
                return false;
            var sample = stones[^1];
            if (sample.Count == 1)
                stones.RemoveAt(stones.Count - 1);
            else
            {
                sample.Count--;
                stones[^1] = sample;
                sample.First += sample.Count;
                sample.Count = 1;
            }
            removed = stones.Count == 0;
            if (removed)
                dropped.Remove(id);
            Hold(connection, slot, sample);
            return true;
        }

        public void ReturnSample(int connection)
        {
            for (int slot = 0; slot < InventorySize; slot++)
            {
                if (!held.Remove((connection, slot), out Entity entity))
                    continue;
                var returned = ecs.GetBuffer<StoneRange>(mineEntity);
                Add(ref returned, ecs.GetComponentData<HeldStone>(entity).Stone);
                ecs.DestroyEntity(entity);
            }
        }

        public static long BasePrice(Device kind, int level)
        {
            if (kind > Device.WoodPlatform)
            {
                int price = kind switch
                {
                    Device.IndustrialArm => 42, Device.IndustrialScanner => 45, Device.IndustrialCrusher => 55,
                    Device.WindTurbine => 30, Device.OilPump => 70, Device.Refinery => 100,
                    Device.OilGenerator => 150, Device.Wire => 2, Device.OilPipe => 4, _ => 0
                };
                return price * (level == 2 ? 5 : level == 3 ? 20 : 1);
            }
            if (kind is Device.Belt or Device.Ladder or Device.WoodPlatform)
                return 3;
            return level switch
            {
                1 => kind == Device.Scanner ? 24 : 22,
                2 => kind == Device.Scanner ? 6500 : 6000,
                _ => kind == Device.Scanner ? 100_000 : 85_000
            };
        }

        private long Price(Device kind, int level, int changingId = 0)
        {
            long price = BasePrice(kind, level);
            if (kind != Device.Feeder)
                return price;
            int existing = 0;
            foreach (int id in simulationOrder)
            {
                if (id == changingId)
                    continue;
                var current = Layout(id);
                if (current.Kind == kind && current.Level == level)
                    existing++;
            }

            long expansion = level switch { 1 => 20_000, 2 => 3_000_000, _ => 12_000_000 };
            for (int i = 0; i < existing; i++)
            {
                price = expansion;
                expansion = Math.Min(expansion * 3, 10_000_000_000L);
            }
            return price;
        }

        public string Research(int level) => level is 2 or 3 ? BuyNode(level) : "该研究不可用。";

        public string Improve(int talent) => talent is 0 or 1 ? BuyNode(talent) : "该天赋不可用。";

        internal string Build(StonePile quarry, int player, int slot, Device kind, Vector3 position, Vector3 end, float yaw, float pitch, int from, int to)
        {
            if (kind > Device.OilGenerator || !float.IsFinite(yaw) || !float.IsFinite(pitch) ||
                Mathf.Abs(pitch) > DeviceLayout.MaxDevicePitch)
                return "这个位置无法建造。";
            WorkshopItem item = ItemFor(kind);
            if (ItemAt(player, slot) != item)
                return "对应设备已不在原来的格子。";
            var mine = Mine;
            if (!FactoryTechnology.CanUse(mine.Nodes, kind))
                return "请先在天赋树解锁该设备。";
            if (kind == Device.OilPump)
            {
                if (!TryOilWell(position, out position) || simulationOrder.Any(id => Layout(id).Kind == Device.OilPump && Layout(id).Position == position))
                    return "请在空闲的油井上建造采油机。";
                pitch = 0;
            }
            bool belt = kind == Device.Belt;
            if (belt ? beltCount >= MaxBelts : stationCount >= MaxDevices)
                return "工坊已达到摆放数量上限。";
            if (!belt && (from != 0 || to != 0))
                return "设备需要通过传送带连接。";

            var existing = simulationOrder.Select(Layout);
            if (belt)
            {
                pitch = 0;
                if (from != 0)
                {
                    if (!nodes.ContainsKey(from) || Layout(from).Next != 0 || !Layout(from).HasOutput)
                        return "起点输出口已占用或不可用。";
                    position = Layout(from).Output;
                }
                if (to != 0)
                {
                    if (!nodes.ContainsKey(to) || HasPrevious(to) || !Layout(to).HasInput)
                        return "终点输入口已占用或不可用。";
                    end = Layout(to).BeltIntake;
                }
                if (!DeviceLayout.ValidBelt(position, end))
                    return "传送带长度需为 0.45–9 米，坡度不能超过约 35°。";
                if (from != 0 && !Layout(from).BeltLeavesOutput(position, end))
                    return "传送带需要从出料口向外延伸。";
            }
            else
            {
                end = position;
                var ports = new DeviceLayout { Kind = kind, Position = position, Yaw = yaw, Pitch = pitch };
                if (ports.HasInput)
                    from = ports.FindIncomingBelt(existing);
                if (ports.HasOutput)
                    to = DeviceLayout.FindPort(existing, ports.Output, output: false, exclude: from, beltsOnly: true);
                if (!ports.CanJoinBelts(from != 0 ? Layout(from) : default, to != 0 ? Layout(to) : default))
                    return "连接后的传送带长度、坡度或出料方向不符合要求。";
            }
            for (int cursor = to; cursor != 0; cursor = Layout(cursor).Next)
                if (cursor == from)
                    return "产线不能连接成环。";

            var layout = new DeviceLayout
            {
                Id = mine.NextId, Kind = kind, Level = 1, Position = position, End = end,
                Yaw = Mathf.Repeat(yaw, 360), Pitch = pitch, Next = to, Paused = IsArm(kind)
            };
            DeviceLayout upstream = from != 0 ? Layout(from) : default;
            DeviceLayout downstream = to != 0 ? Layout(to) : default;
            if (belt)
            {
                if ((from != 0 && upstream.Kind == Device.Belt && !DeviceLayout.JoinBelts(ref upstream, ref layout)) ||
                    (to != 0 && downstream.Kind == Device.Belt && !DeviceLayout.JoinBelts(ref layout, ref downstream)))
                    return "需要给传送带转角或斜坡留出更多空间。";
                if (!downstream.BeltEntersInput(layout))
                    return downstream.HasHopper ? "传送带需要从料斗边缘上方进料。" : "传送带需要从进料口外侧接入。";
            }
            else
            {
                if (from != 0)
                    upstream.End = layout.BeltIntake;
                if (to != 0)
                {
                    downstream.Position = layout.Output;
                    downstream.JoinLength = 0;
                }
            }

            quarry.SetProgress(mine.NextStone, picked);
            string obstruction = PathObstruction(layout, quarry, from, to);
            if (obstruction == null && belt && to != 0 && downstream.JoinLength > 0)
                obstruction = PathObstruction(downstream, quarry, layout.Id, downstream.Next);
            if (obstruction != null)
                return obstruction;

            mine.NextId++;
            AddDevice(layout, BasePrice(kind, 1), Array.Empty<StoneRange>());
            if (from != 0)
            {
                var sender = ecs.GetComponentData<DeviceState>(nodes[from]);
                upstream.Next = layout.Id;
                sender.Layout = upstream;
                ecs.SetComponentData(nodes[from], sender);
            }
            if (to != 0)
            {
                var receiver = ecs.GetComponentData<DeviceState>(nodes[to]);
                receiver.Layout = downstream;
                ecs.SetComponentData(nodes[to], receiver);
            }
            RemoveEquipment(player, slot, item);
            ecs.SetComponentData(mineEntity, mine);
            LayoutRevision++;
            return "设备已放置。";
        }

        private string PathObstruction(DeviceLayout layout, StonePile quarry, int from, int to)
        {
            foreach (var (start, end) in layout.Sections())
            {
                string obstruction = quarry.BuildObstruction(layout.Kind, start, end, layout.Yaw, layout.Pitch);
                if (obstruction != null)
                    return obstruction;
                foreach (int id in simulationOrder)
                {
                    if (id == from || id == to || id == layout.Id)
                        continue;
                    var other = Layout(id);
                    if (IsLink(other.Kind)
                        ? OverlapsExistingUtility(layout, start, end, other, GetLinkWaypoints(id))
                        : layout.OverlapsSection(start, end, other))
                        return "与现有设备或传送带重叠。";
                }
                foreach (var station in ManualStations)
                    if (layout.OverlapsSection(start, end, station))
                        return "请给手动工位留出空间。";
            }
            return null;
        }

        public string UpdateDevice(int id, Work action)
        {
            if (!nodes.TryGetValue(id, out Entity entity))
                return "设备已不存在。";
            var device = ecs.GetComponentData<DeviceState>(entity);
            var mine = Mine;
            switch (action)
            {
                case Work.Toggle:
                    if (!IsArm(device.Layout.Kind))
                        return "只有机械臂可以切换供料状态。";
                    device.Layout.Paused = !device.Layout.Paused;
                    break;
                case Work.Remove:
                    if (device.Stock > 0)
                    {
                        var contents = ecs.GetBuffer<StoneRange>(entity);
                        if (DeviceContentsDropped != null)
                        {
                            long drop = NextEquipmentDrop--;
                            foreach (var stone in contents)
                                StoreGroundStones(drop, stone);
                            DeviceContentsDropped(device.Layout, drop);
                        }
                        else
                        {
                            var returned = ecs.GetBuffer<StoneRange>(mineEntity);
                            for (int i = 0; i < contents.Length; i++)
                                Add(ref returned, contents[i]);
                        }
                    }
                    foreach (int otherId in simulationOrder)
                    {
                        var other = ecs.GetComponentData<DeviceState>(nodes[otherId]);
                        if (other.Layout.Next != id)
                            continue;
                        other.Layout.Next = 0;
                        if (device.Layout.JoinLength > 0 && other.Layout.Kind == Device.Belt)
                            other.Layout.End = device.Layout.BeforeJoinEnd;
                        ecs.SetComponentData(nodes[otherId], other);
                        break;
                    }
                    if (device.Layout.Kind == Device.Belt && nodes.TryGetValue(device.Layout.Next, out Entity receiver))
                    {
                        var downstream = ecs.GetComponentData<DeviceState>(receiver);
                        if (downstream.Layout.JoinLength > 0)
                        {
                            downstream.Layout.Position = downstream.Layout.BeforeJoinStart;
                            downstream.Layout.JoinLength = 0;
                            ecs.SetComponentData(receiver, downstream);
                        }
                    }
                    if (IsLink(device.Layout.Kind))
                    {
                        linkCount--;
                        linkWaypoints.Remove(id);
                    }
                    else if (device.Layout.Kind == Device.Belt)
                        beltCount--;
                    else
                        stationCount--;
                    var removedLinks = new HashSet<int> { id };
                    foreach (int link in simulationOrder.OrderBy(otherId => otherId))
                    {
                        var attached = Layout(link);
                        if (IsLink(attached.Kind) && (removedLinks.Contains(attached.LinkFrom) || attached.LinkTo == id))
                            removedLinks.Add(link);
                    }
                    for (int i = simulationOrder.Count - 1; i >= 0; i--)
                    {
                        int link = simulationOrder[i];
                        if (link == id || !removedLinks.Contains(link))
                            continue;
                        var attached = ecs.GetComponentData<DeviceState>(nodes[link]);
                        ecs.DestroyEntity(nodes[link]);
                        nodes.Remove(link);
                        linkWaypoints.Remove(link);
                        simulationOrder.RemoveAt(i);
                        linkCount--;
                        mine.Money += attached.Investment * 4 / 5;
                    }
                    nodes.Remove(id);
                    simulationOrder.Remove(id);
                    ecs.DestroyEntity(entity);
                    long refund = device.Investment / 5 * 4 + device.Investment % 5 * 4 / 5;
                    mine.Money += refund;
                    ecs.SetComponentData(mineEntity, mine);
                    LayoutRevision++;
                    string refundNotice = refund > 0 ? $"已拆除，返还 {refund:N0}。" : "已拆除。";
                    return device.Stock > 0 && DeviceContentsDropped != null ? refundNotice + "机内石头已掉落。" : refundNotice;
                case Work.Upgrade:
                    int next = device.Layout.Level + 1;
                    if (!CanUpgrade(device.Layout.Kind) || next > 3 ||
                        (device.Layout.Kind <= Device.WoodPlatform ? next > mine.Tech : !FactoryTechnology.CanUse(mine.Nodes, device.Layout.Kind, next)))
                        return "暂无可用设备升级。";
                    long cost = Price(device.Layout.Kind, next, id);
                    if (mine.Money < cost)
                        return $"升级需要 {cost:N0} 资金。";
                    mine.Money -= cost;
                    device.Investment += cost;
                    device.Layout.Level = next;
                    ecs.SetComponentData(mineEntity, mine);
                    break;
                default:
                    return "";
            }
            ecs.SetComponentData(entity, device);
            LayoutRevision++;
            return action == Work.Toggle ? (device.Layout.Paused ? "已暂停供料。" : "已恢复供料。") : "设备已升级。";
        }

        private void AddDevice(DeviceLayout layout, long investment, StoneRange[] stones, FactorySave.DeviceSave saved = null)
        {
            Entity entity = ecs.CreateEntity();
            var device = new DeviceState { Layout = layout, Investment = investment, FluidIn = saved?.FluidIn ?? 0,
                FluidOut = saved?.FluidOut ?? 0, Energy = saved?.Energy ?? 0, Carry = saved?.Carry ?? 0 };
            var buffer = ecs.AddBuffer<StoneRange>(entity);
            foreach (var stone in stones)
            {
                Add(ref buffer, stone);
                device.Stock += stone.Count;
            }
            ecs.AddComponentData(entity, device);
            nodes.Add(layout.Id, entity);
            simulationOrder.Add(layout.Id);
            if (IsLink(layout.Kind))
            {
                linkCount++;
                if (saved?.LinkWaypoints is { Length: > 0 } waypoints)
                    linkWaypoints.Add(layout.Id, waypoints);
            }
            else if (layout.Kind == Device.Belt)
                beltCount++;
            else
                stationCount++;
        }

        private bool HasPrevious(int id)
        {
            foreach (int other in simulationOrder)
                if (Layout(other).Next == id)
                    return true;
            return false;
        }

        public void Tick()
        {
            var mine = Mine;
            long scannedBefore = mine.Scanned;
            mine.Tick++;
            foreach (var entry in held)
            {
                var sample = ecs.GetComponentData<HeldStone>(entry.Value);
                if (sample.ScanReady == 0 || sample.ScanReady > mine.Tick)
                    continue;
                sample.ScanReady = 0;
                if (Analyze(ref mine, ref sample.Stone))
                {
                    // Kept in the display case. A zero-count sample is released below.
                    sample.Stone.Count = 0;
                }
                ecs.SetComponentData(entry.Value, sample);
            }
            while (true)
            {
                (int Player, int Slot)? claimed = null;
                foreach (var entry in held)
                {
                    if (ecs.GetComponentData<HeldStone>(entry.Value).Stone.Count != 0)
                        continue;
                    claimed = entry.Key;
                    break;
                }
                if (!claimed.HasValue)
                    break;
                ecs.DestroyEntity(held[claimed.Value]);
                held.Remove(claimed.Value);
            }

            RunUtilities(mine);
            Blocked = 0;
            FirstBlocked = 0;
            foreach (int id in simulationOrder)
            {
                Entity entity = nodes[id];
                var state = ecs.GetComponentData<DeviceState>(entity);
                var buffer = ecs.GetBuffer<StoneRange>(entity);
                var kind = state.Layout.Kind;
                if (IsLink(kind) || IsGenerator(kind) || IsFluid(kind))
                    continue;
                if (UsesPower(kind) && (!facilities[id].Powered || facilities[id].Demand == 0))
                {
                    for (int i = 0; i < buffer.Length; i++)
                    {
                        var pending = buffer[i];
                        if (pending.Ready >= mine.Tick)
                        {
                            pending.Ready++;
                            buffer[i] = pending;
                        }
                    }
                    continue;
                }
                MergeReady(ref buffer, mine.Tick);
                state.Blocked = false;
                long rate = Rate(state.Layout) / TickRate;
                if (IsScanner(kind))
                    ScanBufferedStones(ref mine, ref state, ref buffer, rate);
                if (IsCrusher(kind) || kind == Device.Dissolver)
                {
                    long remaining = rate, earned = 0;
                    if (remaining > 0 && IsCrusher(kind) && Ready(buffer, mine.Tick))
                        CrusherImpact?.Invoke(state.Layout, buffer[0].First);
                    while (remaining > 0 && Ready(buffer, mine.Tick))
                    {
                        var batch = Pop(ref buffer, remaining);
                        state.Stock -= batch.Count;
                        Analyze(ref mine, ref batch, destroyed: true);
                        earned += batch.Count * (kind == Device.IndustrialCrusher ? IndustrialPayout(state.Layout.Level) : 1);
                        mine.Crushed += batch.Count;
                        remaining -= batch.Count;
                    }
                    if (earned > 0)
                    {
                        mine.Money += earned;
                        Produced?.Invoke(id, earned, ProductionCue.Coin);
                        if (IsCrusher(kind))
                            Produced?.Invoke(id, 0, ProductionCue.Crush);
                    }
                }
                else if (nodes.TryGetValue(state.Layout.Next, out Entity nextEntity))
                {
                    var next = ecs.GetComponentData<DeviceState>(nextEntity);
                    var nextBuffer = ecs.GetBuffer<StoneRange>(nextEntity);
                    long transfer = IsArm(kind) ? Rate(state.Layout) : rate;
                    long remaining = Math.Min(transfer, Math.Max(0, Capacity(next.Layout, mine.Talents) - next.Stock));
                    if (remaining > 0 && (IsCrusher(next.Layout.Kind) || kind == Device.Belt && next.Layout.HasHopper) &&
                        Ready(buffer, mine.Tick) &&
                        (!IsScanner(kind) || buffer[0].Scanned))
                        HopperFed?.Invoke(next.Layout, state.Layout, buffer[0].First);
                    while (remaining > 0 && Ready(buffer, mine.Tick) &&
                        (!IsScanner(kind) || buffer[0].Scanned))
                    {
                        var batch = Pop(ref buffer, remaining);
                        remaining -= batch.Count;
                        state.Stock -= batch.Count;
                        Enqueue(ref next, ref nextBuffer, batch.First, batch.Count, batch.Scanned, mine.Tick);
                    }
                    state.Blocked = Ready(buffer, mine.Tick) &&
                        next.Stock >= Capacity(next.Layout, mine.Talents);
                    ecs.SetComponentData(nextEntity, next);
                }
                else if (IsArm(kind) || kind == Device.Belt)
                {
                    if (Ready(buffer, mine.Tick))
                    {
                        long limit = IsArm(kind) ? Rate(state.Layout) : rate;
                        var batch = Pop(ref buffer, limit);
                        state.Stock -= batch.Count;
                        if (StoneEjected != null)
                            StoneEjected(state.Layout, batch);
                        else
                        {
                            var returned = ecs.GetBuffer<StoneRange>(mineEntity);
                            Add(ref returned, batch);
                        }
                    }
                }
                else
                    state.Blocked = state.Stock > 0;

                if (IsArm(kind) && !state.Layout.Paused && state.Stock == 0)
                {
                    int batchSize = 1;
                    int remainder = state.Carry;
                    if (kind == Device.IndustrialArm)
                    {
                        int rank = FactoryTechnology.Rank(mine.Nodes, FactoryTechnology.Productivity);
                        int units = IndustrialBatch(state.Layout.Level) * (rank == 3 ? 8 : 4 + rank) + remainder;
                        batchSize = units / 4;
                        remainder = units % 4;
                    }
                    long count = Math.Min(batchSize, mine.Total - mine.Drawn);
                    if (nodes.TryGetValue(state.Layout.Next, out Entity output))
                    {
                        var receiver = ecs.GetComponentData<DeviceState>(output);
                        count = Math.Min(count, Capacity(receiver.Layout, mine.Talents) - receiver.Stock);
                    }
                    if (count > 0 && CanArmReachStone(state.Layout, mine.NextStone))
                    {
                        state.Carry = remainder;
                        Produced?.Invoke(id, 0, ProductionCue.Arm);
                        StoneRange range = Draw(ref mine, count);
                        Enqueue(ref state, ref buffer, range.First, range.Count, false, mine.Tick);
                    }
                }
                if (state.Blocked)
                {
                    Blocked++;
                    if (FirstBlocked == 0)
                        FirstBlocked = id;
                }
                ecs.SetComponentData(entity, state);
            }
            Throughput = (mine.Scanned - scannedBefore) * TickRate;
            ecs.SetComponentData(mineEntity, mine);
        }

        private bool CanArmReachStone(DeviceLayout layout, long next)
        {
            Quarry.SetProgress(next, picked);
            return Quarry.TryPickupPoint(layout, out _);
        }

        private static void ScanBufferedStones(ref MineState mine, ref DeviceState state, ref DynamicBuffer<StoneRange> buffer, long budget)
        {
            for (int i = 0; i < buffer.Length && budget > 0; i++)
            {
                var batch = buffer[i];
                if (batch.Ready > mine.Tick)
                    break;
                if (batch.Scanned)
                    continue;
                if (batch.Count > budget)
                {
                    var remainder = batch;
                    remainder.First += budget;
                    remainder.Count -= budget;
                    batch.Count = budget;
                    buffer.Insert(i + 1, remainder);
                }
                budget -= batch.Count;
                if (!Analyze(ref mine, ref batch))
                {
                    buffer[i] = batch;
                    continue;
                }

                state.Stock--;
                long before = mine.Target - batch.First;
                long after = batch.Count - before - 1;
                buffer.RemoveAt(i);
                if (after > 0)
                    buffer.Insert(i, new StoneRange { First = mine.Target + 1, Count = after, Ready = batch.Ready, Scanned = true });
                if (before > 0)
                    buffer.Insert(i, new StoneRange { First = batch.First, Count = before, Ready = batch.Ready, Scanned = true });
                i--;
            }
        }

        private static bool Analyze(ref MineState mine, ref StoneRange batch, bool destroyed = false)
        {
            if (batch.Scanned)
                return false;
            batch.Scanned = true;
            mine.Scanned += batch.Count;
            if (mine.Discovery != 0 || mine.Target < batch.First || mine.Target >= batch.First + batch.Count)
                return false;
            mine.Discovery = mine.Tick;
            mine.TargetDestroyed = destroyed;
            return true;
        }

        private static long Rate(DeviceLayout layout) => layout.Kind switch
        {
            Device.Belt => 12_000,
            Device.IndustrialArm => IndustrialBatch(layout.Level) * 2,
            Device.IndustrialScanner or Device.IndustrialCrusher => IndustrialRates[layout.Level - 1],
            _ => Rates[layout.Level - 1]
        };
        internal static int TravelTicks(DeviceLayout layout) => layout.Kind switch
        {
            Device.Belt => Mathf.Max(1, Mathf.CeilToInt(layout.BeltLength * TickRate / BeltSpeed)),
            Device.Feeder or Device.IndustrialArm => TickRate - 2 * (layout.Level - 1),
            Device.Dissolver => TickRate,
            Device.Crusher or Device.IndustrialCrusher => StarterCrushTicks,
            _ => 1
        };
        private static long Capacity(DeviceLayout layout, int talents) => Rate(layout) * ((talents & 2) != 0 ? 4 : 2);
        private static bool Ready(DynamicBuffer<StoneRange> buffer, long tick) => buffer.Length != 0 && buffer[0].Ready <= tick;

        private static void Enqueue(ref DeviceState node, ref DynamicBuffer<StoneRange> queue, long first, long count, bool scanned, long tick)
        {
            if (count <= 0)
                return;
            Add(ref queue, new StoneRange { First = first, Count = count, Scanned = scanned, Ready = tick + TravelTicks(node.Layout) });
            node.Stock += count;
        }

        private static void MergeReady(ref DynamicBuffer<StoneRange> queue, long tick)
        {
            if (queue.Length < 2 || queue[1].Ready > tick)
                return;
            var first = queue[0];
            var second = queue[1];
            if (first.First + first.Count != second.First || first.Scanned != second.Scanned)
                return;
            first.Count += second.Count;
            queue[0] = first;
            queue.RemoveAt(1);
        }

        private static void Add(ref DynamicBuffer<StoneRange> queue, StoneRange batch)
        {
            if (queue.Length != 0)
            {
                var last = queue[queue.Length - 1];
                if (last.First + last.Count == batch.First && last.Scanned == batch.Scanned && last.Ready == batch.Ready)
                {
                    last.Count += batch.Count;
                    queue[queue.Length - 1] = last;
                    return;
                }
            }
            queue.Add(batch);
        }

        private static StoneRange Pop(ref DynamicBuffer<StoneRange> queue, long limit)
        {
            var batch = queue[0];
            if (batch.Count <= limit)
            {
                queue.RemoveAt(0);
                return batch;
            }
            var rest = batch;
            rest.First += limit;
            rest.Count -= limit;
            queue[0] = rest;
            batch.Count = limit;
            return batch;
        }

        public FactorySave Snapshot()
        {
            var output = new FactorySave
            {
                Mine = Mine, PickedStones = new long[picked.Count], Devices = new FactorySave.DeviceSave[nodes.Count],
                Equipment = SaveEquipment(), EquipmentDrops = new DroppedStone[EquipmentDrops.Count],
                PlayerPositions = playerPositions.Values.ToArray(),
                StarterCrusherIntegrated = true
            };
            EquipmentDrops.Values.CopyTo(output.EquipmentDrops, 0);
            picked.CopyTo(output.PickedStones);
            var returned = new List<StoneRange>();
            foreach (var batch in ecs.GetBuffer<StoneRange>(mineEntity))
                returned.Add(batch);
            foreach (var sample in held)
                if (!carriedEquipment.ContainsKey(sample.Key.Player))
                    returned.Add(ecs.GetComponentData<HeldStone>(sample.Value).Stone);
            foreach (var stones in dropped.Values)
                returned.AddRange(stones);
            output.Returned = returned.ToArray();
            for (int i = 0; i < simulationOrder.Count; i++)
            {
                Entity entity = nodes[simulationOrder[i]];
                var node = ecs.GetComponentData<DeviceState>(entity);
                var buffer = ecs.GetBuffer<StoneRange>(entity);
                var batches = new StoneRange[buffer.Length];
                for (int j = 0; j < batches.Length; j++)
                    batches[j] = buffer[j];
                output.Devices[i] = new FactorySave.DeviceSave { Layout = node.Layout, Investment = node.Investment, Stones = batches,
                    LinkWaypoints = GetLinkWaypoints(node.Layout.Id),
                    FluidIn = node.FluidIn, FluidOut = node.FluidOut, Energy = node.Energy, Carry = node.Carry };
            }
            return output;
        }

    }
}

