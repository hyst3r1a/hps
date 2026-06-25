using UnityEngine;

public sealed class TextureWalkabilityColliderBuilder : MonoBehaviour
{
    [Header("Texture Source")]
    [SerializeField] private Texture2D carveMap;

    [Tooltip("Pixels darker than this are considered walkable.")]
    [SerializeField, Range(0f, 1f)] private float walkableThreshold = 0.5f;

    [Header("World Mapping")]
    [SerializeField, Min(1)] private int gridWidth = 100;
    [SerializeField, Min(1)] private int gridHeight = 100;
    [SerializeField, Min(0.1f)] private float cellSize = 1f;

    [Header("Collision")]
    [SerializeField] private Transform colliderRoot;
    [SerializeField, Min(0.1f)] private float wallHeight = 4f;
    [SerializeField] private float wallCenterY = 1f;

    [Header("Debug")]
    [SerializeField] private bool invert;

    public bool[,] Walkable { get; private set; }

    [ContextMenu("Build Colliders From Texture")]
    public void Build()
    {
        if (!ValidateSettings())
            return;

        Walkable = BuildWalkableGridFromTexture();
        RebuildCollidersFromWalkable();

        Debug.Log($"Built colliders from texture. Grid: {gridWidth}x{gridHeight}", this);
    }

    private bool ValidateSettings()
    {
        if (carveMap == null)
        {
            Debug.LogError("No carve map texture assigned.", this);
            return false;
        }

        if (colliderRoot == null)
        {
            Debug.LogError("No collider root assigned.", this);
            return false;
        }

        if (!carveMap.isReadable)
        {
            Debug.LogError(
                $"Texture '{carveMap.name}' is not readable. Enable Read/Write in import settings.",
                this
            );
            return false;
        }

        return true;
    }

    private bool[,] BuildWalkableGridFromTexture()
    {
        bool[,] walkable = new bool[gridWidth, gridHeight];

        for (int z = 0; z < gridHeight; z++)
        {
            for (int x = 0; x < gridWidth; x++)
            {
                Color pixel = SampleTextureForCell(x, z);

                float luminance = pixel.grayscale;

                // Black/dark = carved path = walkable.
                bool isWalkable = luminance < walkableThreshold;

                if (invert)
                    isWalkable = !isWalkable;

                walkable[x, z] = isWalkable;
            }
        }

        return walkable;
    }

    private Color SampleTextureForCell(int x, int z)
    {
        float u = (x + 0.5f) / gridWidth;
        float v = (z + 0.5f) / gridHeight;

        int px = Mathf.Clamp(Mathf.FloorToInt(u * carveMap.width), 0, carveMap.width - 1);
        int py = Mathf.Clamp(Mathf.FloorToInt(v * carveMap.height), 0, carveMap.height - 1);

        return carveMap.GetPixel(px, py);
    }

    private void RebuildCollidersFromWalkable()
    {
        ClearColliders();

        bool[,] used = new bool[gridWidth, gridHeight];

        for (int z = 0; z < gridHeight; z++)
        {
            for (int x = 0; x < gridWidth; x++)
            {
                if (used[x, z])
                    continue;

                if (Walkable[x, z])
                    continue;

                RectInt rect = FindLargestBlockedRect(x, z, used);
                MarkUsed(rect, used);
                CreateCollider(rect);
            }
        }
    }

    private RectInt FindLargestBlockedRect(int startX, int startZ, bool[,] used)
    {
        int rectWidth = 0;

        while (startX + rectWidth < gridWidth &&
               !used[startX + rectWidth, startZ] &&
               !Walkable[startX + rectWidth, startZ])
        {
            rectWidth++;
        }

        int rectHeight = 1;
        bool canGrow = true;

        while (startZ + rectHeight < gridHeight && canGrow)
        {
            for (int x = startX; x < startX + rectWidth; x++)
            {
                if (used[x, startZ + rectHeight] || Walkable[x, startZ + rectHeight])
                {
                    canGrow = false;
                    break;
                }
            }

            if (canGrow)
                rectHeight++;
        }

        return new RectInt(startX, startZ, rectWidth, rectHeight);
    }

    private static void MarkUsed(RectInt rect, bool[,] used)
    {
        for (int z = rect.yMin; z < rect.yMax; z++)
        {
            for (int x = rect.xMin; x < rect.xMax; x++)
            {
                used[x, z] = true;
            }
        }
    }

    private void CreateCollider(RectInt rect)
    {
        GameObject go = new GameObject($"Blocker {rect.x},{rect.y} {rect.width}x{rect.height}");
        go.transform.SetParent(colliderRoot, false);

        BoxCollider box = go.AddComponent<BoxCollider>();

        Vector3 min = GridToWorldCorner(rect.xMin, rect.yMin);
        Vector3 max = GridToWorldCorner(rect.xMax, rect.yMax);

        Vector3 center = (min + max) * 0.5f;
        center.y = wallCenterY;

        go.transform.position = center;

        box.size = new Vector3(
            Mathf.Abs(max.x - min.x),
            wallHeight,
            Mathf.Abs(max.z - min.z)
        );
    }

    private void ClearColliders()
    {
        for (int i = colliderRoot.childCount - 1; i >= 0; i--)
        {
            GameObject child = colliderRoot.GetChild(i).gameObject;

            if (Application.isPlaying)
                Destroy(child);
            else
                DestroyImmediate(child);
        }
    }

    private Vector3 GridToWorldCorner(int x, int z)
    {
        float worldX = (x - gridWidth * 0.5f) * cellSize;
        float worldZ = (z - gridHeight * 0.5f) * cellSize;

        return transform.position + new Vector3(worldX, 0f, worldZ);
    }

    public bool IsWalkableWorld(Vector3 worldPosition)
    {
        if (Walkable == null)
            return false;

        Vector3 local = worldPosition - transform.position;

        float originX = -gridWidth * cellSize * 0.5f;
        float originZ = -gridHeight * cellSize * 0.5f;

        int x = Mathf.FloorToInt((local.x - originX) / cellSize);
        int z = Mathf.FloorToInt((local.z - originZ) / cellSize);

        if (x < 0 || x >= gridWidth || z < 0 || z >= gridHeight)
            return false;

        return Walkable[x, z];
    }
}