using System.Collections.Generic;
using Platformer.Movement;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Tilemaps;

public class LevelGenerator : NetworkBehaviour
{
    #region Variables

    [Header("Main Tilemaps")]
    public Tilemap groundTilemap;
    public Tilemap backgroundTilemap;
    public Tilemap foregroundTilemap;
    public Tilemap decorativeTilemap;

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
    public int minSafeLanding = 2; // Minimum safe tiles after obstacles
    private System.Random sysRandom; // Add this line

    [Header("Player Physics")]
    [Tooltip("Shared MovementConfig asset driving exact reachability queries for gaps and platforms.")]
    public MovementConfig movementConfig;
    public float jumpTakeOffSpeed = 7f;

    [Header("Platform Rules")]
    public int platformMinHeight = 2;
    public int platformMaxHeight = 4; // Reduced max height for better playability

    [Header("Decoration Settings")]
    public float cloudFrequency = 0.2f;
    public float plantFrequency = 0.3f;
    public float mountainFrequency = 0.8f;

    [Header("Decoration Tiles")]
    public TileBase cloudTile;
    public TileBase plantTile;

    [Header("References")]
    public Transform endGoal;
    public Transform endGoalPrefab;

    public List<Vector3Int> groundTiles = new();
    public int levelLength;
    private int currentY = 0;

    [Header("Difficulty Settings")]
    public AnimationCurve difficultyCurve;
    public int difficultyCheckpoints = 5;
    private float[] difficultyStops;

    // Network variables
    public NetworkVariable<int> levelSeed = new NetworkVariable<int>();
    public bool levelGenerated = false;

    #endregion

    #region Unity Default Methods    

    private void OnDisable()
    {
        ClearAllTilemaps();
    }

    public override void OnDestroy()
    {
        ClearAllTilemaps();
        base.OnDestroy();
    }

    #endregion

