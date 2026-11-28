using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tomorin
{
    internal sealed class StonePileView
    {
        private const float MeshRefreshInterval = .2f;
        private const int SupportResolution = 201, CollisionResolution = 129;
        private readonly Camera camera;
        private readonly WorkshopStage stage;
        private readonly Mesh stone, collisionMesh, supportMesh;
        private readonly Material supportMaterial, stoneMaterial;
        private readonly MeshCollider collision;
        private readonly GameObject body;
        private readonly Plane[] frustum = new Plane[6];
        private readonly Vector4[] clipPlanes = new Vector4[6];
        private readonly Vector3[] supportVertices = new Vector3[SupportResolution * SupportResolution];
        private readonly Vector3[] collisionVertices = new Vector3[CollisionResolution * CollisionResolution];
        private readonly List<int> meshIndices = new((SupportResolution - 1) * (SupportResolution - 1) * 6);
        private readonly ISet<long> picked;
        private readonly HashSet<long> knownPicked = new();
        private readonly ComputeShader culling;
        private readonly int settleKernel, visibilityKernel;
        private GraphicsBuffer columns, layers, settled, removed, visible, arguments;
        private Bounds bounds;
        private StonePile pile;
        private Vector2Int falling = new(-1, -1);
        private float fallAt = float.NegativeInfinity;
        private int capacity, uploadedRevision = -1, revision;
        private int supportBottom = -1, supportRevision = -1, collisionBottom = -1, collisionRevision = -1;
        private float supportRefreshAt, collisionRefreshAt;
        private long next = -1, generatedNext = -1;
        private Vector3 culledPosition;
        private Quaternion culledRotation;
        private Matrix4x4 culledProjection;

        public StonePileView(WorkshopStage stage, ISet<long> picked)
        {
            this.stage = stage;
            this.picked = picked;
            camera = stage.ViewCamera;
            stone = new Mesh { name = "Stone impostor bounds" };
            stone.vertices = new[]
            {
                new Vector3(-1, -1, 0), new Vector3(-1, 1, 0),
                new Vector3(1, 1, 0), new Vector3(1, -1, 0)
            };
            stone.triangles = new[] { 0, 1, 2, 0, 2, 3 };

            supportMaterial = new Material(Resources.Load<Material>("Pyramid Stones"));
            supportMaterial.SetColor("_BaseColor", stage.Ore.color);
            supportMaterial.SetColor("_DarkColor", stage.WeatheredOre.color);
            supportMaterial.SetFloat("_RockSpacing", StonePile.Cell);
            supportMaterial.renderQueue = (int)RenderQueue.Geometry - 1;
            stoneMaterial = new Material(supportMaterial) { enableInstancing = true };
            stoneMaterial.EnableKeyword("_STONE_DETAIL");
            stoneMaterial.renderQueue = (int)RenderQueue.Geometry;
            if (SystemInfo.supportsComputeShaders)
            {
                var compute = Resources.Load<ComputeShader>("PyramidVisibility");
                if (compute != null && compute.HasKernel("SettleColumns") && compute.HasKernel("CullStones"))
                {
                    culling = Object.Instantiate(compute);
                    settleKernel = culling.FindKernel("SettleColumns");
                    visibilityKernel = culling.FindKernel("CullStones");
                }
            }

            body = new GameObject("Stone pile");
            body.transform.SetParent(stage.transform, false);
            collision = body.AddComponent<MeshCollider>();
            collisionMesh = new Mesh { name = "Stone pile collision" };
            supportMesh = new Mesh { name = "Stone pile interior", indexFormat = IndexFormat.UInt32 };
            body.AddComponent<MeshFilter>().sharedMesh = supportMesh;
            var renderer = body.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = supportMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        internal StonePile Quarry => pile;

        internal bool Raycast(Ray ray, float distance, out RaycastHit hit) => collision.Raycast(ray, out hit, distance);

        internal bool BlocksBuilding(DeviceLayout layout, Vector3 start, Vector3 end) =>
            pile != null && pile.BuildObstruction(layout.Kind, start, end, layout.Yaw, layout.Pitch) != null;

        internal bool TryPickupPoint(DeviceLayout layout, out Vector3 point)
        {
            point = default;
            return pile != null && pile.TryPickupPoint(layout, out point);
        }

        public void Update(RoomStatus status, int holesRevision)
        {
            if (status.Total == 0)
                return;
            float now = Time.unscaledTime;
            if (pile == null || pile.Total != status.Total)
            {
                pile = new StonePile(status.Total);
                stage.FitQuarry(pile);
                supportBottom = collisionBottom = -1;
                knownPicked.Clear();
                knownPicked.UnionWith(picked);
                falling = new Vector2Int(-1, -1);
                fallAt = float.NegativeInfinity;
                if (culling != null)
                    AllocateLayout();
            }

            if (next != status.NextStone)
            {
                next = status.NextStone;
                knownPicked.RemoveWhere(id => id < next);
            }
            if (revision != holesRevision)
            {
                foreach (long id in picked)
                    if (knownPicked.Add(id))
                    {
                        falling = pile.AddressOf(id);
                        fallAt = now;
                    }
                revision = holesRevision;
            }
            pile.SetProgress(next, picked);

            int bottom = pile.BottomLayer;
            bool rebuiltSupport = false;
            if ((bottom != supportBottom || revision != supportRevision) &&
                (supportBottom < 0 || next >= pile.Total || now >= supportRefreshAt))
            {
                BuildMesh(supportMesh, supportVertices, SupportResolution, true);
                supportBottom = bottom;
                supportRevision = revision;
                supportRefreshAt = now + MeshRefreshInterval;
                rebuiltSupport = true;
            }

            // Keep the collider cook off the same frame as a routine visual mesh rebuild.
            if ((bottom != collisionBottom || revision != collisionRevision) &&
                (collisionBottom < 0 || next >= pile.Total || (!rebuiltSupport && now >= collisionRefreshAt)))
            {
                collision.sharedMesh = null;
                BuildMesh(collisionMesh, collisionVertices, CollisionResolution, false);
                if (collisionMesh.vertexCount != 0)
                    collision.sharedMesh = collisionMesh;
                collisionBottom = bottom;
                collisionRevision = revision;
                collisionRefreshAt = now + MeshRefreshInterval;
            }
        }

        public bool Pick(Ray ray, out long id)
        {
            id = -1;
            return pile != null && pile.Pick(ray, next, picked, out id);
        }

        public void Render()
        {
            if (pile == null || visible == null || next >= pile.Total)
                return;

            var view = camera.transform;
            Matrix4x4 projection = camera.projectionMatrix;
            bool regenerate = generatedNext != next || uploadedRevision != revision;
            if (regenerate || view.position != culledPosition || view.rotation != culledRotation || projection != culledProjection)
            {
                GeometryUtility.CalculateFrustumPlanes(camera, frustum);
                if (!GeometryUtility.TestPlanesAABB(frustum, bounds))
                    return;
                if (regenerate)
                    SettleColumns();
                Cull(view.position);
                culledPosition = view.position;
                culledRotation = view.rotation;
                culledProjection = projection;
            }

            float age = Mathf.Clamp01((Time.unscaledTime - fallAt) / .23f);
            stoneMaterial.SetFloat("_Settlement", StonePile.Rise * (1 - age * age));
            var settings = new RenderParams(stoneMaterial)
            {
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false,
                worldBounds = bounds, motionVectorMode = MotionVectorGenerationMode.ForceNoMotion
            };
            Graphics.RenderMeshIndirect(settings, stone, arguments);
        }

        private void AllocateLayout()
        {
            columns?.Dispose();
            layers?.Dispose();
            settled?.Dispose();
            arguments?.Dispose();
            columns = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pile.Columns.Length, sizeof(int) * 2);
            columns.SetData(pile.Columns);
            layers = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pile.LayerStarts.Length, sizeof(uint));
            layers.SetData(pile.LayerStarts);
            settled = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pile.Columns.Length, sizeof(int) * 4);
            arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments, 1, GraphicsBuffer.IndirectDrawIndexedArgs.size);
            arguments.SetData(new[]
            {
                new GraphicsBuffer.IndirectDrawIndexedArgs { indexCountPerInstance = stone.GetIndexCount(0) }
            });
            culling.SetInt("_Width", pile.Width);
            culling.SetVector("_Layout", new Vector4(StonePile.Cell, StonePile.Rise, pile.CenterZ, pile.Radius));
            culling.SetBuffer(settleKernel, "_LayoutColumns", columns);
            culling.SetBuffer(settleKernel, "_SettledColumns", settled);
            culling.SetBuffer(visibilityKernel, "_SettledColumns", settled);
            culling.SetBuffer(visibilityKernel, "_LayoutColumns", columns);
            culling.SetBuffer(visibilityKernel, "_LayerStarts", layers);
            float height = pile.Layers * StonePile.Rise;
            float span = pile.Width * StonePile.Cell + .5f;
            bounds = new Bounds(new Vector3(0, height / 2, pile.CenterZ), new Vector3(span, height + .5f, span));
            AllocateVisible(pile.SurfaceCapacity + 4096);
            generatedNext = -1;
            uploadedRevision = -1;
        }

        private void AllocateVisible(int count)
        {
            visible?.Dispose();
            capacity = count;
            visible = new GraphicsBuffer(GraphicsBuffer.Target.Append, count, 16);
            culling.SetBuffer(visibilityKernel, "_VisibleStones", visible);
            stoneMaterial.SetBuffer("_VisibleStones", visible);
        }

        private void SettleColumns()
        {
            var holes = pile.PickedByColumn;
            int required = pile.SurfaceCapacity + 4 * holes.Count;
            if (required > capacity)
                AllocateVisible(required + 4096);

            if (removed == null || removed.count < holes.Count)
            {
                removed?.Dispose();
                removed = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    Mathf.Max(16, Mathf.NextPowerOfTwo(holes.Count)), sizeof(int) * 2);
                culling.SetBuffer(settleKernel, "_RemovedLayers", removed);
                culling.SetBuffer(visibilityKernel, "_RemovedLayers", removed);
            }
            if (holes.Count != 0)
                removed.SetData(holes);
            culling.SetInt("_RemovedCount", holes.Count);
            culling.SetInt("_BottomLayer", pile.BottomLayer);
            culling.SetInt("_BottomOffset", pile.BottomOffset);
            culling.SetInts("_FallingColumn", falling.x, falling.y);
            float coreHeight = (pile.CoreLayers - pile.BottomLayer - holes.Count - 1) * StonePile.Rise - .4f;
            culling.SetVector("_Core", new Vector4(pile.Radius * StonePile.Cell * .54f, coreHeight, 0, 0));
            int grid = (pile.Width + 15) / 16;
            culling.Dispatch(settleKernel, grid, grid, 1);
            generatedNext = next;
            uploadedRevision = revision;
        }

        private void Cull(Vector3 eye)
        {
            for (int i = 0; i < frustum.Length; i++)
            {
                Plane plane = frustum[i];
                clipPlanes[i] = new Vector4(plane.normal.x, plane.normal.y, plane.normal.z, plane.distance);
            }
            culling.SetVectorArray("_Frustum", clipPlanes);
            culling.SetVector("_Eye", eye);
            visible.SetCounterValue(0);
            int grid = (pile.Width + 15) / 16;
            culling.Dispatch(visibilityKernel, grid, grid, 1);
            GraphicsBuffer.CopyCount(visible, arguments, sizeof(uint));
        }

        private float SampleHeight(float x, float z)
        {
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            return StonePile.Rise * Mathf.Lerp(
                Mathf.Lerp(pile.HeightAt(ix, iz), pile.HeightAt(ix + 1, iz), x - ix),
                Mathf.Lerp(pile.HeightAt(ix, iz + 1), pile.HeightAt(ix + 1, iz + 1), x - ix), z - iz);
        }

        private void BuildMesh(Mesh mesh, Vector3[] vertices, int resolution, bool visual)
        {
            mesh.Clear();
            if (next >= pile.Total)
                return;

            float edge = pile.Radius + 1;
            float interval = 2 * edge / (resolution - 1);
            meshIndices.Clear();
            for (int row = 0; row < resolution; row++)
            for (int column = 0; column < resolution; column++)
            {
                float x = -edge + column * interval, z = -edge + row * interval;
                float height = SampleHeight(x, z);
                if (visual)
                {
                    float margin = interval * .32f;
                    float horizontal = Mathf.Min(SampleHeight(x - margin, z), SampleHeight(x + margin, z));
                    float depth = Mathf.Min(SampleHeight(x, z - margin), SampleHeight(x, z + margin));
                    height = Mathf.Min(height, Mathf.Min(horizontal, depth)) - .15f;
                }
                vertices[row * resolution + column] = new Vector3(x * StonePile.Cell,
                    Mathf.Max(-.035f, height), pile.CenterZ + z * StonePile.Cell);
            }
            for (int row = 0; row < resolution - 1; row++)
            for (int column = 0; column < resolution - 1; column++)
            {
                int a = row * resolution + column, b = a + resolution;
                if (vertices[a].y <= 0 && vertices[b].y <= 0 && vertices[a + 1].y <= 0 && vertices[b + 1].y <= 0)
                    continue;
                meshIndices.Add(a);
                meshIndices.Add(b);
                meshIndices.Add(a + 1);
                meshIndices.Add(a + 1);
                meshIndices.Add(b);
                meshIndices.Add(b + 1);
            }
            mesh.vertices = vertices;
            mesh.SetTriangles(meshIndices, 0);
            if (visual)
                mesh.RecalculateNormals();
        }

        public void Dispose()
        {
            columns?.Dispose();
            layers?.Dispose();
            settled?.Dispose();
            removed?.Dispose();
            visible?.Dispose();
            arguments?.Dispose();
            if (culling != null)
                Object.Destroy(culling);
            Object.Destroy(body);
            Object.Destroy(stone);
            Object.Destroy(supportMesh);
            Object.Destroy(collisionMesh);
            Object.Destroy(supportMaterial);
            Object.Destroy(stoneMaterial);
        }
    }
}
