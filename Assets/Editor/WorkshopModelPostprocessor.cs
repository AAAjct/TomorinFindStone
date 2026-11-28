using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Tomorin.Editor
{
    internal sealed class WorkshopModelPostprocessor : AssetPostprocessor
    {
        private void OnPostprocessModel(GameObject root)
        {
            if (!assetPath.StartsWith("Assets/Models/WorkshopAvatars/", System.StringComparison.Ordinal))
                return;

            var meshes = new HashSet<Mesh>();
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (renderer.sharedMesh != null && meshes.Add(renderer.sharedMesh))
                    RemoveDuplicateFaces(renderer.sharedMesh, renderer.sharedMaterials);
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter.sharedMesh != null && filter.TryGetComponent<MeshRenderer>(out var renderer) &&
                    meshes.Add(filter.sharedMesh))
                    RemoveDuplicateFaces(filter.sharedMesh, renderer.sharedMaterials);
        }

        private static void RemoveDuplicateFaces(Mesh mesh, Material[] materials)
        {
            var positions = mesh.vertices;
            var weights = mesh.boneWeights;
            var vertexIds = new int[positions.Length];
            var vertices = new Dictionary<(Vector3Int, BoneWeight), int>();
            for (int i = 0; i < positions.Length; i++)
            {
                var vertex = (Vector3Int.RoundToInt(positions[i] * 100000), weights.Length == positions.Length ? weights[i] : default);
                if (!vertices.TryGetValue(vertex, out int id))
                {
                    id = vertices.Count;
                    vertices.Add(vertex, id);
                }
                vertexIds[i] = id;
            }

            var faces = new HashSet<(int, int, int)>();
            var kept = new List<int>();
            for (int part = 0; part < mesh.subMeshCount; part++)
            {
                if (mesh.GetTopology(part) != MeshTopology.Triangles)
                    continue;
                var material = part < materials.Length ? materials[part] : null;
                bool doubleSided = material != null && material.HasProperty("_Cull") &&
                    material.GetFloat("_Cull") == (float)CullMode.Off;
                faces.Clear();
                kept.Clear();
                int[] indices = mesh.GetTriangles(part);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = vertexIds[indices[i]], b = vertexIds[indices[i + 1]], c = vertexIds[indices[i + 2]];
                    if (a == b || b == c || c == a)
                    {
                        kept.Add(indices[i]);
                        kept.Add(indices[i + 1]);
                        kept.Add(indices[i + 2]);
                        continue;
                    }
                    if (b < a && b < c)
                        (a, b, c) = (b, c, a);
                    else if (c < a && c < b)
                        (a, b, c) = (c, a, b);
                    if (doubleSided && c < b)
                        (b, c) = (c, b);
                    if (!faces.Add((a, b, c)))
                        continue;
                    kept.Add(indices[i]);
                    kept.Add(indices[i + 1]);
                    kept.Add(indices[i + 2]);
                }
                if (kept.Count != indices.Length)
                    mesh.SetTriangles(kept, part, calculateBounds: false);
            }
        }
    }
}