    #region Network Methods

    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            // Use sysRandom for seed generation instead of Unity's Random
            sysRandom = new System.Random((int)System.DateTime.Now.Ticks);
            int seed = sysRandom.Next();
            levelSeed.Value = seed;
            GenerateLevel(seed);
        }
        else
        {
            levelSeed.OnValueChanged += OnSeedChanged;
            if (levelSeed.Value != 0) GenerateLevel(levelSeed.Value);
        }
    }

    private void OnSeedChanged(int _, int newSeed)
    {
        GenerateLevel(newSeed);
    }

    #endregion

    #region Level Generation Methods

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

        sysRandom = new System.Random(seed); // Initialize seeded random generator
        InitializeDifficulty();
        ClearAllTilemaps();
        groundTiles.Clear();

        // Use sysRandom for all calculations
        float effectiveSpeed = movementConfig != null ? movementConfig.maxMoveSpeed : playerSpeed;
        levelLength = Mathf.RoundToInt(Mathf.Lerp(minSeconds, maxSeconds, (float)sysRandom.NextDouble()) * effectiveSpeed);
        int currentX = 0;
        currentY = 0;

        // Create death barrier at bottom
        CreateDeathBarrier();

        // Create starting platform
        GenerateSafeArea(ref currentX, startAreaWidth, true);

        // Main generation loop
        int lastSegmentType = -1;
        int segmentRepeatCount = 0;
        bool needSafePath = false;

        while (currentX < levelLength)
        {
            float progress = Mathf.Clamp01(currentX / (float)levelLength);
            int difficultyLevel = GetDifficultyLevel(progress);

            int segmentType;
            do
            {
                segmentType = ChooseSegmentType(difficultyLevel);
            } while (segmentType == lastSegmentType && segmentRepeatCount > 1);

            // Reset or increment repeat counter
            if (segmentType == lastSegmentType)
            {
                segmentRepeatCount++;
            }
            else
            {
                segmentRepeatCount = 0;
            }

            // Ensure safe landing after obstacles
            if (needSafePath && segmentType != 0)
            {
                segmentType = 0;
                needSafePath = false;
            }

            switch (segmentType)
            {
                case 0: // Safe path
                    GenerateSafePath(ref currentX, difficultyLevel);
                    needSafePath = false;
                    break;

                case 1: // Gap
                    if (CanPlaceGap(currentX))
                    {
                        GenerateGap(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    break;

                case 2: // Floating platform
                    if (CanPlacePlatform(currentX))
                    {
                        GenerateFloatingPlatform(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    break;

                case 3: // Elevated section
                    if (CanPlaceElevation(currentX))
                    {
                        GenerateElevatedSection(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    break;
            }

            lastSegmentType = segmentType;

            // Ensure we always have safe landing areas
            if (needSafePath && currentX < levelLength)
            {
                GenerateSafeLanding(ref currentX);
                needSafePath = false;
            }
        }

        GenerateSafeArea(ref currentX, startAreaWidth, false);
        GenerateClouds();
        if (IsServer) SpawnEndGoal();
    }

    void CreateDeathBarrier()
    {
        for (int x = -10; x < levelLength + 20; x++)
        {
            for (int y = -20; y < -10; y++)
            {
                groundTilemap.SetTile(new Vector3Int(x, y, 0), TileGround);
            }
        }
    }

    void GenerateSafeArea(ref int currentX, int width, bool isStart)
    {
        int safeY = isStart ? currentY : 0; // Reset to ground level at end

        for (int i = 0; i < width; i++)
        {
            PlaceGround(currentX, safeY);
            currentX++;
        }

        // Add extra safety at start
        if (isStart)
        {
            for (int i = 0; i < 3; i++)
            {
                PlaceGround(currentX, safeY);
                currentX++;
            }
        }
    }

    void GenerateSafeLanding(ref int currentX)
    {
        int safeWidth = RandomRange(minSafeLanding, minSafeLanding + 3);
        for (int i = 0; i < safeWidth && currentX < levelLength; i++)
        {
            PlaceGround(currentX, currentY);
            currentX++;
        }
    }

    bool CanPlaceGap(int currentX)
    {
        // Don't place gaps near level end
        return (levelLength - currentX) > 10;
    }

    bool CanPlacePlatform(int currentX)
    {
        // Need space for platform + safe landing
        return (levelLength - currentX) > 8;
    }

    bool CanPlaceElevation(int currentX)
    {
        // Need space for elevation + safe landing
        return (levelLength - currentX) > 12;
    }

    void GenerateSafePath(ref int currentX, int difficultyLevel)
    {
        int width = RandomRange(3, 6 + difficultyLevel);
        for (int i = 0; i < width && currentX < levelLength; i++)
        {
            PlaceGround(currentX, currentY);
            currentX++;
        }
    }

    void GenerateGap(ref int currentX, int difficulty)
    {
        Vector2 cellSize = GetCellSize();
        float maxJumpDistanceWorld;

        if (movementConfig != null)
        {
            maxJumpDistanceWorld = movementConfig.GetMaxHorizontalJumpDistance(Time.fixedDeltaTime, includeCoyoteTime: false);
        }
        else
        {
            float gravity = Mathf.Abs(Physics2D.gravity.y);
            maxJumpDistanceWorld = playerSpeed * (2f * jumpTakeOffSpeed / gravity);
        }

        float maxJumpDistanceTiles = maxJumpDistanceWorld / cellSize.x;
        float maxGap = Mathf.Min(maxJumpDistanceTiles * 0.8f, difficulty == 2 ? 4f : 3f);
        float minGap = Mathf.Min(maxJumpDistanceTiles * 0.35f, 2f);

        int maxGapInt = Mathf.Max(1, Mathf.FloorToInt(maxGap));
        int minGapInt = Mathf.Clamp(Mathf.FloorToInt(minGap), 1, maxGapInt);

        int gapWidth = RandomRange(minGapInt, maxGapInt + 1);
        gapWidth = Mathf.Clamp(gapWidth, 1, difficulty == 2 ? 4 : 3);

        // Ensure we don't go past level end
        if (currentX + gapWidth >= levelLength)
        {
            gapWidth = levelLength - currentX - 1;
        }

        if (gapWidth > 0)
        {
            currentX += gapWidth;
        }
    }

    void GenerateFloatingPlatform(ref int currentX, int difficulty)
    {
        Vector2 cellSize = GetCellSize();
        int maxReachableTiles = platformMaxHeight;

        if (movementConfig != null)
        {
            float maxJumpHeightWorld = movementConfig.GetMaxJumpHeight(Time.fixedDeltaTime);
            // Reserve 15% safety margin so players never have to pixel-perfect jump onto platforms.
            maxReachableTiles = Mathf.Max(platformMinHeight, Mathf.FloorToInt((maxJumpHeightWorld * 0.85f) / cellSize.y));
        }

        int effectiveMaxHeight = Mathf.Min(platformMaxHeight, maxReachableTiles);
        int platformWidth = Mathf.Clamp(RandomRange(2, 4) + difficulty, 2, 5);
        int platformHeight = Mathf.Clamp(RandomRange(platformMinHeight, effectiveMaxHeight + 1), platformMinHeight, effectiveMaxHeight);
        int platformY = currentY + platformHeight;

        // Entry support
        PlaceGround(currentX, currentY);
        currentX++;

        // Platform
        for (int i = 0; i < platformWidth && currentX < levelLength; i++)
        {
            Vector3Int tilePos = new Vector3Int(currentX, platformY, 0);

            if (i == 0)
                groundTilemap.SetTile(tilePos, TileFloatingLeftEdge);
            else if (i == platformWidth - 1)
                groundTilemap.SetTile(tilePos, TileFloatingRightEdge);
            else
                groundTilemap.SetTile(tilePos, TileFloatingTileMiddle);

            currentX++;
        }

        // Exit support
        if (currentX < levelLength)
        {
            PlaceGround(currentX, currentY);
            currentX++;
        }

        PlacePlatformDecorations(currentX - platformWidth, platformY, platformWidth);
    }

    private Vector2 GetCellSize()
    {
        if (groundTilemap != null && groundTilemap.layoutGrid != null)
        {
            Vector3 cs = groundTilemap.layoutGrid.cellSize;
            return new Vector2(Mathf.Max(0.01f, Mathf.Abs(cs.x)), Mathf.Max(0.01f, Mathf.Abs(cs.y)));
        }
        return Vector2.one;
    }

    void GenerateElevatedSection(ref int currentX, int difficulty)
    {
        int height = Mathf.Clamp(RandomRange(1, 2) + difficulty, 1, 3);
        int width = Mathf.Clamp(RandomRange(3, 6) + difficulty, 3, 8);

        // Entrance ramp
        for (int step = 1; step <= height; step++)
        {
            if (currentX >= levelLength) return;
            PlaceGround(currentX, currentY + step);
            currentX++;
        }

        // Elevated platform
        for (int i = 0; i < width && currentX < levelLength; i++)
        {
            PlaceGround(currentX, currentY + height);
            currentX++;
        }

        // Exit ramp
        for (int step = height - 1; step >= 0; step--)
        {
            if (currentX >= levelLength) return;
            PlaceGround(currentX, currentY + step);
            currentX++;
        }
    }


    private int GetDifficultyLevel(float progress)
    {
        if (progress < 0.33f)
            return 0;
        else if (progress < 0.66f)
            return 1;
        else
            return 2;
    }

    int ChooseSegmentType(int difficultyLevel)
    {
        float[][] weights = {
            /* Easy:    */ new float[] {40, 10, 05, 20, 20, 05},
            /* Medium:  */ new float[] {20, 20, 15, 15, 10, 20},
            /* Hard:    */ new float[] {10, 25, 20, 10, 05, 30}
        };

        float total = 0;
        foreach (float w in weights[difficultyLevel]) total += w;

        float r = RandomRange(0, total);
        float current = 0;

        for (int i = 0; i < weights[difficultyLevel].Length; i++)
        {
            current += weights[difficultyLevel][i];
            if (r <= current) return i;
        }
        return 0;
    }

    void PlaceDecorations(int x, int y)
    {
        // Use sysRandom-based method here
        if (RandomValue() < plantFrequency)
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
        bool isBuilding = targetTilemap == foregroundTilemap;
        int groundCheckY = isBuilding ? basePos.y : basePos.y - 1;

        if (!groundTilemap.HasTile(new Vector3Int(basePos.x, groundCheckY, 0)))
            return false;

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
            // Use sysRandom-based method here
            if (RandomValue() < plantFrequency * 0.5f)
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
                // Use sysRandom-based methods here
                if (RandomValue() < cloudFrequency)
                {
                    Vector3Int pos = new Vector3Int(x + RandomRange(0, 3), y + RandomRange(0, 2), 0);
                    if (!groundTilemap.HasTile(pos))
                    {
                        backgroundTilemap.SetTile(pos, cloudTile);
                    }
                }
            }
        }
    }

    void SpawnEndGoal()
    {
        if (endGoalPrefab && groundTiles.Count > 2)
        {
            Vector3 goalWorld = groundTilemap.CellToWorld(
                groundTiles[groundTiles.Count - 3]) + Vector3.up;

            endGoal = Instantiate(endGoalPrefab, goalWorld, Quaternion.identity);
            endGoal.GetComponent<NetworkObject>().Spawn();
        }
    }

    float RandomValue() => (float)sysRandom.NextDouble();

    int RandomRange(int min, int max) => sysRandom.Next(min, max);

    float RandomRange(float min, float max) => (float)(min + (max - min) * sysRandom.NextDouble());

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
            if (IsServer)
            {
                NetworkObject netObj = endGoal.GetComponent<NetworkObject>();
                if (netObj != null && netObj.IsSpawned)
                    netObj.Despawn();
                Destroy(endGoal.gameObject);
            }
            endGoal = null;
        }
    }

    #endregion
}