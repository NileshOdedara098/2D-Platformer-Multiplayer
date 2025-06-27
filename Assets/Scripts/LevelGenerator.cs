using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Tilemaps;

public class LevelGenerator : NetworkBehaviour
{

    #region Variables

    [Header("Main Tilemaps")]
    public Tilemap groundTilemap;
    public Tilemap backgroundTilemap;
    public Tilemap foregroundTilemap; // Buildings will go here
    public Tilemap decorativeTilemap; // Plants and trees go here

    [Header("Ground Tiles")]
    public TileBase TileGround;
    public TileBase TileGroundTop;
    public int groundDepth = 3;

    [Header("Platform Tiles")]
    public TileBase TileFloatingLeftEdge;
    public TileBase TileFloatingRightEdge;
    public TileBase TileFloatingTileMiddle;

    [Header("Start Area")]
    public int startAreaWidth = 5;

    [Header("Generation Settings")]
    public int minSeconds = 60;
    public int maxSeconds = 120;
    public float playerSpeed = 3f;

    [Header("Player Physics")]
    public float jumpTakeOffSpeed = 7f; // Set this to match PlayerController's value

    [Header("Platform Rules")]
    public int platformMinHeight = 2;
    public int platformMaxHeight = 5;

    [Header("Decoration Settings")]
    public float cloudFrequency = 0.2f;
    public float plantFrequency = 0.3f;
    public float mountainFrequency = 0.8f;

    [Header("Decoration Tiles")]
    public TileBase cloudTile;
    public TileBase plantTile;

    [Header("References")]
    public Transform spawnPoint;
    public Transform endGoal;
    public Transform endGoalPrefab;

    public List<Vector3Int> groundTiles = new();
    public int levelLength;
    private int currentY = 0;

    // ADD THESE NEW VARIABLES
    [Header("Difficulty Settings")]
    public AnimationCurve difficultyCurve;
    public int difficultyCheckpoints = 5;
    private float[] difficultyStops;

    // ADD NETWORK VARIABLES
    public NetworkVariable<int> levelSeed = new NetworkVariable<int>();
    public bool levelGenerated = false;

    #endregion

    #region Unity Default Methods    

    private void OnDisable()
    {
        ClearAllTilemaps();
    }

    private void OnDestroy()
    {
        ClearAllTilemaps();
    }

    #endregion

