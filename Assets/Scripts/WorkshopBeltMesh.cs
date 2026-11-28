using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tomorin
{
    public sealed class WorkshopBeltMesh : MonoBehaviour
    {
        private const int CurveSteps = 8;
        private readonly Vector3[] centers = new Vector3[CurveSteps + 2];
        private readonly Vector3[] sides = new Vector3[CurveSteps + 2];
        private readonly List<Vector3> vertices = new();
        private readonly List<int> triangles = new();
        private Mesh deck, rails;
        private MeshCollider deckCollider;

        internal void Initialize(Material frame, Material guard, bool solid)
        {
            deck = CreatePart("Belt frame", frame, out var frameObject);
            rails = CreatePart("Guard rails", guard, out _);
            if (solid)
                deckCollider = frameObject.AddComponent<MeshCollider>();
        }

        internal void SetPath(DeviceLayout layout, bool joinOnly = false)
        {
            bool curved = layout.JoinLength > 0;
            gameObject.SetActive(!joinOnly || curved);
            if (joinOnly && !curved)
                return;

            int count = 0;
            Vector3 straight = layout.End - layout.StraightStart;
            Vector3 lift = deckCollider == null ? Vector3.up * .008f : Vector3.zero;
            if (curved)
            {
                Vector3 incoming = Vector3.ProjectOnPlane(layout.JoinControl - layout.Position, Vector3.up);
                Vector3 outgoing = Vector3.ProjectOnPlane(layout.JoinEnd - layout.JoinControl, Vector3.up);
                float turnArea = Vector3.Cross(incoming, outgoing).magnitude;
                float width = 1;
                if (turnArea > .00001f)
                {
                    Vector3 change = outgoing - incoming;
                    float tightest = Mathf.Clamp01(-Vector3.Dot(incoming, change) / change.sqrMagnitude);
                    float speed = Vector3.Lerp(incoming, outgoing, tightest).magnitude;
                    float radius = 2 * speed * speed * speed / turnArea;
                    width = Mathf.Min(1, radius / .50f);
                }
                for (int i = 0; i <= CurveSteps; i++)
                {
                    float t = i / (float)CurveSteps;
                    SetSection(count++, layout.JoinPoint(t) + lift, Vector3.Lerp(incoming, outgoing, t), width);
                }
            }
            else
                SetSection(count++, layout.Position + lift, straight);
            if (!joinOnly && (straight.sqrMagnitude > .000001f || !curved))
                SetSection(count++, layout.End + lift, straight);

            BeginPart();
            AddStrip(count, -.47f, .47f, -.18f, 0);
            UpdatePart(deck);
            BeginPart();
            AddStrip(count, -.4575f, -.4025f, .002f, .13f);
            AddStrip(count, .4025f, .4575f, .002f, .13f);
            UpdatePart(rails);
            if (deckCollider != null)
                deckCollider.sharedMesh = deck;
        }

        private void SetSection(int index, Vector3 position, Vector3 tangent, float width = 1)
        {
            centers[index] = transform.InverseTransformPoint(position);
            Vector3 right = Vector3.Cross(Vector3.up, tangent).normalized;
            sides[index] = transform.InverseTransformDirection(right == Vector3.zero ? Vector3.right : right) * width;
        }

        private void AddStrip(int count, float left, float right, float bottom, float top)
        {
            var offsets = new Vector2[] { new(left, bottom), new(right, bottom), new(right, top), new(left, top) };
            Vector3 Corner(int row, int corner) =>
                centers[row] + sides[row] * offsets[corner].x + Vector3.up * offsets[corner].y;
            for (int side = 0; side < 4; side++)
            {
                int start = vertices.Count;
                for (int i = 0; i < count; i++)
                {
                    vertices.Add(Corner(i, side));
                    vertices.Add(Corner(i, (side + 1) % 4));
                    if (i == 0)
                        continue;
                    int a = start + (i - 1) * 2;
                    AddTriangle(a, a + 1, a + 2);
                    AddTriangle(a + 1, a + 3, a + 2);
                }
            }

            // Recess the end faces so adjacent belts never draw two caps in the same plane.
            for (int end = 0; end < 2; end++)
            {
                int row = end == 0 ? 0 : count - 1;
                int neighbor = end == 0 ? 1 : count - 2;
                Vector3 inset = Vector3.ClampMagnitude((centers[neighbor] - centers[row]) * .25f, .012f);
                int a = vertices.Count;
                for (int corner = 0; corner < 4; corner++)
                    vertices.Add(Corner(row, corner) + inset);
                if (end == 0)
                {
                    AddTriangle(a, a + 2, a + 1);
                    AddTriangle(a, a + 3, a + 2);
                }
                else
                {
                    AddTriangle(a, a + 1, a + 2);
                    AddTriangle(a, a + 2, a + 3);
                }
            }
        }

        private void AddTriangle(int a, int b, int c)
        {
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }

        private Mesh CreatePart(string label, Material material, out GameObject part)
        {
            part = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer)) { layer = WorkshopView.OccluderLayer };
            part.transform.SetParent(transform, false);
            var renderer = part.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            var mesh = new Mesh { name = label };
            mesh.MarkDynamic();
            part.GetComponent<MeshFilter>().sharedMesh = mesh;
            return mesh;
        }

        private void BeginPart()
        {
            vertices.Clear();
            triangles.Clear();
        }

        private void UpdatePart(Mesh mesh)
        {
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
        }

        private void OnDestroy()
        {
            Destroy(deck);
            Destroy(rails);
        }
    }
}
