using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tomorin
{
    internal sealed class StonePile
    {
        public const float Cell = .09f;
        public const float Rise = .06f;
        public const float Front = 19.2f;
        public const float Reach = 2.6f;
        public const int SolidMask = 1 << 8;

        public readonly long Total;
        public readonly int Radius, Width, Layers, SurfaceCapacity, CoreLayers;
        public readonly float CenterZ;
        public readonly Vector2Int[] Columns;
        public readonly uint[] LayerStarts;
        public readonly List<Vector2Int> PickedByColumn = new();
        private readonly Dictionary<int, Vector2Int> holes = new();
        private long cursor = -1;
        private int pickedCount = -1;
        private int bottomLayer, bottomOffset;

        public float HalfWidth => Mathf.Max(31, Radius * Cell + 8);
        public float Back => 2 * CenterZ - Front + 8;
        public int BottomLayer => bottomLayer;
        public int BottomOffset => bottomOffset;

        public StonePile(long total)
        {
            Total = total;
            Radius = Mathf.CeilToInt((float)Math.Pow(total / 11.2, 1.0 / 3));
            Width = 2 * Radius + 1;
            CenterZ = Front + (Radius + .5f) * Cell;
            Columns = new Vector2Int[Width * Width];
            var weights = new float[Columns.Length];
            double weightSum = 0;
            for (int z = -Radius; z <= Radius; z++)
            for (int x = -Radius; x <= Radius; x++)
            {
                float u = (float)x / Radius, v = (float)z / Radius;
                float radius = Mathf.Sqrt(u * u + v * v);
                float outline = .962f + .067f * Noise(4 + u * 2.6f, 5 + v * 2.6f);
                float distance = radius / outline;
                if (distance >= 1)
                    continue;

                float taperStart = .68f + .13f * Noise(10 + u * 2.1f, 3 + v * 2.1f);
                float taper = Mathf.InverseLerp(taperStart, 1, distance);
                float crown = .88f + .16f * (1 - distance * distance) +
                    .19f * Noise(8 + u * 3.2f, 14 + v * 3.2f) + .065f * Noise(5 + u * 8, 7 + v * 8);
                float weight = Mathf.Max(.001f, crown * (1 - taper * taper * (3 - 2 * taper)));
                weights[At(x, z)] = weight;
                weightSum += weight;
            }

            int tallest = 0;
            long assigned = 0;
            double scale = total / weightSum;
            for (int i = 0; i < weights.Length; i++)
            {
                if (weights[i] == 0)
                    continue;
                int height = Math.Max(1, (int)(weights[i] * scale));
                Columns[i].y = height;
                assigned += height;
            }
            for (int i = 0; assigned != total; i = (i + 1) % Columns.Length)
            {
                int height = Columns[i].y;
                if (height == 0 || (assigned > total && height == 1))
                    continue;
                int change = assigned < total ? 1 : -1;
                Columns[i].y += change;
                assigned += change;
            }
            foreach (var column in Columns)
                tallest = Math.Max(tallest, column.y);
            Layers = tallest;

            var heightCounts = new int[Layers + 1];
            foreach (var column in Columns)
                heightCounts[column.y]++;
            var nextRank = new int[Layers + 1];
            int active = 0;
            for (int height = Layers; height > 0; height--)
            {
                nextRank[height] = active;
                active += heightCounts[height];
            }
            int count = active;
            for (int i = 0; i < Columns.Length; i++)
                if (Columns[i].y > 0)
                    Columns[i].x = nextRank[Columns[i].y]++;

            LayerStarts = new uint[Layers + 1];
            for (int layer = 0; layer < Layers; layer++)
            {
                LayerStarts[layer + 1] = LayerStarts[layer] + (uint)active;
                active -= heightCounts[layer + 1];
            }

            int surfaceCount = 0;
            int core = Layers;
            int coreRadiusSquared = Mathf.FloorToInt(Radius * Radius * .57f * .57f);
            for (int z = -Radius; z <= Radius; z++)
            for (int x = -Radius; x <= Radius; x++)
            {
                int height = InitialHeight(x, z);
                if (height == 0)
                    continue;
                if (x * x + z * z <= coreRadiusSquared)
                    core = Math.Min(core, height);
                int neighbor = Minimum(InitialHeight(x - 1, z), InitialHeight(x + 1, z),
                    InitialHeight(x, z - 1), InitialHeight(x, z + 1));
                surfaceCount += Math.Max(1, height - neighbor);
            }
            // An unfinished mining round can remove one extra stone in a neighboring column.
            SurfaceCapacity = surfaceCount + count;
            CoreLayers = core;
        }

        private bool Within(int x, int z) => Math.Abs(x) <= Radius && Math.Abs(z) <= Radius;
        private int At(int x, int z) => (z + Radius) * Width + x + Radius;
        private int InitialHeight(int x, int z) => Within(x, z) ? Columns[At(x, z)].y : 0;
        private static int Minimum(int a, int b, int c, int d) => Math.Min(Math.Min(a, b), Math.Min(c, d));

        internal long ChooseTarget()
        {
            int radius = Mathf.FloorToInt(Radius * .5f);
            int x, z;
            do
            {
                x = System.Security.Cryptography.RandomNumberGenerator.GetInt32(-radius, radius + 1);
                z = System.Security.Cryptography.RandomNumberGenerator.GetInt32(-radius, radius + 1);
            } while (x * x + z * z > radius * radius);
            int layer = System.Security.Cryptography.RandomNumberGenerator.GetInt32(CoreLayers / 4, CoreLayers * 3 / 4);
            return LayerStarts[layer] + Columns[At(x, z)].x;
        }

        private int LayerOf(long id)
        {
            int low = 0, high = Layers;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (LayerStarts[mid] <= id)
                    low = mid;
                else
                    high = mid - 1;
            }
            return low;
        }

        public Vector2Int AddressOf(long id)
        {
            int layer = LayerOf(id);
            return new Vector2Int((int)(id - LayerStarts[layer]), layer);
        }

        public void SetProgress(long next, ISet<long> picked)
        {
            if (cursor == next && pickedCount == picked.Count)
                return;
            cursor = next;
            pickedCount = picked.Count;
            bottomLayer = LayerOf(next);
            bottomOffset = (int)(next - LayerStarts[bottomLayer]);
            holes.Clear();
            PickedByColumn.Clear();
            foreach (long id in picked)
            {
                if (id < next)
                    continue;
                Vector2Int address = AddressOf(id);
                PickedByColumn.Add(address);
            }
            PickedByColumn.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            for (int first = 0; first < PickedByColumn.Count;)
            {
                int rank = PickedByColumn[first].x;
                int end = first + 1;
                while (end < PickedByColumn.Count && PickedByColumn[end].x == rank)
                    end++;
                holes.Add(rank, new Vector2Int(first, end));
                first = end;
            }
        }

        private int RemovedBottom(int rank) => bottomLayer + (rank < bottomOffset ? 1 : 0);

        public int HeightAt(int x, int z)
        {
            if (!Within(x, z))
                return 0;
            Vector2Int entry = Columns[At(x, z)];
            return Math.Max(0, entry.y - RemovedBottom(entry.x) -
                (holes.TryGetValue(entry.x, out var missing) ? missing.y - missing.x : 0));
        }

        internal float SurfaceHeight(Vector3 point, float radius = 0)
        {
            float x = point.x / Cell, z = (point.z - CenterZ) / Cell;
            float margin = radius / Cell;
            if (Mathf.Abs(x) > Radius + margin + 1 || Mathf.Abs(z) > Radius + margin + 1)
                return 0;
            int height = 0;
            for (int row = Mathf.RoundToInt(z - margin); row <= Mathf.RoundToInt(z + margin); row++)
                for (int col = Mathf.RoundToInt(x - margin); col <= Mathf.RoundToInt(x + margin); col++)
                    height = Mathf.Max(height, HeightAt(col, row));
            return height * Rise;
        }

        internal bool WithinBuildBounds(Vector3 point) => Mathf.Abs(point.x) <= HalfWidth - 1 &&
            point.y >= 0 && point.y <= 5 && point.z >= -18 && point.z <= Back - 1;

        internal float PlacementBaseHeight(DeviceLayout placement)
        {
            Quaternion rotation = placement.Rotation;
            Vector2 half = DeviceLayout.PlacementHalfSize(placement.Kind);
            float height = 0;
            for (int z = -4; z <= 4; z++)
                for (int x = -4; x <= 4; x++)
                {
                    Vector3 offset = rotation * new Vector3(x * half.x / 4, 0, z * half.y / 4);
                    height = Mathf.Max(height, SurfaceHeight(placement.Position + offset, .09f) - offset.y);
                }
            return height;
        }

        internal string BuildObstruction(Device kind, Vector3 start, Vector3 end, float yaw, float pitch)
        {
            if (!WithinBuildBounds(start) || !float.IsFinite(yaw) || !float.IsFinite(pitch) ||
                kind == Device.Belt && !WithinBuildBounds(end))
                return "这个位置超出工坊建造范围。";

            if (kind == Device.Belt)
            {
                Vector3 span = end - start;
                Vector3 side = Vector3.Cross(Vector3.up, span).normalized * .47f;
                int steps = Mathf.Max(1, Mathf.CeilToInt(span.magnitude / (2 * Cell)));
                for (int i = 0; i <= steps; i++)
                {
                    Vector3 point = Vector3.Lerp(start, end, (float)i / steps);
                    float underside = Mathf.Max(.03f, point.y - .18f);
                    if (SurfaceHeight(point - side) > underside || SurfaceHeight(point) > underside ||
                        SurfaceHeight(point + side) > underside)
                        return "传送带与矿堆相交，请移开或抬高。";
                }
                return null;
            }

            var rotation = Quaternion.Euler(pitch, yaw, 0);
            Vector2 halfSize = DeviceLayout.PlacementHalfSize(kind);
            int levels = pitch == 0 ? 0 : 4;
            var body = new DeviceLayout { Kind = kind };
            for (int y = 0; y <= levels; y++)
                for (int z = -4; z <= 4; z++)
                    for (int x = -4; x <= 4; x++)
                    {
                        Vector3 corner = start + rotation * new Vector3(x * halfSize.x / 4, y * body.BodyHeight / 4, z * halfSize.y / 4);
                        if (corner.y < -.01f || SurfaceHeight(corner) > corner.y + .06f)
                            return "设备与地面或矿堆相交，请移开或抬高。";
                    }

            if (FactorySimulation.IsArm(kind) && !TryPickupPoint(new DeviceLayout
                { Kind = kind, Position = start, Yaw = yaw, Pitch = pitch }, out _))
                return "请让机械臂正面对准矿堆，后方留给传送带。";
            return null;
        }

        internal const float FeederLinkLength = 1.4f;
        internal const float FeederShoulderHeight = .86f;
        internal const float FeederGripOffset = .24f;

        internal bool TryPickupPoint(DeviceLayout layout, out Vector3 point)
        {
            const float step = .25f;
            const float reach = 2 * FeederLinkLength - .05f;
            const int search = (int)(reach / step) + 1;
            Quaternion rotation = layout.Rotation;
            Quaternion horizontalFacing = Quaternion.Euler(0, -layout.Yaw, 0);
            Vector3 shoulder = layout.Position + rotation * (Vector3.up * (FeederShoulderHeight - FeederGripOffset));
            float front = DeviceLayout.PlacementHalfSize(layout.Kind).y + Cell * .5f;
            point = default;
            float nearest = reach * reach;
            for (int z = -search; z <= search; z++)
            for (int x = -search; x <= search; x++)
            {
                float px = shoulder.x + x * step;
                float pz = shoulder.z + z * step;
                int colX = Mathf.RoundToInt(px / Cell);
                int colZ = Mathf.RoundToInt((pz - CenterZ) / Cell);
                int level = HeightAt(colX, colZ) - 1;
                if (level < 0)
                    continue;
                Vector3 candidate = Center(colX, colZ, level, StoneAt(colX, colZ, level));
                Vector3 local = horizontalFacing * (candidate - layout.Position);
                float distance = (candidate - shoulder).sqrMagnitude;
                if (local.z > -front || Mathf.Abs(local.x) > -local.z || distance >= nearest)
                    continue;
                point = candidate;
                nearest = distance;
            }
            return nearest < reach * reach;
        }

        private long StoneAt(int x, int z, int level)
        {
            int rank = Columns[At(x, z)].x;
            int original = level + RemovedBottom(rank);
            if (holes.TryGetValue(rank, out var missing))
                for (int i = missing.x; i < missing.y; i++)
                {
                    if (PickedByColumn[i].y > original)
                        break;
                    original++;
                }
            return LayerStarts[original] + rank;
        }

        private static uint Variation(long id)
        {
            uint value = unchecked((uint)id * 747796405u + 2891336453u);
            value = unchecked((value ^ (value >> 16)) * 2246822519u);
            return value ^ (value >> 13);
        }

        private static float Noise(float x, float z)
        {
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            float sx = x - ix, sz = z - iz;
            sx = sx * sx * (3 - 2 * sx);
            sz = sz * sz * (3 - 2 * sz);
            float Sample(int a, int b) =>
                (Variation(unchecked((uint)a * 73856093u ^ (uint)b * 19349663u)) & 65535) / 65535f - .5f;
            return Mathf.LerpUnclamped(Mathf.LerpUnclamped(Sample(ix, iz), Sample(ix + 1, iz), sx),
                Mathf.LerpUnclamped(Sample(ix, iz + 1), Sample(ix + 1, iz + 1), sx), sz);
        }

        private static float Offset(uint bits) => (bits & 255) / 255f - .5f;

        private Vector3 Center(int x, int z, int level, long id)
        {
            uint variation = Variation(id);
            return new Vector3((x + Offset(variation) * .92f) * Cell,
                (level + .5f + Offset(variation >> 16) * .94f) * Rise,
                CenterZ + (z + Offset(variation >> 8) * .92f) * Cell);
        }

        public bool Pick(Ray ray, long next, ISet<long> picked, out long id)
        {
            id = -1;
            if (next >= Total)
                return false;
            float distance = Reach;
            if (Physics.Raycast(ray, out var hit, distance, SolidMask, QueryTriggerInteraction.Ignore))
                distance = hit.distance;
            float height = Layers * Rise;
            var bounds = new Bounds(new Vector3(0, height / 2, CenterZ),
                new Vector3((Width + 2) * Cell, height + Cell * 2, (Width + 2) * Cell));
            if (!bounds.IntersectRay(ray, out float near) || near > distance)
                return false;

            SetProgress(next, picked);
            float closest = distance;
            for (float t = Mathf.Max(0, near); t <= Mathf.Min(distance, closest + Cell); t += Cell * .5f)
            {
                Vector3 point = ray.GetPoint(t);
                int cx = Mathf.RoundToInt(point.x / Cell);
                int cy = Mathf.FloorToInt(point.y / Rise);
                int cz = Mathf.RoundToInt((point.z - CenterZ) / Cell);
                for (int x = cx - 1; x <= cx + 1; x++)
                for (int z = cz - 1; z <= cz + 1; z++)
                {
                    int heightAt = HeightAt(x, z);
                    if (heightAt == 0)
                        continue;
                    int neighbor = Minimum(HeightAt(x - 1, z), HeightAt(x + 1, z), HeightAt(x, z - 1), HeightAt(x, z + 1));
                    int exposed = Math.Min(heightAt - 1, neighbor);
                    for (int level = Math.Max(exposed, cy - 1); level <= Math.Min(heightAt - 1, cy + 1); level++)
                    {
                        long candidate = StoneAt(x, z, level);
                        Vector3 offset = Center(x, z, level, candidate) - ray.origin;
                        float projected = Vector3.Dot(offset, ray.direction);
                        if (projected < 0 || projected > closest || (offset - projected * ray.direction).sqrMagnitude > Cell * Cell * .56f)
                            continue;
                        closest = projected;
                        id = candidate;
                    }
                }
            }
            return id >= 0;
        }
    }
}
