using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

[ExecuteAlways]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class PrototypeColumnMapMesh : MonoBehaviour
{
    [Header("Grid")]
    [SerializeField, Min(1)] private int width = 100;
    [SerializeField, Min(1)] private int height = 100;
    [SerializeField, Min(0.1f)] private float cellSize = 1f;
    [SerializeField, Min(0.01f)] private float baseDepth = 0.5f;

    [Header("Visual")]
    [SerializeField, Range(0f, 0.45f)] private float gap = 0.04f;

    [Header("Editor")]
    [SerializeField] private bool regenerateOnValidate;

    private Mesh generatedMesh;

    private void Awake()
    {
        Generate();
    }

    private void OnValidate()
    {
        if (!regenerateOnValidate)
            return;

        Generate();
    }

    [ContextMenu("Generate Column Map")]
    public void Generate()
    {
        MeshFilter filter = GetComponent<MeshFilter>();

        if (generatedMesh != null)
        {
            if (Application.isPlaying)
                Destroy(generatedMesh);
            else
                DestroyImmediate(generatedMesh);
        }

        generatedMesh = BuildMesh();
        generatedMesh.name = $"Generated Column Map {width}x{height}";

        filter.sharedMesh = generatedMesh;

        Debug.Log(
            $"Generated column map: {width}x{height}, " +
            $"cells={width * height}, " +
            $"vertices={generatedMesh.vertexCount}, " +
            $"triangles={generatedMesh.triangles.Length / 3}, " +
            $"bounds={generatedMesh.bounds}",
            this
        );
    }

    private Mesh BuildMesh()
    {
        int cellCount = width * height;

        var vertices = new List<Vector3>(cellCount * 24);
        var normals = new List<Vector3>(cellCount * 24);
        var uv0 = new List<Vector2>(cellCount * 24);
        var uv1 = new List<Vector2>(cellCount * 24);
        var triangles = new List<int>(cellCount * 36);

        float totalWidth = width * cellSize;
        float totalHeight = height * cellSize;

        float halfWidth = totalWidth * 0.5f;
        float halfHeight = totalHeight * 0.5f;

        float inset = cellSize * gap;

        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                float x0 = x * cellSize - halfWidth + inset;
                float x1 = (x + 1) * cellSize - halfWidth - inset;

                float z0 = z * cellSize - halfHeight + inset;
                float z1 = (z + 1) * cellSize - halfHeight - inset;

                Vector2 cellUv = new(
                    (x + 0.5f) / width,
                    (z + 0.5f) / height
                );

                AddColumn(
                    vertices,
                    normals,
                    uv0,
                    uv1,
                    triangles,
                    x0,
                    x1,
                    z0,
                    z1,
                    -baseDepth,
                    0f,
                    cellUv
                );
            }
        }

        Mesh mesh = new();

        if (vertices.Count > 65535)
            mesh.indexFormat = IndexFormat.UInt32;

        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uv0);
        mesh.SetUVs(1, uv1);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();

        return mesh;
    }

    private static void AddColumn(
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Vector2> uv0,
        List<Vector2> uv1,
        List<int> triangles,
        float x0,
        float x1,
        float z0,
        float z1,
        float bottomY,
        float topY,
        Vector2 cellUv)
    {
        Vector3 p000 = new(x0, bottomY, z0);
        Vector3 p001 = new(x0, bottomY, z1);
        Vector3 p100 = new(x1, bottomY, z0);
        Vector3 p101 = new(x1, bottomY, z1);

        Vector3 p010 = new(x0, topY, z0);
        Vector3 p011 = new(x0, topY, z1);
        Vector3 p110 = new(x1, topY, z0);
        Vector3 p111 = new(x1, topY, z1);

        AddFace(vertices, normals, uv0, uv1, triangles, p010, p011, p111, p110, Vector3.up, cellUv);
        AddFace(vertices, normals, uv0, uv1, triangles, p001, p000, p100, p101, Vector3.down, cellUv);

        AddFace(vertices, normals, uv0, uv1, triangles, p000, p001, p011, p010, Vector3.left, cellUv);
        AddFace(vertices, normals, uv0, uv1, triangles, p101, p100, p110, p111, Vector3.right, cellUv);
        AddFace(vertices, normals, uv0, uv1, triangles, p001, p101, p111, p011, Vector3.forward, cellUv);
        AddFace(vertices, normals, uv0, uv1, triangles, p100, p000, p010, p110, Vector3.back, cellUv);
    }

    private static void AddFace(
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Vector2> uv0,
        List<Vector2> uv1,
        List<int> triangles,
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 d,
        Vector3 normal,
        Vector2 cellUv)
    {
        int start = vertices.Count;

        AddVertex(vertices, normals, uv0, uv1, a, normal, new Vector2(0f, 0f), cellUv);
        AddVertex(vertices, normals, uv0, uv1, b, normal, new Vector2(0f, 1f), cellUv);
        AddVertex(vertices, normals, uv0, uv1, c, normal, new Vector2(1f, 1f), cellUv);
        AddVertex(vertices, normals, uv0, uv1, d, normal, new Vector2(1f, 0f), cellUv);

        triangles.Add(start);
        triangles.Add(start + 1);
        triangles.Add(start + 2);

        triangles.Add(start);
        triangles.Add(start + 2);
        triangles.Add(start + 3);
    }

    private static void AddVertex(
        List<Vector3> vertices,
        List<Vector3> normals,
        List<Vector2> uv0,
        List<Vector2> uv1,
        Vector3 position,
        Vector3 normal,
        Vector2 faceUv,
        Vector2 cellUv)
    {
        vertices.Add(position);
        normals.Add(normal);
        uv0.Add(faceUv);
        uv1.Add(cellUv);
    }
}