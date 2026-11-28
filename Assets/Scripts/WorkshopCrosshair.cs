using DG.Tweening;
using UnityEngine;
using UnityEngine.UI;

namespace Tomorin
{
    public sealed class WorkshopCrosshair : MaskableGraphic
    {
        private const int Segments = 96;
        private const float TransitionDuration = .13f;
        private const float TargetRadius = 11.5f;
        private const float RemovalRadius = 16.75f;
        private const float StrokeWidth = 2.5f;
        private bool onTarget, placementBlocked;
        private float blend, removalProgress;
        private Tween transition;

        internal void SetRemovalProgress(float progress)
        {
            if (removalProgress == progress)
                return;
            removalProgress = progress;
            SetVerticesDirty();
        }

        internal void SetPlacementBlocked(bool blocked)
        {
            if (placementBlocked == blocked)
                return;
            placementBlocked = blocked;
            SetVerticesDirty();
        }

        public void SetTarget(bool value)
        {
            if (onTarget == value)
                return;
            onTarget = value;
            transition?.Kill();
            transition = DOTween.To(() => blend, progress =>
            {
                blend = progress;
                SetVerticesDirty();
            }, value ? 1f : 0f, TransitionDuration).SetEase(Ease.OutQuad).SetUpdate(true).SetRecyclable(false);
        }

        protected override void OnDisable()
        {
            SetRemovalProgress(0);
            SetPlacementBlocked(false);
            transition?.Kill();
            transition = null;
            onTarget = false;
            blend = 0;
            base.OnDisable();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Vector2 center = GetPixelAdjustedRect().center;
            Color32 tint = placementBlocked ? new Color(1, .45f, .34f, color.a) : color;
            float feather = .65f / (canvas != null ? canvas.scaleFactor : 1f);
            float radius = Mathf.Lerp(3.25f, TargetRadius, blend);
            float hole = (radius - StrokeWidth) * blend;
            DrawArc(mesh, center, tint, radius, hole, feather, 0f, 1f);
            if (removalProgress > 0)
                DrawArc(mesh, center, tint, RemovalRadius, RemovalRadius - StrokeWidth,
                    feather, .25f - removalProgress, removalProgress);
        }

        private static void DrawArc(VertexHelper mesh, Vector2 center, Color32 tint,
            float radius, float hole, float feather, float start, float sweep)
        {
            const int verticesPerPoint = 4;
            int first = mesh.currentVertCount;
            int segments = Mathf.CeilToInt(Segments * sweep);
            Color32 transparent = tint;
            transparent.a = 0;
            float innerFeather = Mathf.Min(hole, feather);
            for (int i = 0; i <= segments; i++)
            {
                float angle = 2f * Mathf.PI * (start + sweep * i / segments);
                Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
                mesh.AddVert(center + direction * (radius + feather), transparent, Vector2.zero);
                mesh.AddVert(center + direction * radius, tint, Vector2.zero);
                mesh.AddVert(center + direction * hole, tint, Vector2.zero);
                mesh.AddVert(center + direction * (hole - innerFeather), transparent, Vector2.zero);
            }

            for (int i = 0; i < segments; i++)
            {
                int edge = first + verticesPerPoint * i;
                for (int j = 0; j < verticesPerPoint - 1; j++)
                {
                    int from = edge + j;
                    int to = from + verticesPerPoint;
                    mesh.AddTriangle(from, from + 1, to);
                    mesh.AddTriangle(from + 1, to + 1, to);
                }
            }
        }
    }
}