    #region Management Methods

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            // Generate random seed and synchronize
            int seed = Random.Range(0, int.MaxValue);
            levelSeed.Value = seed;
            GenerateLevel(seed);
        }
        else
        {
            // Client waits for seed then generates
            levelSeed.OnValueChanged += (_, newSeed) => GenerateLevel(newSeed);
            if (levelSeed.Value != 0) GenerateLevel(levelSeed.Value);
        }
    }


    // DIFFICULTY INITIALIZATION
    void InitializeDifficulty()
    {
        difficultyStops = new float[difficultyCheckpoints];
        for (int i = 0; i < difficultyCheckpoints; i++)
        {
            difficultyStops[i] = difficultyCurve.Evaluate(i / (float)(difficultyCheckpoints - 1));
        }
    }

    public void GenerateLevel(int seed)
    {
        if (levelGenerated) return;
        levelGenerated = true;

        // Initialize RNG with seed
        Random.InitState(seed);

        InitializeDifficulty(); // Initialize difficulty curve

        ClearAllTilemaps();
        groundTiles.Clear();

        levelLength = Mathf.RoundToInt(Random.Range(minSeconds, maxSeconds) * playerSpeed);
        int currentX = 0;

        // Add starting platform
        for (int i = 0; i < startAreaWidth; i++)
        {
            PlaceGround(currentX++, currentY);
        }

        while (currentX < levelLength)
        {
            float progress = Mathf.Clamp01(currentX / (float)levelLength);
            int difficultyLevel = GetDifficultyLevel(progress);

            int segmentType = ChooseSegmentType(difficultyLevel);

            switch (segmentType)
            {
                case 0: GenerateSafePath(ref currentX); break;
                case 1: GenerateGap(ref currentX, difficultyLevel); break;
                case 2: GenerateFloatingPlatform(ref currentX, difficultyLevel); break;
                case 3: GenerateElevatedSection(ref currentX, difficultyLevel); break;
            }
        }

        GenerateClouds();
        PlaceSpawnEndGoal(currentX);
    }

    // Add this method to get difficulty level
    private int GetDifficultyLevel(float progress)
    {
        if (progress < 0.33f)
            return 0; // Easy
        else if (progress < 0.66f)
            return 1; // Medium
        else
            return 2; // Hard
    }

    // Add this safe path generator
    void GenerateSafePath(ref int currentX)
    {
        int width = Random.Range(3, 8);
        for (int i = 0; i < width; i++)
        {
            PlaceGround(currentX++, currentY);
        }
    }

    // DIFFICULTY-BASED SEGMENT SELECTION
    int ChooseSegmentType(int difficultyLevel)
    {
        float[][] weights = {
        /* Easy:    */ new float[] {40, 10, 05, 20, 20, 05},
        /* Medium:  */ new float[] {20, 20, 15, 15, 10, 20},
        /* Hard:    */ new float[] {10, 25, 20, 10, 05, 30}
    };

        float total = 0;
        foreach (float w in weights[difficultyLevel]) total += w;

        float r = Random.Range(0, total);
        float current = 0;

        for (int i = 0; i < weights[difficultyLevel].Length; i++)
        {
            current += weights[difficultyLevel][i];
            if (r <= current) return i;
        }
        return 0;
    }

    // PHYSICS-BASED GAP GENERATION
    void GenerateGap(ref int currentX, int difficulty)
    {
        // Calculate max jump distance based on player physics
        float playerSpeed = this.playerSpeed;
        float jumpPower = jumpTakeOffSpeed;
        float gravity = Mathf.Abs(Physics2D.gravity.y);

        // Basic physics: d = v_x * t, t = 2*v_y/g
        float maxJumpDistance = playerSpeed * (2 * jumpPower / gravity);

        // Apply difficulty scaling
        float maxGap = Mathf.Min(maxJumpDistance * 0.9f, 4); // 90% of max capability
        float minGap = Mathf.Min(maxJumpDistance * 0.5f, 2);

        // Convert to int and clamp
        int gapWidth = Mathf.RoundToInt(Random.Range(minGap, maxGap));
        gapWidth = Mathf.Clamp(gapWidth, 1, difficulty == 2 ? 4 : 3);

        currentX += gapWidth;
    }

    void GenerateFloatingPlatform(ref int currentX, int difficulty)
    {
        // Use difficulty to adjust platform parameters
        int platformWidth = Random.Range(2, 5) + difficulty;
        int platformHeight = Random.Range(platformMinHeight, platformMaxHeight) + difficulty;
        platformWidth = Mathf.Clamp(platformWidth, 2, 6);
        platformHeight = Mathf.Clamp(platformHeight, platformMinHeight, platformMaxHeight);
        int platformY = currentY + platformHeight;

        PlaceGround(currentX, currentY); // entry support

        for (int i = 0; i < platformWidth; i++)
        {
            if (i == 0)
                groundTilemap.SetTile(new Vector3Int(currentX, platformY, 0), TileFloatingLeftEdge);
            else if (i == platformWidth - 1)
                groundTilemap.SetTile(new Vector3Int(currentX, platformY, 0), TileFloatingRightEdge);
            else
                groundTilemap.SetTile(new Vector3Int(currentX, platformY, 0), TileFloatingTileMiddle);

            currentX++;
        }

        PlaceGround(currentX, currentY); // exit support
        PlacePlatformDecorations(currentX - platformWidth, platformY, platformWidth);
    }

    void GenerateElevatedSection(ref int currentX, int difficulty)
    {
        // Use difficulty to adjust section parameters
        int height = Random.Range(1, 3) + difficulty;
        int width = Random.Range(3, 8) + difficulty;
        height = Mathf.Clamp(height, 1, 4);
        width = Mathf.Clamp(width, 3, 10);
        currentY += height;

        for (int i = 0; i < width; i++)
        {
            PlaceGround(currentX++, currentY);
        }

        currentY -= height;
    }

    void PlaceDecorations(int x, int y)
    {
        if (Random.value < plantFrequency)
        {
            TryPlacePlant(x, y);
        }
    }

    void TryPlacePlant(int x, int y)
    {
        Vector3Int plantPos = new Vector3Int(x, y + 1, 0);
        if (IsValidDecorationPosition(plantPos, 1, decorativeTilemap))
        {
            decorativeTilemap.SetTile(plantPos, plantTile);
            DebugDrawDecorationPlacement(plantPos, 1, Color.green);
        }
    }

    bool IsValidDecorationPosition(Vector3Int basePos, int height, Tilemap targetTilemap)
    {
        // For buildings, we check if the base is on ground
        bool isBuilding = targetTilemap == foregroundTilemap;
        int groundCheckY = isBuilding ? basePos.y : basePos.y - 1;

        // Check ground below
        if (!groundTilemap.HasTile(new Vector3Int(basePos.x, groundCheckY, 0)))
            return false;

        // Check space for the decoration
        for (int yOffset = isBuilding ? 0 : 1; yOffset < (isBuilding ? height : height + 1); yOffset++)
        {
            Vector3Int checkPos = new Vector3Int(basePos.x, basePos.y + yOffset, 0);
            if (groundTilemap.HasTile(checkPos) ||
                decorativeTilemap.HasTile(checkPos) ||
                (targetTilemap != foregroundTilemap && foregroundTilemap.HasTile(checkPos)))
                return false;
        }

        return true;
    }

    void DebugDrawDecorationPlacement(Vector3Int basePos, int height, Color color)
    {
#if UNITY_EDITOR
        Vector3 worldBase = groundTilemap.CellToWorld(basePos);
        Vector3 worldTop = groundTilemap.CellToWorld(new Vector3Int(basePos.x, basePos.y + height, 0));
        Debug.DrawLine(worldBase, worldTop, color, 5f);
#endif
    }

    void PlacePlatformDecorations(int startX, int platformY, int platformWidth)
    {
        for (int i = 1; i < platformWidth - 1; i++)
        {
            if (Random.value < plantFrequency * 0.5f)
            {
                TryPlacePlant(startX + i, platformY);
            }
        }
    }

    void PlaceGround(int x, int y)
    {
        Vector3Int topPos = new Vector3Int(x, y, 0);
        groundTilemap.SetTile(topPos, TileGroundTop);
        groundTiles.Add(topPos);

        for (int i = 1; i <= groundDepth; i++)
        {
            Vector3Int below = new Vector3Int(x, y - i, 0);
            groundTilemap.SetTile(below, TileGround);
        }

        PlaceDecorations(x, y);
    }

    void GenerateClouds()
    {
        for (int x = 0; x < levelLength + 20; x += 2)
        {
            for (int y = currentY + 5; y < currentY + 15; y += 3)
            {
                if (Random.value < cloudFrequency)
                {
                    Vector3Int pos = new Vector3Int(x + Random.Range(0, 3), y + Random.Range(0, 2), 0);
                    if (!groundTilemap.HasTile(pos))
                    {
                        backgroundTilemap.SetTile(pos, cloudTile);
                    }
                }
            }
        }
    }

    void PlaceSpawnEndGoal(int startX)
    {
        if (spawnPoint)
        {
            int spawnX = startAreaWidth / 2;
            Vector3 spawnWorld = groundTilemap.CellToWorld(new Vector3Int(spawnX, currentY, 0)) + Vector3.up;
            spawnPoint.position = spawnWorld;
        }

        if (endGoalPrefab && groundTiles.Count > 0)
        {
            // Add starting platform
            for (int i = 0; i < startAreaWidth; i++)
            {
                PlaceGround(startX++, currentY);
            }

            Vector3 goalWorld = groundTilemap.CellToWorld(groundTiles[groundTiles.Count - 3]) + Vector3.up;
            // Spawn networked goal
            endGoal = Instantiate(endGoalPrefab, goalWorld, Quaternion.identity);
            endGoal.GetComponent<NetworkObject>().Spawn();

        }
    }

    public void ClearAllTilemaps()
    {
        if (groundTilemap != null) groundTilemap.ClearAllTiles();
        if (backgroundTilemap != null) backgroundTilemap.ClearAllTiles();
        if (foregroundTilemap != null) foregroundTilemap.ClearAllTiles();
        if (decorativeTilemap != null) decorativeTilemap.ClearAllTiles();
        groundTiles.Clear();
        levelLength = 0;

        if (endGoal != null)
        {
            if (Application.isEditor && Application.isPlaying == false)
            {
                DestroyImmediate(endGoal.gameObject);
            }
            else
            {
                Destroy(endGoal.gameObject);
            }
        }
    }

    #endregion

}