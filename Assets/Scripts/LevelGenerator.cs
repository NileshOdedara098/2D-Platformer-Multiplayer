using System.Collections.Generic;
using Platformer.Generation;
using Platformer.Mechanics;
using Platformer.Movement;
using Platformer.Networking;
using Platformer.View;
using Unity.Cinemachine;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Tilemaps;

public class LevelGenerator : NetworkBehaviour
{
    #region Variables

    [Header("Visual Style Profile (4-Pass Pipeline)")]
    [Tooltip("Data-driven biome/style profile extracted from SampleScene.unity. Leave empty for legacy fallback.")]
    public LevelVisualStyleProfile styleProfile;

    [Tooltip("Optional FarBackground Tilemap (sortingOrder -2, clouds & distant mountains).")]
    public Tilemap farBackgroundTilemap;

    [Tooltip("Optional container Transform for instantiated prefab props (organized per render layer).")]
    public Transform generatedPropsRoot;

    [Tooltip("Seed used when previewing generation in the Unity Editor Inspector.")]
    public int editorPreviewSeed = 1337;

    [Header("Main Tilemaps")]
    public Tilemap groundTilemap;
    public Tilemap backgroundTilemap;
    public Tilemap foregroundTilemap;
    public Tilemap decorativeTilemap;

    [Header("Ground Tiles (Fallback when Style Profile omits overrides)")]
    public TileBase TileGround;
    public TileBase TileGroundTop;
    public int groundDepth = 3;

    [Header("Platform Tiles (Fallback when Style Profile omits overrides)")]
    public TileBase TileFloatingLeftEdge;
    public TileBase TileFloatingRightEdge;
    public TileBase TileFloatingTileMiddle;

    [Header("Start Area")]
    public int startAreaWidth = 5;

    [Header("Generation Settings")]
    public int minSeconds = 60;
    public int maxSeconds = 120;
    public float playerSpeed = 3f;
    public int minSafeLanding = 2;
    private System.Random sysRandom;

    [Header("Player Physics")]
    [Tooltip("Shared MovementConfig asset driving exact reachability queries for gaps and platforms.")]
    public MovementConfig movementConfig;
    public float jumpTakeOffSpeed = 7f;

    [Header("Platform Rules")]
    public int platformMinHeight = 2;
    public int platformMaxHeight = 4;

    [Header("Decoration Settings (Legacy Fallback)")]
    public float cloudFrequency = 0.2f;
    public float plantFrequency = 0.3f;
    public float mountainFrequency = 0.8f;

    [Header("Decoration Tiles (Legacy Fallback)")]
    public TileBase cloudTile;
    public TileBase plantTile;

    [Header("References")]
    public Transform endGoal;
    public Transform endGoalPrefab;

    public List<Vector3Int> groundTiles = new();
    public int levelLength;
    private int currentY = 0;

    [Header("Room-Local Bounds")]
    [Tooltip("Y threshold relative to this room's origin below which a player respawns.")]
    public float deathPlaneLocalY = -10f;
    [Tooltip("Optional DeathZone child collider resized to match the generated level width.")]
    public BoxCollider2D roomDeathZoneCollider;

    [Header("Difficulty Settings")]
    public AnimationCurve difficultyCurve;
    public int difficultyCheckpoints = 5;
    private float[] difficultyStops;

    private RoomEntity roomEntity;

    // Network variables
    public NetworkVariable<int> levelSeed = new NetworkVariable<int>();
    public readonly NetworkList<int> collectedTokenIndices = new NetworkList<int>();
    public readonly NetworkVariable<int> totalEnemiesDefeated = new NetworkVariable<int>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    public bool levelGenerated = false;

    // Runtime state for the 6-pass pipeline
    private readonly LevelTerrainMap terrainMap = new();
    private readonly List<PropAnchorCandidate> candidateBuffer = new();
    private readonly Dictionary<LevelRenderLayer, Transform> layerPropContainers = new();
    private readonly HashSet<string> warnedColliderRules = new();
    private readonly List<TokenInstance> spawnedTokens = new();
    private readonly List<EnemyController> spawnedEnemies = new();
    private readonly List<Vector2Int> plannedEnemySpans = new();
    private const string StartBoundaryWallName = "StartBoundaryWallCollider";
    private BoxCollider2D startBoundaryWallCollider;
    private ReachabilityReport lastVerificationReport;
    private int totalPropsPlaced;
    private int totalParallaxPlaced;
    private int totalTokensPlaced;
    private int totalEnemiesPlaced;
    private int staticEnemyCount;
    private int patrollingEnemyCount;
    private int lastSeedUsed;

    public int LastSeedUsed => lastSeedUsed;
    public int TotalPropsPlaced => totalPropsPlaced;
    public int TotalParallaxPlaced => totalParallaxPlaced;
    public int TotalTokensPlaced => totalTokensPlaced;
    public int TotalEnemiesPlaced => totalEnemiesPlaced;
    public int StaticEnemyCount => staticEnemyCount;
    public int PatrollingEnemyCount => patrollingEnemyCount;
    public ReachabilityReport LastVerificationReport => lastVerificationReport;
    public bool LastReachabilityPassed => lastVerificationReport == null || lastVerificationReport.passed;
    public int FloatingPlatformCount => terrainMap.floatingPlatforms.Count;
    public int GapCount => terrainMap.gaps.Count;
    public int FlatSpanCount => terrainMap.surfaceSpans.Count;

    #endregion

    #region Unity Default Methods

    private void Awake()
    {
        roomEntity = GetComponent<RoomEntity>();
        if (roomDeathZoneCollider == null)
        {
            Transform dz = transform.Find("Grid/DeathZone");
            if (dz == null)
            {
                DeathZone dzComp = GetComponentInChildren<DeathZone>(includeInactive: true);
                if (dzComp != null) dz = dzComp.transform;
            }
            if (dz != null) roomDeathZoneCollider = dz.GetComponent<BoxCollider2D>();
        }
    }

    private void OnDisable()
    {
        if (Application.isPlaying)
        {
            ClearAllTilemaps();
        }
    }

    public override void OnDestroy()
    {
        if (Application.isPlaying)
        {
            ClearAllTilemaps();
        }
        base.OnDestroy();
    }

    /// <summary>Returns this level's assigned room ID (or <see cref="RoomEntity.UnassignedRoomId"/> in single-room/offline mode).</summary>
    public int GetRoomId()
    {
        if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
        return roomEntity != null ? roomEntity.EffectiveRoomId : RoomEntity.UnassignedRoomId;
    }

    /// <summary>Returns the world-space origin of this level's room.</summary>
    public Vector3 GetRoomOrigin()
    {
        if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
        int rid = roomEntity != null ? roomEntity.EffectiveRoomId : RoomEntity.UnassignedRoomId;
        if (rid >= 0) return MultiRoomManager.GetRoomOrigin(rid);
        return transform.position;
    }

    /// <summary>Returns the authoritative world spawn position for players entering this room.</summary>
    public Vector3 GetRoomSpawnWorldPosition()
    {
        Vector2 cellSize = GetCellSize();
        if (groundTilemap != null && terrainMap.groundTopCells.Count > 0)
        {
            Vector3Int spawnCell = new Vector3Int(terrainMap.spawnX, terrainMap.spawnY, 0);
            return groundTilemap.CellToWorld(spawnCell) + new Vector3(cellSize.x * 0.5f, cellSize.y + 1.1f, 0f);
        }
        return GetRoomOrigin() + new Vector3(1.2f, 1.5f, 0f);
    }

    #endregion

    #region Network Methods

    public override void OnNetworkSpawn()
    {
        if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
        collectedTokenIndices.OnListChanged += OnCollectedTokensChanged;

        if (IsServer)
        {
            collectedTokenIndices.Clear();
            totalEnemiesDefeated.Value = 0;
            var seedRng = new System.Random(unchecked((int)System.DateTime.Now.Ticks + Mathf.Max(0, GetRoomId()) * 7919));
            int seed = seedRng.Next();
            GenerateLevel(seed);
            // Publish the verified winning seed so all clients generate the exact same layout on try 1.
            levelSeed.Value = lastSeedUsed;
        }
        else
        {
            if (roomEntity != null && roomEntity.EffectiveRoomId >= 0)
            {
                transform.position = GetRoomOrigin();
            }
            levelSeed.OnValueChanged += OnSeedChanged;
            if (levelSeed.Value != 0)
            {
                GenerateLevel(levelSeed.Value);
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        levelSeed.OnValueChanged -= OnSeedChanged;
        collectedTokenIndices.OnListChanged -= OnCollectedTokensChanged;
        base.OnNetworkDespawn();
    }

    private void OnSeedChanged(int _, int newSeed)
    {
        if (roomEntity != null && roomEntity.EffectiveRoomId >= 0)
        {
            transform.position = GetRoomOrigin();
        }
        GenerateLevel(newSeed);
    }

    private void OnCollectedTokensChanged(NetworkListEvent<int> changeEvent)
    {
        if (changeEvent.Type == NetworkListEvent<int>.EventType.Add)
        {
            ApplyTokenCollectedByIndex(changeEvent.Value);
        }
    }

    private void ApplyTokenCollectedByIndex(int tokenIndex)
    {
        if (tokenIndex < 0 || tokenIndex >= spawnedTokens.Count) return;
        TokenInstance tok = spawnedTokens[tokenIndex];
        if (tok != null && !tok.collected)
        {
            tok.ApplyCollectedVisuals(playSound: false);
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    public void NotifyTokenCollectedServerRpc(int tokenIndex, RpcParams rpcParams = default)
    {
        if (MultiRoomManager.Instance != null)
        {
            int levelRoomId = GetRoomId();
            if (levelRoomId != RoomEntity.UnassignedRoomId &&
                (!MultiRoomManager.Instance.TryGetClientRoom(rpcParams.Receive.SenderClientId, out int senderRoomId) ||
                 senderRoomId != levelRoomId))
            {
                return;
            }
        }

        if (tokenIndex < 0 || tokenIndex >= spawnedTokens.Count) return;
        if (!collectedTokenIndices.Contains(tokenIndex))
        {
            collectedTokenIndices.Add(tokenIndex);
        }
    }

    #endregion

    #region Level Generation Pipeline

    /// <summary>
    /// Clears any previously generated level and builds a fresh deterministic level from <paramref name="seed"/>.
    /// Useful for Editor previews and automated QA runs.
    /// </summary>
    public void RegenerateWithSeed(int seed)
    {
        ClearAllTilemaps();
        levelGenerated = false;
        GenerateLevel(seed);
    }

    void InitializeDifficulty()
    {
        int count = Mathf.Max(2, difficultyCheckpoints);
        difficultyStops = new float[count];
        for (int i = 0; i < count; i++)
        {
            float t = i / (float)(count - 1);
            difficultyStops[i] = (difficultyCurve != null && difficultyCurve.length > 0)
                ? difficultyCurve.Evaluate(t)
                : t;
        }
    }

    public void GenerateLevel(int seed)
    {
        if (levelGenerated) return;
        levelGenerated = true;

        ReachabilitySettings verifyCfg = styleProfile != null ? styleProfile.reachabilityVerification : null;
        bool shouldVerify = verifyCfg != null && verifyCfg.enabled;
        // Clients trust the verified seed published by the server; server & offline previews run retry loop.
        bool canRetry = shouldVerify && (!IsSpawned || IsServer);
        int maxAttempts = canRetry ? Mathf.Max(1, verifyCfg.maxGenerationAttempts) : 1;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            int candidateSeed = attempt == 0 ? seed : unchecked(seed + attempt * 7919);
            lastSeedUsed = candidateSeed;

            sysRandom = new System.Random(candidateSeed);
            InitializeDifficulty();
            ClearAllTilemaps();
            terrainMap.Clear();
            warnedColliderRules.Clear();
            plannedEnemySpans.Clear();
            totalPropsPlaced = 0;
            totalParallaxPlaced = 0;
            totalTokensPlaced = 0;
            totalEnemiesPlaced = 0;
            staticEnemyCount = 0;
            patrollingEnemyCount = 0;

#if !UNITY_SERVER
            ApplyLayerStylingFromProfile();
#endif

            // Pass 1: Deterministic Traversal Skeleton (physics-validated against MovementConfig)
            int startAreaMaxX;
            int goalAreaMinX;
            Pass1_BuildTraversalSkeleton(out startAreaMaxX, out goalAreaMinX);
            terrainMap.BuildSurfaceSpans(startAreaMaxX, goalAreaMinX);

            // Mirror ground top coordinates into the legacy public list for MatchMakerManager & debug tools.
            groundTiles.AddRange(terrainMap.groundTopCells);

            // Pre-plan enemy spans before verification so clearance is checked before committing!
            List<EnemyPlacementPlan> enemyPlans = PlanEnemies();
            for (int e = 0; e < enemyPlans.Count; e++)
            {
                plannedEnemySpans.Add(new Vector2Int(enemyPlans[e].spanWidthCells, enemyPlans[e].hasClearance ? 1 : 0));
            }

            if (shouldVerify)
            {
                lastVerificationReport = VerifyCurrentLevel();
                lastVerificationReport.attemptsUsed = attempt + 1;
                if (!lastVerificationReport.passed && attempt < maxAttempts - 1)
                {
                    Debug.LogWarning($"[LevelGenerator] Seed {candidateSeed} failed reachability check ({lastVerificationReport.failureReason}). Retrying...");
                    continue;
                }
            }
            else
            {
                lastVerificationReport = null;
            }

            // Pass 2: Terrain Skinning, Auto-Tiling & Recessed Valley Silhouettes
            Pass2_SkinTerrain();
            UpdateRoomDeathZoneCollider();

#if !UNITY_SERVER
            // Pass 3: Context-Aware Prop Dressing (purely visual — skipped on headless server)
            Pass3_DressContextualProps();

            // Pass 4: Parallax Background Bands & Foreground Framing (server only keeps physical start wall collider)
            Pass4_PopulateParallaxAndFraming();
#else
            PopulateStartBoundaryWallOnly();
#endif

            // Pass 5: Deterministic Collectible Token Arcs over gaps & floating platforms (synced via NetworkList)
            Pass5_PopulateTokenArcs();

            // Pass 6: Static & Patrolling Enemies (networked on server, previewed cleanly in EditMode)
            Pass6_SpawnEnemies(enemyPlans);

            RefreshAllTilemapBounds();

#if !UNITY_SERVER
            RefreshParallaxBaselines();
#endif

            if (IsNetworkServerListening())
            {
                SpawnEndGoal();
            }
            break;
        }
    }

    /// <summary>
    /// Runs player-movement math simulation across the current terrain map to verify
    /// that every gap, step, floating platform, and enemy span is fairly traversable.
    /// </summary>
    public ReachabilityReport VerifyCurrentLevel()
    {
        ReachabilitySettings cfg = styleProfile != null ? styleProfile.reachabilityVerification : null;
        float dt = Application.isPlaying ? Time.fixedDeltaTime : (movementConfig != null ? movementConfig.referenceFixedDeltaTime : 0.02f);
        lastVerificationReport = LevelReachabilityVerifier.Verify(
            terrainMap,
            movementConfig,
            GetCellSize(),
            dt,
            cfg,
            plannedEnemySpans);
        return lastVerificationReport;
    }

    #endregion

    #region Pass 1: Traversal Skeleton

    private void Pass1_BuildTraversalSkeleton(out int startAreaMaxX, out int goalAreaMinX)
    {
        float effectiveSpeed = movementConfig != null ? movementConfig.maxMoveSpeed : playerSpeed;
        levelLength = Mathf.RoundToInt(Mathf.Lerp(minSeconds, maxSeconds, RandomValue()) * effectiveSpeed);
        levelLength = Mathf.Max(startAreaWidth * 2 + 12, levelLength);

        int currentX = 0;
        currentY = 0;

        // Starting safe platform
        int startStartX = currentX;
        GenerateSafeAreaSkeleton(ref currentX, startAreaWidth, isStart: true);
        startAreaMaxX = currentX - 1;
        terrainMap.spawnX = startStartX + Mathf.Min(2, startAreaWidth / 2);
        terrainMap.spawnY = 0;

        int lastSegmentType = -1;
        int segmentRepeatCount = 0;
        bool needSafePath = false;

        while (currentX < levelLength)
        {
            float progress = Mathf.Clamp01(currentX / (float)levelLength);
            int difficultyLevel = GetDifficultyLevel(progress);

            int segmentType;
            int guard = 0;
            do
            {
                segmentType = ChooseSegmentType(difficultyLevel);
                guard++;
            } while (segmentType == lastSegmentType && segmentRepeatCount > 1 && guard < 8);

            if (segmentType == lastSegmentType)
                segmentRepeatCount++;
            else
                segmentRepeatCount = 0;

            if (needSafePath && segmentType != 0)
            {
                segmentType = 0;
                needSafePath = false;
            }

            switch (segmentType)
            {
                case 0: // Safe flat path
                    GenerateSafePathSkeleton(ref currentX, difficultyLevel);
                    needSafePath = false;
                    break;

                case 1: // Gap
                    if (CanPlaceGap(currentX))
                    {
                        GenerateGapSkeleton(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    else
                    {
                        GenerateSafePathSkeleton(ref currentX, difficultyLevel);
                    }
                    break;

                case 2: // Floating platform
                    if (CanPlacePlatform(currentX))
                    {
                        GenerateFloatingPlatformSkeleton(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    else
                    {
                        GenerateSafePathSkeleton(ref currentX, difficultyLevel);
                    }
                    break;

                case 3: // Elevated section
                    if (CanPlaceElevation(currentX))
                    {
                        GenerateElevatedSectionSkeleton(ref currentX, difficultyLevel);
                        needSafePath = true;
                    }
                    else
                    {
                        GenerateSafePathSkeleton(ref currentX, difficultyLevel);
                    }
                    break;

                default:
                    GenerateSafePathSkeleton(ref currentX, difficultyLevel);
                    break;
            }

            lastSegmentType = segmentType;

            if (needSafePath && currentX < levelLength)
            {
                GenerateSafeLandingSkeleton(ref currentX);
                needSafePath = false;
            }
        }

        goalAreaMinX = currentX;
        int endWidth = Mathf.Max(startAreaWidth, 14);
        GenerateSafeAreaSkeleton(ref currentX, endWidth, isStart: false);

        if (terrainMap.groundTopCells.Count > 2)
        {
            Vector3Int goalCell = terrainMap.groundTopCells[terrainMap.groundTopCells.Count - 3];
            terrainMap.goalX = goalCell.x;
            terrainMap.goalY = goalCell.y;
            terrainMap.hasGoalAnchor = true;
        }
    }

    private void GenerateSafeAreaSkeleton(ref int currentX, int width, bool isStart)
    {
        int safeY = isStart ? currentY : 0;
        if (!isStart) currentY = 0;

        for (int i = 0; i < width; i++)
        {
            terrainMap.AddGroundTop(currentX, safeY);
            currentX++;
        }

        if (isStart)
        {
            for (int i = 0; i < 3; i++)
            {
                terrainMap.AddGroundTop(currentX, safeY);
                currentX++;
            }
        }
    }

    private void GenerateSafeLandingSkeleton(ref int currentX)
    {
        int safeWidth = RandomRange(minSafeLanding, minSafeLanding + 3);
        for (int i = 0; i < safeWidth && currentX < levelLength; i++)
        {
            terrainMap.AddGroundTop(currentX, currentY);
            currentX++;
        }
    }

    private void GenerateSafePathSkeleton(ref int currentX, int difficultyLevel)
    {
        int width = RandomRange(4, 8 + difficultyLevel * 2);
        for (int i = 0; i < width && currentX < levelLength; i++)
        {
            terrainMap.AddGroundTop(currentX, currentY);
            currentX++;
        }
    }

    private void GenerateGapSkeleton(ref int currentX, int difficulty)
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
            maxJumpDistanceWorld = playerSpeed * (2f * jumpTakeOffSpeed / Mathf.Max(0.01f, gravity));
        }

        float maxJumpDistanceTiles = maxJumpDistanceWorld / cellSize.x;
        float maxGap = Mathf.Min(maxJumpDistanceTiles * 0.8f, difficulty == 2 ? 4f : 3f);
        float minGap = Mathf.Min(maxJumpDistanceTiles * 0.35f, 2f);

        int maxGapInt = Mathf.Max(1, Mathf.FloorToInt(maxGap));
        int minGapInt = Mathf.Clamp(Mathf.FloorToInt(minGap), 1, maxGapInt);

        int gapWidth = RandomRange(minGapInt, maxGapInt + 1);
        gapWidth = Mathf.Clamp(gapWidth, 1, difficulty == 2 ? 4 : 3);

        if (currentX + gapWidth >= levelLength)
        {
            gapWidth = levelLength - currentX - 1;
        }

        if (gapWidth > 0)
        {
            terrainMap.AddGap(currentX, currentX + gapWidth - 1, currentY);
            currentX += gapWidth;
        }
    }

    private void GenerateFloatingPlatformSkeleton(ref int currentX, int difficulty)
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
        terrainMap.AddGroundTop(currentX, currentY);
        currentX++;

        // Floating platform span (clamped to remaining length)
        int actualWidth = Mathf.Min(platformWidth, Mathf.Max(0, levelLength - currentX));
        if (actualWidth > 0)
        {
            terrainMap.AddFloatingPlatform(currentX, platformY, actualWidth);
            terrainMap.AddGap(currentX, currentX + actualWidth - 1, currentY);
            currentX += actualWidth;
        }

        // Exit support
        if (currentX < levelLength)
        {
            terrainMap.AddGroundTop(currentX, currentY);
            currentX++;
        }
    }

    private void GenerateElevatedSectionSkeleton(ref int currentX, int difficulty)
    {
        int height = Mathf.Clamp(RandomRange(1, 2) + difficulty, 1, 3);
        int width = Mathf.Clamp(RandomRange(3, 7) + difficulty, 3, 10);

        // Entrance ramp
        for (int step = 1; step <= height; step++)
        {
            if (currentX >= levelLength) return;
            terrainMap.AddGroundTop(currentX, currentY + step);
            currentX++;
        }

        // Elevated flat span
        for (int i = 0; i < width && currentX < levelLength; i++)
        {
            terrainMap.AddGroundTop(currentX, currentY + height);
            currentX++;
        }

        // Exit ramp
        for (int step = height - 1; step >= 0; step--)
        {
            if (currentX >= levelLength) return;
            terrainMap.AddGroundTop(currentX, currentY + step);
            currentX++;
        }
    }

    private bool CanPlaceGap(int currentX) => (levelLength - currentX) > 10;
    private bool CanPlacePlatform(int currentX) => (levelLength - currentX) > 8;
    private bool CanPlaceElevation(int currentX) => (levelLength - currentX) > 12;

    private int GetDifficultyLevel(float progress)
    {
        if (progress < 0.33f) return 0;
        if (progress < 0.66f) return 1;
        return 2;
    }

    private int ChooseSegmentType(int difficultyLevel)
    {
        // Fixed: weights now strictly map to the 4 implemented segment generators:
        // 0 = SafePath, 1 = Gap, 2 = FloatingPlatform, 3 = ElevatedSection.
        float[][] weights =
        {
            /* Easy:   */ new float[] { 45f, 15f, 15f, 25f },
            /* Medium: */ new float[] { 25f, 25f, 25f, 25f },
            /* Hard:   */ new float[] { 15f, 35f, 30f, 20f }
        };

        int idx = Mathf.Clamp(difficultyLevel, 0, weights.Length - 1);
        float total = 0f;
        for (int i = 0; i < weights[idx].Length; i++) total += weights[idx][i];

        float r = RandomRange(0f, total);
        float cumulative = 0f;
        for (int i = 0; i < weights[idx].Length; i++)
        {
            cumulative += weights[idx][i];
            if (r <= cumulative) return i;
        }
        return 0;
    }

    #endregion

    #region Pass 2: Terrain Skinning & Auto-Tiling

    private void Pass2_SkinTerrain()
    {
        if (groundTilemap == null) return;

        TerrainSkinSettings skin = styleProfile != null ? styleProfile.terrainSkin : null;
        int baseDepth = skin != null ? skin.baseGroundDepth : groundDepth;
        bool organicDepth = skin != null && skin.enableOrganicDepthVariation;
        int depthJitter = skin != null ? skin.depthJitterCells : 0;
        bool tintJitter = skin != null && skin.enableGroundTintJitter;
        float tintVar = skin != null ? skin.groundTintVariance : 0f;

        // 1. Death barrier fill deep beneath the level
        CreateDeathBarrier();

        // 2. Main ground top caps & deep organic earth columns
        for (int i = 0; i < terrainMap.groundTopCells.Count; i++)
        {
            Vector3Int topPos = terrainMap.groundTopCells[i];
            TileBase topTile = PickWeightedTile(skin != null ? skin.groundTopTiles : null, TileGroundTop);
            if (topTile != null)
            {
                groundTilemap.SetTile(topPos, topTile);
            }

            int colDepth = baseDepth;
            if (organicDepth && depthJitter > 0)
            {
                // Smooth low-frequency deterministic wobble so the bottom silhouette feels hand-painted.
                float wave = Mathf.Sin((topPos.x + (lastSeedUsed & 255)) * 0.23f);
                colDepth = Mathf.Max(1, baseDepth + Mathf.RoundToInt(wave * depthJitter));
            }

            for (int d = 1; d <= colDepth; d++)
            {
                Vector3Int below = new Vector3Int(topPos.x, topPos.y - d, 0);
                if (terrainMap.HasGroundTop(below.x, below.y)) break;

                TileBase fillTile = PickWeightedTile(skin != null ? skin.groundFillTiles : null, TileGround);
                if (fillTile != null)
                {
                    groundTilemap.SetTile(below, fillTile);
                    if (tintJitter && tintVar > 0.001f)
                    {
                        float v = 1f - RandomRange(0f, tintVar);
                        groundTilemap.SetTileFlags(below, TileFlags.None);
                        groundTilemap.SetColor(below, new Color(v, v, v, 1f));
                    }
                }
            }
        }

        // 3. Floating platforms (left / middle / right / single caps)
        TileBase leftCap = (skin != null && skin.floatingLeftEdgeTile != null) ? skin.floatingLeftEdgeTile : TileFloatingLeftEdge;
        TileBase midCap = (skin != null && skin.floatingMiddleTile != null) ? skin.floatingMiddleTile : TileFloatingTileMiddle;
        TileBase rightCap = (skin != null && skin.floatingRightEdgeTile != null) ? skin.floatingRightEdgeTile : TileFloatingRightEdge;
        TileBase singleCap = (skin != null && skin.floatingSingleTile != null) ? skin.floatingSingleTile : midCap;

        for (int p = 0; p < terrainMap.floatingPlatforms.Count; p++)
        {
            SurfaceSpan plat = terrainMap.floatingPlatforms[p];
            for (int x = plat.startX; x <= plat.endX; x++)
            {
                Vector3Int pos = new Vector3Int(x, plat.y, 0);
                TileBase tile;
                if (plat.Width == 1)
                    tile = singleCap;
                else if (x == plat.startX)
                    tile = leftCap;
                else if (x == plat.endX)
                    tile = rightCap;
                else
                    tile = midCap;

                if (tile != null)
                {
                    groundTilemap.SetTile(pos, tile);
                }
            }
        }

        // 4. Recessed cave/cliff silhouette backdrops behind valleys (SampleScene TileGroundDark pattern)
#if !UNITY_SERVER
        if (skin != null && skin.enableBackgroundCliffBackdrop && skin.backgroundBackdropTile != null && backgroundTilemap != null)
        {
            int pad = skin.backdropHorizontalPadding;
            int rise = skin.backdropRiseAboveFloor;

            for (int g = 0; g < terrainMap.gaps.Count; g++)
            {
                GapSpan gap = terrainMap.gaps[g];
                if (gap.Width < 3) continue;

                int x0 = gap.startX - pad;
                int x1 = gap.endX + pad;
                int yTop = gap.floorY + rise;
                int yBot = gap.floorY - baseDepth - 6;

                for (int x = x0; x <= x1; x++)
                {
                    for (int y = yBot; y <= yTop; y++)
                    {
                        var pos = new Vector3Int(x, y, 0);
                        if (!backgroundTilemap.HasTile(pos))
                        {
                            backgroundTilemap.SetTile(pos, skin.backgroundBackdropTile);
                        }
                    }
                }
            }
        }
#endif
    }

    private void UpdateRoomDeathZoneCollider()
    {
        if (roomDeathZoneCollider == null || groundTilemap == null) return;

        Vector2 cellSize = GetCellSize();
        int maxX = terrainMap.maxX == int.MinValue ? Mathf.Max(120, levelLength + 20) : terrainMap.maxX;
        float minLocalX = -20f * cellSize.x;
        float maxLocalX = (maxX + 40f) * cellSize.x;
        float width = Mathf.Max(100f, maxLocalX - minLocalX);
        float centerLocalX = (minLocalX + maxLocalX) * 0.5f;

        Vector3 localPos = roomDeathZoneCollider.transform.localPosition;
        localPos.x = centerLocalX;
        localPos.y = deathPlaneLocalY;
        roomDeathZoneCollider.transform.localPosition = localPos;
        roomDeathZoneCollider.offset = Vector2.zero;
        roomDeathZoneCollider.size = new Vector2(width, 10f);
    }

    private void PopulateStartBoundaryWallOnly()
    {
        if (styleProfile == null || styleProfile.foregroundFrame == null) return;
        ForegroundFrameSettings frame = styleProfile.foregroundFrame;
        if (!frame.enabled || !frame.buildStartBoundaryPillar)
        {
            RemoveStartBoundaryWallCollider();
            return;
        }

        int minX = terrainMap.minX == int.MaxValue ? 0 : terrainMap.minX;
        int pillarEndX = minX - 1;
        int pillarStartX = pillarEndX - (frame.pillarWidthCells - 1);
        int baseY = -styleProfile.terrainSkin.baseGroundDepth;
        int pillarTopY = baseY + frame.pillarHeightCells;
        UpdateStartBoundaryWallCollider(pillarStartX, pillarEndX, baseY, pillarTopY);
    }

    private void RefreshParallaxBaselines()
    {
        ParallaxLayer[] layers = GetComponentsInChildren<ParallaxLayer>(includeInactive: true);
        for (int i = 0; i < layers.Length; i++)
        {
            if (layers[i] != null) layers[i].ResetBaseline();
        }
    }

    private void CreateDeathBarrier()
    {
        TileBase barrierTile = TileGround;
        if (styleProfile != null && styleProfile.terrainSkin != null && styleProfile.terrainSkin.groundFillTiles.Count > 0)
        {
            barrierTile = PickWeightedTile(styleProfile.terrainSkin.groundFillTiles, TileGround);
        }
        if (barrierTile == null) return;

        for (int x = -10; x < levelLength + 20; x++)
        {
            for (int y = -20; y < -10; y++)
            {
                groundTilemap.SetTile(new Vector3Int(x, y, 0), barrierTile);
            }
        }
    }

    #endregion

    #region Pass 3: Contextual Prop Dressing

    private void Pass3_DressContextualProps()
    {
        if (styleProfile == null || styleProfile.propRules == null || styleProfile.propRules.Count == 0)
        {
            // Legacy fallback when no style profile is assigned
            Pass3_LegacyFallbackPlants();
            return;
        }

        ReadabilitySettings readability = styleProfile.readability ?? new ReadabilitySettings();
        int maxProps = Mathf.Max(1, readability.maxPropsPerLevel);

        for (int r = 0; r < styleProfile.propRules.Count; r++)
        {
            if (totalPropsPlaced >= maxProps) break;

            PropPlacementRule rule = styleProfile.propRules[r];
            if (rule == null || !rule.enabled || rule.context == PropSurfaceContext.ForegroundFrame)
                continue;

            LayerStyleSettings layerCfg = styleProfile.GetLayerSettings(rule.targetLayer);
            float density = layerCfg != null ? layerCfg.spawnDensity : 1f;
            float effectiveChance = Mathf.Clamp01(rule.spawnChance * density);
            if (effectiveChance <= 0f) continue;

            terrainMap.CollectCandidates(rule.context, candidateBuffer);
            if (candidateBuffer.Count == 0) continue;

            if (rule.context == PropSurfaceContext.GoalLandmark)
            {
                PlaceGoalLandmarkRule(rule, candidateBuffer[0], readability, maxProps);
            }
            else
            {
                PlaceContextRule(rule, candidateBuffer, effectiveChance, readability, maxProps);
            }
        }
    }

    private void PlaceGoalLandmarkRule(
        PropPlacementRule rule,
        PropAnchorCandidate anchor,
        ReadabilitySettings readability,
        int maxProps)
    {
        WeightedPropEntry entry = PickWeightedProp(rule.primaryEntries);
        if (entry == null || !entry.IsValid) return;

        // Clamp landmark inside its flat goal span so wide sprites (e.g., house = 6.7 cells) never overhang a cliff.
        int halfW = Mathf.CeilToInt(entry.widthCells * 0.5f);
        int clampedX = anchor.surfaceCell.x;
        int spanLeft = anchor.surfaceCell.x - anchor.distanceFromLeftEdge;
        int spanRight = anchor.surfaceCell.x + anchor.distanceFromRightEdge;
        if (spanRight - spanLeft + 1 >= halfW * 2 + 1)
        {
            clampedX = Mathf.Clamp(clampedX, spanLeft + halfW, spanRight - halfW);
        }
        Vector3Int landmarkCell = new Vector3Int(clampedX, anchor.surfaceCell.y, 0);

        if (TryPlaceProp(rule, entry, landmarkCell, Vector2Int.up, ignoreOccupancy: false))
        {
            totalPropsPlaced++;
            PlaceClusterAccents(rule, landmarkCell, readability, maxProps);
        }
    }

    private void PlaceContextRule(
        PropPlacementRule rule,
        List<PropAnchorCandidate> candidates,
        float effectiveChance,
        ReadabilitySettings readability,
        int maxProps)
    {
        int nextAllowedX = int.MinValue;
        int minSpacing = Mathf.Max(1, rule.minSpacingCells);

        for (int i = 0; i < candidates.Count; i++)
        {
            if (totalPropsPlaced >= maxProps) break;

            PropAnchorCandidate c = candidates[i];
            if (c.surfaceCell.x < nextAllowedX) continue;

            // Enforce flat span width & ledge-edge / spawn / goal readability safeguards.
            if (c.spanWidth < rule.requiredFlatSpanCells) continue;

            if (rule.context != PropSurfaceContext.LedgeEdge)
            {
                int edgeGuard = Mathf.Max(rule.minDistanceFromLedgeEdge, readability.landingEdgeClearanceCells);
                if (c.EdgeDistance < edgeGuard) continue;
            }

            if (Mathf.Abs(c.surfaceCell.x - terrainMap.spawnX) < Mathf.Max(rule.minDistanceFromSpawn, readability.spawnSafeZoneCells))
                continue;

            if (terrainMap.hasGoalAnchor &&
                Mathf.Abs(c.surfaceCell.x - terrainMap.goalX) < Mathf.Max(rule.minDistanceFromGoal, readability.goalSafeZoneCells))
                continue;

            if (RandomValue() > effectiveChance) continue;

            WeightedPropEntry anchorEntry = PickWeightedProp(rule.primaryEntries);
            if (anchorEntry == null || !anchorEntry.IsValid) continue;

            // Prevent wide props (fence = 3.0, tree = 2.8, house = 6.7) from overhanging cliff edges.
            int requiredEdgeHalfW = Mathf.FloorToInt(anchorEntry.widthCells * 0.5f);
            if (rule.context == PropSurfaceContext.FlatGround || rule.context == PropSurfaceContext.MidgroundFloating)
            {
                if (c.distanceFromLeftEdge < requiredEdgeHalfW || c.distanceFromRightEdge < requiredEdgeHalfW)
                    continue;
            }

            if (TryPlaceProp(rule, anchorEntry, c.surfaceCell, c.outwardNormal, ignoreOccupancy: !rule.avoidOverlapOnLayer))
            {
                totalPropsPlaced++;

                // Optional contiguous or scattered cluster members (e.g., fence pairs spaced dx=3!)
                int maxClusterEndX = c.surfaceCell.x;
                if (rule.enableClustering && rule.clusterMaxCount > 1)
                {
                    int targetCount = RandomRange(rule.clusterMinCount, rule.clusterMaxCount + 1);
                    for (int m = 1; m < targetCount && totalPropsPlaced < maxProps; m++)
                    {
                        int dx;
                        if (rule.clusterStepCells > 0)
                        {
                            dx = m * rule.clusterStepCells;
                        }
                        else
                        {
                            int rad = Mathf.Max(1, rule.clusterRadiusCells);
                            dx = RandomRange(1, rad + 1);
                        }

                        Vector3Int memberSurface = new Vector3Int(c.surfaceCell.x + dx, c.surfaceCell.y, 0);
                        bool hasSurface = rule.context == PropSurfaceContext.MidgroundFloating
                            ? terrainMap.HasAnyWalkableSurface(memberSurface.x, memberSurface.y)
                            : terrainMap.HasGroundTop(memberSurface.x, memberSurface.y);

                        if (!hasSurface) break;

                        WeightedPropEntry memberEntry = PickWeightedProp(rule.primaryEntries);
                        if (memberEntry != null && memberEntry.IsValid &&
                            TryPlaceProp(rule, memberEntry, memberSurface, c.outwardNormal, ignoreOccupancy: !rule.avoidOverlapOnLayer))
                        {
                            totalPropsPlaced++;
                            if (memberSurface.x > maxClusterEndX) maxClusterEndX = memberSurface.x;
                        }
                    }
                }

                // Optional smaller surrounding accents (e.g., plants around a tree anchor)
                PlaceClusterAccents(rule, c.surfaceCell, readability, maxProps);

                int stride = rule.maxSpacingCells > minSpacing
                    ? RandomRange(minSpacing, rule.maxSpacingCells + 1)
                    : minSpacing;
                nextAllowedX = maxClusterEndX + stride;
            }
        }
    }

    private void PlaceClusterAccents(
        PropPlacementRule rule,
        Vector3Int anchorSurface,
        ReadabilitySettings readability,
        int maxProps)
    {
        if (rule.accentEntries == null || rule.accentEntries.Count == 0 || rule.maxAccentsPerAnchor <= 0)
            return;

        int radius = Mathf.Max(1, rule.clusterRadiusCells);
        for (int a = 0; a < rule.maxAccentsPerAnchor && totalPropsPlaced < maxProps; a++)
        {
            if (RandomValue() > rule.accentSpawnChance) continue;

            int side = RandomValue() < 0.5f ? -1 : 1;
            int offset = RandomRange(1, radius + 1) * side;
            Vector3Int accentSurface = new Vector3Int(anchorSurface.x + offset, anchorSurface.y, 0);

            if (!terrainMap.HasGroundTop(accentSurface.x, accentSurface.y)) continue;
            if (Mathf.Abs(accentSurface.x - terrainMap.spawnX) < readability.spawnSafeZoneCells) continue;

            WeightedPropEntry accentEntry = PickWeightedProp(rule.accentEntries);
            if (accentEntry != null && accentEntry.IsValid &&
                TryPlaceProp(rule, accentEntry, accentSurface, Vector2Int.up, ignoreOccupancy: !rule.avoidOverlapOnLayer))
            {
                totalPropsPlaced++;
            }
        }
    }

    private bool TryPlaceProp(
        PropPlacementRule rule,
        WeightedPropEntry entry,
        Vector3Int surfaceCell,
        Vector2Int outwardNormal,
        bool ignoreOccupancy)
    {
        int snapDy = 1;
        bool useExactSurfaceSnap = false;
        if (outwardNormal == Vector2Int.down)
        {
            snapDy = -Mathf.Max(1, Mathf.CeilToInt((entry.heightCells - 1f) * 0.5f));
        }
        else if (outwardNormal == Vector2Int.left || outwardNormal == Vector2Int.right)
        {
            snapDy = 0;
        }
        else if (rule.autoSnapBottomToSurface)
        {
            // Place cell near the prop's visual vertical midpoint; final sub-pixel contact is applied
            // via exact Matrix4x4 / Transform offset scaled by the randomized prop scale.
            snapDy = Mathf.Max(1, Mathf.CeilToInt(entry.heightCells * 0.5f));
            useExactSurfaceSnap = true;
        }

        Vector3Int placeCell = new Vector3Int(
            surfaceCell.x + entry.cellOffset.x,
            surfaceCell.y + snapDy + entry.cellOffset.y,
            0);

        int footW = Mathf.Max(1, Mathf.RoundToInt(entry.widthCells));
        int footH = Mathf.Max(1, Mathf.RoundToInt(entry.heightCells));
        RectInt footprint = new RectInt(placeCell.x - (footW / 2), placeCell.y - (footH / 2), footW, footH);

        if (!ignoreOccupancy && !terrainMap.IsPropFootprintFree(rule.targetLayer, footprint))
            return false;

        bool flipX = rule.allowFlipX && RandomValue() < rule.flipXChance;
        bool flipY = rule.allowFlipY && RandomValue() < 0.5f;
        float scale = RandomRange(rule.scaleRange.x, rule.scaleRange.y);
        float rotZ = RandomRange(rule.rotationRangeDeg.x, rule.rotationRangeDeg.y);
        float jitterX = RandomRange(-rule.localJitterWorld.x, rule.localJitterWorld.x);
        float jitterY = RandomRange(-rule.localJitterWorld.y, rule.localJitterWorld.y);
        Color tint = Color.Lerp(rule.tintColorA, rule.tintColorB, RandomValue());

        if (entry.tile != null)
        {
            Tilemap targetTm = ResolveTilemap(rule.targetLayer);
            if (targetTm == null) return false;

            if (targetTm == groundTilemap && styleProfile != null && styleProfile.readability.warnOnCollidingPropTiles)
            {
                WarnIfTileHasCollider(entry.tile, rule.ruleName);
            }

            if (targetTm.HasTile(placeCell)) return false;

            float exactOffsetY = rule.surfaceSnapOffsetY;
            if (useExactSurfaceSnap)
            {
                Vector2 cellSize = GetCellSize();
                float groundTopWorldY = targetTm.CellToWorld(surfaceCell).y + cellSize.y;
                float visBotDist = ResolvePivotToVisibleBottom(entry, cellSize);
                float cellCenterWorldY = targetTm.GetCellCenterWorld(placeCell).y;
                exactOffsetY = (groundTopWorldY + (visBotDist * scale) + rule.surfaceSnapOffsetY) - cellCenterWorldY;
            }

            targetTm.SetTile(placeCell, entry.tile);
            targetTm.SetTileFlags(placeCell, TileFlags.None);

            Vector3 offset = new Vector3(entry.localOffsetWorld.x + jitterX, entry.localOffsetWorld.y + exactOffsetY + jitterY, 0f);
            Vector3 s = new Vector3(flipX ? -scale : scale, flipY ? -scale : scale, 1f);
            Matrix4x4 mat = Matrix4x4.TRS(offset, Quaternion.Euler(0f, 0f, rotZ), s);
            targetTm.SetTransformMatrix(placeCell, mat);
            targetTm.SetColor(placeCell, tint);

            terrainMap.ReservePropFootprint(rule.targetLayer, footprint);
            return true;
        }

        if (entry.prefab != null)
        {
            Transform parent = GetOrCreateLayerPropContainer(rule.targetLayer);
            Tilemap refTm = ResolveTilemap(rule.targetLayer) ?? groundTilemap;
            Vector3 worldPos = refTm != null
                ? refTm.GetCellCenterWorld(placeCell)
                : new Vector3(placeCell.x, placeCell.y, 0f);

            float exactOffsetY = rule.surfaceSnapOffsetY;
            if (useExactSurfaceSnap && refTm != null)
            {
                Vector2 cellSize = GetCellSize();
                float groundTopWorldY = refTm.CellToWorld(surfaceCell).y + cellSize.y;
                float visBotDist = ResolvePivotToVisibleBottom(entry, cellSize);
                exactOffsetY = (groundTopWorldY + (visBotDist * scale) + rule.surfaceSnapOffsetY) - worldPos.y;
            }

            worldPos += new Vector3(entry.localOffsetWorld.x + jitterX, entry.localOffsetWorld.y + exactOffsetY + jitterY, 0f);

            GameObject instance = Instantiate(entry.prefab, worldPos, Quaternion.Euler(0f, 0f, rotZ), parent);
            instance.name = $"{entry.prefab.name}_{placeCell.x}_{placeCell.y}";
            instance.transform.localScale = new Vector3(
                flipX ? -scale : scale,
                flipY ? -scale : scale,
                1f);

            LayerStyleSettings layerCfg = styleProfile != null ? styleProfile.GetLayerSettings(rule.targetLayer) : null;
            SpriteRenderer sr = instance.GetComponentInChildren<SpriteRenderer>();
            if (sr != null)
            {
                sr.color = tint * (layerCfg != null ? layerCfg.tintColor : Color.white);
                if (layerCfg != null)
                {
                    sr.sortingLayerName = layerCfg.sortingLayerName;
                    sr.sortingOrder = layerCfg.sortingOrder;
                }
            }

            terrainMap.ReservePropFootprint(rule.targetLayer, footprint);
            return true;
        }

        return false;
    }

    private void Pass3_LegacyFallbackPlants()
    {
        if (plantTile == null || decorativeTilemap == null) return;

        for (int i = 0; i < terrainMap.groundTopCells.Count; i++)
        {
            Vector3Int pos = terrainMap.groundTopCells[i];
            if (RandomValue() < plantFrequency)
            {
                Vector3Int plantPos = new Vector3Int(pos.x, pos.y + 1, 0);
                if (!groundTilemap.HasTile(plantPos) && !decorativeTilemap.HasTile(plantPos))
                {
                    decorativeTilemap.SetTile(plantPos, plantTile);
                    totalPropsPlaced++;
                }
            }
        }
    }

    private void WarnIfTileHasCollider(TileBase tile, string ruleName)
    {
        if (tile is Tile t && t.colliderType != Tile.ColliderType.None)
        {
            if (warnedColliderRules.Add(ruleName))
            {
                Debug.LogWarning($"[LevelGenerator] Rule '{ruleName}' placed colliding tile '{tile.name}' onto groundTilemap. Route decorative props to decorativeTilemap or set Collider Type = None.");
            }
        }
    }

    #endregion

    #region Pass 4: Parallax Background & Foreground Framing

    private void Pass4_PopulateParallaxAndFraming()
    {
        if (styleProfile == null)
        {
            Pass4_LegacyFallbackClouds();
            return;
        }

        int minX = terrainMap.minX == int.MaxValue ? 0 : terrainMap.minX;
        int maxX = terrainMap.maxX == int.MinValue ? levelLength : terrainMap.maxX;

        // 1. Multi-layer parallax bands (mountains, midground + filler, clouds, urban silhouettes)
        if (styleProfile.parallaxBands != null)
        {
            for (int b = 0; b < styleProfile.parallaxBands.Count; b++)
            {
                ParallaxBandRule band = styleProfile.parallaxBands[b];
                if (band == null || !band.enabled || band.entries == null || band.entries.Count == 0)
                    continue;

                Tilemap targetTm = ResolveTilemap(band.targetLayer);
                if (targetTm == null) continue;

                int xStart = minX - band.padLeftCells;
                int xEnd = band.startZoneOnly
                    ? minX + band.startZoneWidthCells
                    : maxX + band.padRightCells;
                int step = Mathf.Max(1, band.spacingCells);

                if (band.mode == ParallaxBandMode.TiledHorizon)
                {
                    int currentBandY = band.baseYOffset;
                    for (int x = xStart; x <= xEnd; x += step)
                    {
                        if (RandomValue() > band.spawnChance) continue;

                        WeightedPropEntry entry = PickWeightedProp(band.entries);
                        if (entry == null || entry.tile == null) continue;

                        int yDrift = band.yOffsetRange.x != band.yOffsetRange.y
                            ? RandomRange(band.yOffsetRange.x, band.yOffsetRange.y + 1)
                            : band.yOffsetRange.x;
                        int placeY = currentBandY + yDrift;
                        var pos = new Vector3Int(x + entry.cellOffset.x, placeY + entry.cellOffset.y, 0);

                        PlaceStyledTile(targetTm, pos, entry.tile, band.allowFlipX, band.flipXChance, band.scaleRange, band.tintColorA, band.tintColorB);
                        totalParallaxPlaced++;

                        // Continuous filler strictly below the horizon line (e.g., MidgroundFiller under midground)
                        if (band.belowHorizonFillerTile != null)
                        {
                            int fillTop = placeY + band.fillerTopOffsetCells;
                            int fillWidth = Mathf.Max(1, Mathf.CeilToInt(entry.widthCells));
                            for (int fx = x; fx < x + fillWidth; fx++)
                            {
                                for (int fy = band.fillerBottomY; fy <= fillTop; fy++)
                                {
                                    var fPos = new Vector3Int(fx, fy, 0);
                                    if (!targetTm.HasTile(fPos))
                                    {
                                        targetTm.SetTile(fPos, band.belowHorizonFillerTile);
                                    }
                                }
                            }
                        }
                    }
                }
                else if (band.mode == ParallaxBandMode.ScatteredSky)
                {
                    // Poisson-spaced horizontal sweep so wide sprites (cloud = 6.4 cells) never overlap into soup.
                    int x = xStart;
                    while (x <= xEnd)
                    {
                        if (RandomValue() <= band.spawnChance)
                        {
                            WeightedPropEntry entry = PickWeightedProp(band.entries);
                            if (entry != null && entry.tile != null)
                            {
                                int jitterX = band.maxJitterXCells > 0 ? RandomRange(0, band.maxJitterXCells + 1) : 0;
                                int placeY = band.baseYOffset + RandomRange(band.yOffsetRange.x, band.yOffsetRange.y + 1);
                                var pos = new Vector3Int(x + jitterX + entry.cellOffset.x, placeY + entry.cellOffset.y, 0);
                                if (!targetTm.HasTile(pos))
                                {
                                    PlaceStyledTile(targetTm, pos, entry.tile, band.allowFlipX, band.flipXChance, band.scaleRange, band.tintColorA, band.tintColorB);
                                    totalParallaxPlaced++;
                                }
                                x += Mathf.Max(step, Mathf.CeilToInt(entry.widthCells));
                                continue;
                            }
                        }
                        x += Mathf.Max(2, step / 2);
                    }
                }
                else // AccentCluster (urban skyline silhouettes / hillsides)
                {
                    int lastEntryIndex = -1;
                    for (int x = xStart; x <= xEnd; x += step)
                    {
                        if (RandomValue() > band.spawnChance) continue;

                        int entryIndex;
                        WeightedPropEntry entry = PickWeightedPropIndex(band.entries, band.avoidConsecutiveDuplicates ? lastEntryIndex : -1, out entryIndex);
                        if (entry == null || entry.tile == null) continue;
                        lastEntryIndex = entryIndex;

                        int jitterX = band.maxJitterXCells > 0 ? RandomRange(-band.maxJitterXCells, band.maxJitterXCells + 1) : 0;
                        int placeY = band.baseYOffset + RandomRange(band.yOffsetRange.x, band.yOffsetRange.y + 1);
                        var pos = new Vector3Int(x + jitterX + entry.cellOffset.x, placeY + entry.cellOffset.y, 0);

                        if (!targetTm.HasTile(pos))
                        {
                            PlaceStyledTile(targetTm, pos, entry.tile, band.allowFlipX, band.flipXChance, band.scaleRange, band.tintColorA, band.tintColorB);
                            totalParallaxPlaced++;
                        }
                    }
                }
            }
        }

        // 2. Subtle Foreground Framing (left start boundary pillar + high non-obstructing overhangs)
        PopulateForegroundFraming(minX);
    }

    private void PopulateForegroundFraming(int minX)
    {
        ForegroundFrameSettings frame = styleProfile.foregroundFrame;
        if (frame == null || !frame.enabled || frame.frameTile == null || foregroundTilemap == null)
            return;

        // Start boundary framing pillar (matches SampleScene x=-15..-14)
        if (frame.buildStartBoundaryPillar)
        {
            int pillarEndX = minX - 1;
            int pillarStartX = pillarEndX - (frame.pillarWidthCells - 1);
            int baseY = -styleProfile.terrainSkin.baseGroundDepth;
            int pillarTopY = baseY + frame.pillarHeightCells;
            for (int x = pillarStartX; x <= pillarEndX; x++)
            {
                for (int y = baseY; y < pillarTopY; y++)
                {
                    foregroundTilemap.SetTile(new Vector3Int(x, y, 0), frame.frameTile);
                }
            }

            UpdateStartBoundaryWallCollider(pillarStartX, pillarEndX, baseY, pillarTopY);
        }
        else
        {
            RemoveStartBoundaryWallCollider();
        }

        // High valley overhangs kept strictly above gameplay jump headroom
        if (frame.buildValleyOverhangs)
        {
            int minClearance = Mathf.Max(frame.minClearanceAboveGroundCells, styleProfile.readability.minHeadroomAboveWalkableCells);
            for (int i = 0; i < terrainMap.gaps.Count; i++)
            {
                GapSpan gap = terrainMap.gaps[i];
                if (gap.Width < frame.minValleySpanCells) continue;
                if (RandomValue() > frame.overhangChance) continue;

                int topWalkY = gap.floorY;
                for (int x = gap.startX; x <= gap.endX; x++)
                {
                    if (terrainMap.TryGetHighestWalkableY(x, out int wy) && wy > topWalkY)
                        topWalkY = wy;
                }

                int overhangY = topWalkY + minClearance;
                for (int x = gap.startX; x <= gap.endX; x++)
                {
                    for (int t = 0; t < frame.overhangThicknessCells; t++)
                    {
                        foregroundTilemap.SetTile(new Vector3Int(x, overhangY + t, 0), frame.frameTile);
                    }
                }
            }
        }
    }

    private void UpdateStartBoundaryWallCollider(int pillarStartX, int pillarEndX, int baseY, int pillarTopY)
    {
        if (foregroundTilemap == null) return;

        Transform existing = transform.Find(StartBoundaryWallName);
        GameObject wallGo;
        if (existing != null)
        {
            wallGo = existing.gameObject;
        }
        else
        {
            wallGo = new GameObject(StartBoundaryWallName);
            wallGo.transform.SetParent(transform, false);
        }

        wallGo.layer = groundTilemap != null ? groundTilemap.gameObject.layer : gameObject.layer;

        startBoundaryWallCollider = wallGo.GetComponent<BoxCollider2D>();
        if (startBoundaryWallCollider == null)
        {
            startBoundaryWallCollider = wallGo.AddComponent<BoxCollider2D>();
        }

        Vector3 minWorld = foregroundTilemap.CellToWorld(new Vector3Int(pillarStartX, baseY, 0));
        Vector3 maxWorld = foregroundTilemap.CellToWorld(new Vector3Int(pillarEndX + 1, pillarTopY, 0));
        Vector2 size = new Vector2(Mathf.Abs(maxWorld.x - minWorld.x), Mathf.Abs(maxWorld.y - minWorld.y));
        Vector3 center = new Vector3((minWorld.x + maxWorld.x) * 0.5f, (minWorld.y + maxWorld.y) * 0.5f, 0f);

        wallGo.transform.position = center;
        startBoundaryWallCollider.isTrigger = false;
        startBoundaryWallCollider.offset = Vector2.zero;
        startBoundaryWallCollider.size = size;

#if !UNITY_SERVER
        if (Application.isPlaying)
        {
            ClampCameraConfinerToStartWall(Mathf.Min(minWorld.x, maxWorld.x));
        }
#endif
    }

    private void ClampCameraConfinerToStartWall(float wallOuterLeftWorldX)
    {
#if UNITY_SERVER
        return;
#else
        // Multi-room safety: only update the local client's Cinemachine confiner for this client's own room.
        int myRoomId = GetRoomId();
        if (myRoomId != RoomEntity.UnassignedRoomId &&
            NetworkManager.Singleton != null &&
            NetworkManager.Singleton.LocalClient != null &&
            NetworkManager.Singleton.LocalClient.PlayerObject != null)
        {
            var localRoomEntity = NetworkManager.Singleton.LocalClient.PlayerObject.GetComponent<RoomEntity>();
            if (localRoomEntity != null && localRoomEntity.EffectiveRoomId != myRoomId)
            {
                return;
            }
        }

        CinemachineCamera vcam = GameController.Instance != null ? GameController.Instance.model.virtualCamera : null;
        if (vcam == null) return;

        var confiner = vcam.GetComponent<CinemachineConfiner2D>();
        if (confiner == null || !(confiner.BoundingShape2D is PolygonCollider2D poly)) return;

        Transform polyTransform = poly.transform;
        Vector2 cellSize = GetCellSize();
        float roomMaxWorldX = wallOuterLeftWorldX + Mathf.Max(80f, (levelLength + 40) * cellSize.x);
        float minWorldX = wallOuterLeftWorldX;
        bool changed = false;

        for (int p = 0; p < poly.pathCount; p++)
        {
            Vector2[] path = poly.GetPath(p);
            if (path == null || path.Length == 0) continue;

            float polyMinX = float.PositiveInfinity;
            float polyMaxX = float.NegativeInfinity;
            for (int i = 0; i < path.Length; i++)
            {
                float wx = polyTransform.TransformPoint(path[i]).x;
                if (wx < polyMinX) polyMinX = wx;
                if (wx > polyMaxX) polyMaxX = wx;
            }

            // If this room sits at a spatial grid offset far from the default confiner polygon, shift X bounds into this room.
            float shiftX = (polyMaxX < minWorldX || polyMinX > roomMaxWorldX)
                ? (minWorldX - polyMinX)
                : 0f;

            bool pathChanged = false;
            for (int i = 0; i < path.Length; i++)
            {
                Vector3 worldPt = polyTransform.TransformPoint(path[i]);
                float newX = worldPt.x + shiftX;
                if (newX < minWorldX) newX = minWorldX;
                if (shiftX != 0f && worldPt.x >= polyMaxX - 0.01f && newX < roomMaxWorldX) newX = roomMaxWorldX;

                if (!Mathf.Approximately(newX, worldPt.x))
                {
                    worldPt.x = newX;
                    Vector3 localPt = polyTransform.InverseTransformPoint(worldPt);
                    path[i] = new Vector2(localPt.x, localPt.y);
                    pathChanged = true;
                }
            }
            if (pathChanged)
            {
                poly.SetPath(p, path);
                changed = true;
            }
        }

        if (changed)
        {
            Physics2D.SyncTransforms();
            confiner.InvalidateBoundingShapeCache();
        }
#endif
    }

    private void RemoveStartBoundaryWallCollider()
    {
        Transform existing = transform.Find(StartBoundaryWallName);
        if (existing != null)
        {
            if (Application.isPlaying) Destroy(existing.gameObject);
            else DestroyImmediate(existing.gameObject);
        }
        startBoundaryWallCollider = null;
    }

    private void PlaceStyledTile(
        Tilemap targetTm,
        Vector3Int pos,
        TileBase tile,
        bool allowFlipX,
        float flipXChance,
        Vector2 scaleRange,
        Color colorA,
        Color colorB)
    {
        targetTm.SetTile(pos, tile);
        targetTm.SetTileFlags(pos, TileFlags.None);

        bool flipX = allowFlipX && RandomValue() < flipXChance;
        float scale = RandomRange(scaleRange.x, scaleRange.y);
        Matrix4x4 mat = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(flipX ? -scale : scale, scale, 1f));
        targetTm.SetTransformMatrix(pos, mat);
        targetTm.SetColor(pos, Color.Lerp(colorA, colorB, RandomValue()));
    }

    private void Pass4_LegacyFallbackClouds()
    {
        if (cloudTile == null) return;
        Tilemap cloudTm = farBackgroundTilemap != null ? farBackgroundTilemap : backgroundTilemap;
        if (cloudTm == null) return;

        // Spaced by 7 cells horizontally (cloud sprite is ~6.4 cells wide at 0.4 cellSize).
        for (int x = 0; x < levelLength + 20; x += 7)
        {
            if (RandomValue() < cloudFrequency)
            {
                int y = currentY + RandomRange(6, 16);
                Vector3Int pos = new Vector3Int(x + RandomRange(0, 3), y, 0);
                if (groundTilemap == null || !groundTilemap.HasTile(pos))
                {
                    cloudTm.SetTile(pos, cloudTile);
                    totalParallaxPlaced++;
                }
            }
        }
    }

    #endregion

    #region Pass 5: Collectible Token Arcs

    private void Pass5_PopulateTokenArcs()
    {
        if (styleProfile == null || styleProfile.tokenArcs == null) return;
        TokenArcSettings cfg = styleProfile.tokenArcs;
        if (!cfg.enabled || cfg.tokenPrefab == null || groundTilemap == null) return;

        Transform root = GetOrCreateTokensContainer(out TokenController tokenController);
        Vector2 cellSize = GetCellSize();
        var spawned = new List<TokenInstance>();

        // 1. Hovering tokens above floating platforms
        for (int p = 0; p < terrainMap.floatingPlatforms.Count && spawned.Count < cfg.maxTokensPerLevel; p++)
        {
            if (RandomValue() > cfg.platformArcChance) continue;

            SurfaceSpan plat = terrainMap.floatingPlatforms[p];
            for (int x = plat.startX; x <= plat.endX && spawned.Count < cfg.maxTokensPerLevel; x++)
            {
                Vector3 pos = groundTilemap.CellToWorld(new Vector3Int(x, plat.y, 0))
                    + new Vector3(cellSize.x * 0.5f, cellSize.y + cfg.platformTokenHeightWorld, 0f);
                SpawnTokenAt(cfg.tokenPrefab, pos, root, spawned);
            }
        }

        // 2. Parabolic guiding arcs over open gaps (skipping gaps spanned by a floating platform)
        for (int g = 0; g < terrainMap.gaps.Count && spawned.Count < cfg.maxTokensPerLevel; g++)
        {
            GapSpan gap = terrainMap.gaps[g];
            if (gap.Width < cfg.minGapWidthCells) continue;
            if (HasFloatingPlatformOverlapping(gap)) continue;
            if (RandomValue() > cfg.gapArcChance) continue;

            Vector3 startWorld = groundTilemap.CellToWorld(new Vector3Int(gap.startX, gap.floorY, 0))
                + new Vector3(0f, cellSize.y + 0.35f, 0f);
            Vector3 endWorld = groundTilemap.CellToWorld(new Vector3Int(gap.endX + 1, gap.floorY, 0))
                + new Vector3(0f, cellSize.y + 0.35f, 0f);

            int count = Mathf.Clamp(cfg.tokensPerGapArc, 3, 7);
            for (int i = 0; i < count && spawned.Count < cfg.maxTokensPerLevel; i++)
            {
                float t = count > 1 ? i / (float)(count - 1) : 0.5f;
                float parabola = 4f * t * (1f - t);
                Vector3 pos = Vector3.Lerp(startWorld, endWorld, t);
                pos.y += parabola * cfg.gapArcPeakHeightWorld;
                SpawnTokenAt(cfg.tokenPrefab, pos, root, spawned);
            }
        }

        spawnedTokens.Clear();
        spawnedTokens.AddRange(spawned);
        totalTokensPlaced = spawned.Count;

        if (tokenController != null)
        {
            tokenController.RegisterTokens(spawned.ToArray());
        }

        // Wire networked collection sync and replay already-collected indices (late-join safe).
        for (int i = 0; i < spawnedTokens.Count; i++)
        {
            TokenInstance tok = spawnedTokens[i];
            if (tok == null) continue;
            tok.tokenIndex = i;
            tok.onCollectedCallback = idx =>
            {
                if (IsSpawned)
                {
                    if (IsServer)
                    {
                        if (!collectedTokenIndices.Contains(idx))
                            collectedTokenIndices.Add(idx);
                    }
                    else
                    {
                        NotifyTokenCollectedServerRpc(idx);
                    }
                }
            };
        }

        if (IsSpawned && collectedTokenIndices.Count > 0)
        {
            for (int i = 0; i < collectedTokenIndices.Count; i++)
            {
                ApplyTokenCollectedByIndex(collectedTokenIndices[i]);
            }
        }
    }

    #region Pass 6: Static & Patrolling Networked Enemies

    private readonly struct EnemyPlacementPlan
    {
        public readonly Vector3 spawnWorld;
        public readonly bool isPatrolling;
        public readonly Vector2 patrolStart;
        public readonly Vector2 patrolEnd;
        public readonly float speed;
        public readonly int spanWidthCells;
        public readonly bool hasClearance;

        public EnemyPlacementPlan(
            Vector3 spawnWorld,
            bool isPatrolling,
            Vector2 patrolStart,
            Vector2 patrolEnd,
            float speed,
            int spanWidthCells,
            bool hasClearance)
        {
            this.spawnWorld = spawnWorld;
            this.isPatrolling = isPatrolling;
            this.patrolStart = patrolStart;
            this.patrolEnd = patrolEnd;
            this.speed = speed;
            this.spanWidthCells = spanWidthCells;
            this.hasClearance = hasClearance;
        }
    }

    private List<EnemyPlacementPlan> PlanEnemies()
    {
        var plans = new List<EnemyPlacementPlan>();
        if (styleProfile == null || styleProfile.enemies == null || groundTilemap == null) return plans;
        EnemySpawnSettings cfg = styleProfile.enemies;
        if (!cfg.enabled || cfg.enemyPrefab == null || cfg.maxEnemies <= 0) return plans;

        int minE = Mathf.Clamp(cfg.minEnemies, 0, cfg.maxEnemies);
        int targetCount = RandomRange(minE, cfg.maxEnemies + 1);
        if (targetCount <= 0) return plans;

        // Gather eligible wide flat ground spans away from spawn & goal.
        var eligible = new List<SurfaceSpan>();
        for (int i = 0; i < terrainMap.surfaceSpans.Count; i++)
        {
            SurfaceSpan s = terrainMap.surfaceSpans[i];
            if (s.isFloating || s.isStartArea || s.isGoalArea || s.isRampStep) continue;
            if (s.Width < cfg.minSpanWidthCells) continue;

            int midX = (s.startX + s.endX) / 2;
            if (Mathf.Abs(midX - terrainMap.spawnX) < cfg.minDistanceFromSpawnCells) continue;
            if (terrainMap.hasGoalAnchor && Mathf.Abs(midX - terrainMap.goalX) < cfg.minDistanceFromGoalCells) continue;
            eligible.Add(s);
        }

        if (eligible.Count == 0) return plans;

        // Compute enemy foot-to-pivot vertical offset from prefab SpriteRenderer bounds.
        float footOffset = cfg.footOffsetWorld;
        var sr = cfg.enemyPrefab.GetComponentInChildren<SpriteRenderer>();
        if (sr != null && sr.sprite != null)
        {
            footOffset += (sr.sprite.bounds.center.y - sr.sprite.bounds.min.y) * Mathf.Abs(cfg.enemyPrefab.transform.localScale.y);
        }
        // Account for collider bottom offset if tightly tucked
        Vector2 cellSize = GetCellSize();
        int lastPlacedX = int.MinValue / 2;

        // Deterministically stride across eligible spans for natural even distribution
        int stride = Mathf.Max(1, eligible.Count / targetCount);
        for (int pass = 0; pass < 2 && plans.Count < targetCount; pass++)
        {
            for (int i = 0; i < eligible.Count && plans.Count < targetCount; i += (pass == 0 ? stride : 1))
            {
                SurfaceSpan s = eligible[i];
                int centerX = (s.startX + s.endX) / 2;
                if (pass == 0 && Mathf.Abs(centerX - lastPlacedX) < cfg.minSpacingBetweenEnemiesCells) continue;
                if (pass == 1 && IsSpanAlreadyPlanned(plans, groundTilemap.CellToWorld(new Vector3Int(centerX, s.y, 0)).x, cellSize.x * 4f)) continue;

                int pad = Mathf.Clamp(cfg.edgePaddingCells, 1, Mathf.Max(1, (s.Width - 1) / 2));
                int leftCell = s.startX + pad;
                int rightCell = s.endX - pad;

                float surfaceTopY = groundTilemap.CellToWorld(new Vector3Int(centerX, s.y, 0)).y + cellSize.y;
                float worldY = surfaceTopY + footOffset;

                bool patrolling = (rightCell - leftCell >= 2) && RandomValue() < cfg.patrollingChance;
                Vector2 startW = new Vector2(groundTilemap.CellToWorld(new Vector3Int(leftCell, s.y, 0)).x + cellSize.x * 0.5f, worldY);
                Vector2 endW = new Vector2(groundTilemap.CellToWorld(new Vector3Int(rightCell, s.y, 0)).x + cellSize.x * 0.5f, worldY);
                Vector3 spawnW = patrolling
                    ? new Vector3(Mathf.Lerp(startW.x, endW.x, RandomValue()), worldY, 0f)
                    : new Vector3(groundTilemap.CellToWorld(new Vector3Int(centerX, s.y, 0)).x + cellSize.x * 0.5f, worldY, 0f);

                plans.Add(new EnemyPlacementPlan(
                    spawnW,
                    patrolling,
                    patrolling ? startW : new Vector2(spawnW.x, spawnW.y),
                    patrolling ? endW : new Vector2(spawnW.x, spawnW.y),
                    cfg.patrolSpeed * RandomRange(0.85f, 1.15f),
                    s.Width,
                    s.Width >= 5));

                lastPlacedX = centerX;
            }
        }

        return plans;
    }

    private bool IsSpanAlreadyPlanned(List<EnemyPlacementPlan> plans, float worldX, float minWorldDist)
    {
        for (int i = 0; i < plans.Count; i++)
        {
            if (Mathf.Abs(plans[i].spawnWorld.x - worldX) < minWorldDist)
                return true;
        }
        return false;
    }

    private void Pass6_SpawnEnemies(List<EnemyPlacementPlan> plans)
    {
        spawnedEnemies.Clear();
        if (plans == null || plans.Count == 0 || styleProfile == null || styleProfile.enemies == null) return;
        GameObject prefab = styleProfile.enemies.enemyPrefab;
        if (prefab == null) return;

        bool isServerLive = IsNetworkServerListening();
        // Clients must NOT locally instantiate networked enemies — NGO replicates them from the server!
        if (IsSpawned && !IsServer) return;

        Transform parent = isServerLive ? null : GetOrCreateEnemiesContainer();
        int roomId = GetRoomId();
        Vector3 roomOrigin = GetRoomOrigin();

        for (int i = 0; i < plans.Count; i++)
        {
            EnemyPlacementPlan p = plans[i];
            Vector2 patrolStartLocal = p.patrolStart - (Vector2)roomOrigin;
            Vector2 patrolEndLocal = p.patrolEnd - (Vector2)roomOrigin;

            GameObject go;
            EnemyController enemy;
            if (isServerLive && MultiRoomManager.Instance != null && roomId != RoomEntity.UnassignedRoomId)
            {
                var prefabNetObj = prefab.GetComponent<NetworkObject>();
                if (prefabNetObj == null)
                {
                    Debug.LogError($"[LevelGenerator] Enemy prefab '{prefab.name}' is missing NetworkObject!");
                    continue;
                }

                // Pre-instantiate via SpawnInRoom helper so RoomEntity & visibility are configured before Spawn().
                go = Instantiate(prefab, p.spawnWorld, Quaternion.identity);
                go.name = p.isPatrolling ? $"Enemy_Patrol_R{roomId}_{i}" : $"Enemy_Static_R{roomId}_{i}";

                enemy = go.GetComponent<EnemyController>();
                if (enemy != null)
                {
                    enemy.ConfigureServerSide(p.isPatrolling, patrolStartLocal, patrolEndLocal, p.speed, coordinatesAreRoomLocal: true);
                    enemy.onDefeatedServerCallback = () =>
                    {
                        if (IsServer) totalEnemiesDefeated.Value++;
                    };
                    spawnedEnemies.Add(enemy);
                }

                var enemyRoomEntity = go.GetComponent<RoomEntity>();
                if (enemyRoomEntity != null) enemyRoomEntity.PreAssignRoom(roomId);

                var spawnedNetObj = go.GetComponent<NetworkObject>();
                if (spawnedNetObj != null)
                {
                    spawnedNetObj.Spawn(destroyWithScene: false);
                    if (enemyRoomEntity != null) enemyRoomEntity.SetRoom(roomId);
                    MultiRoomManager.Instance.RegisterRoomObject(roomId, spawnedNetObj);
                }
            }
            else
            {
                go = Instantiate(prefab, p.spawnWorld, Quaternion.identity, parent);
                go.name = p.isPatrolling ? $"Enemy_Patrol_{i}" : $"Enemy_Static_{i}";

                enemy = go.GetComponent<EnemyController>();
                if (enemy != null)
                {
                    enemy.ConfigureServerSide(p.isPatrolling, patrolStartLocal, patrolEndLocal, p.speed, coordinatesAreRoomLocal: true);
                    spawnedEnemies.Add(enemy);
                }

                if (isServerLive)
                {
                    if (gameObject.scene.IsValid() && go.scene != gameObject.scene)
                    {
                        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, gameObject.scene);
                    }
                    if (enemy != null)
                    {
                        enemy.onDefeatedServerCallback = () =>
                        {
                            if (IsServer) totalEnemiesDefeated.Value++;
                        };
                    }
                    if (NetworkManager.Singleton.NetworkConfig != null &&
                        NetworkManager.Singleton.NetworkConfig.Prefabs != null &&
                        !NetworkManager.Singleton.NetworkConfig.Prefabs.Contains(prefab))
                    {
                        Debug.LogError($"[LevelGenerator] Enemy prefab '{prefab.name}' is NOT registered in NetworkManager.NetworkConfig.Prefabs! Clients will not see spawned enemies.");
                    }
                    var netObj = go.GetComponent<NetworkObject>();
                    if (netObj != null) netObj.Spawn();
                }
            }

            totalEnemiesPlaced++;
            if (p.isPatrolling) patrollingEnemyCount++;
            else staticEnemyCount++;
        }
    }

    private Transform GetOrCreateEnemiesContainer()
    {
        Transform root = generatedPropsRoot;
        if (root == null)
        {
            Transform found = transform.Find("GeneratedProps");
            if (found == null)
            {
                var rGo = new GameObject("GeneratedProps");
                rGo.transform.SetParent(transform, false);
                found = rGo.transform;
            }
            generatedPropsRoot = found;
            root = found;
        }

        Transform enemiesTr = root.Find("Enemies");
        if (enemiesTr == null)
        {
            var go = new GameObject("Enemies");
            go.transform.SetParent(root, false);
            enemiesTr = go.transform;
        }
        return enemiesTr;
    }

    #endregion

    private bool HasFloatingPlatformOverlapping(GapSpan gap)
    {
        for (int i = 0; i < terrainMap.floatingPlatforms.Count; i++)
        {
            SurfaceSpan p = terrainMap.floatingPlatforms[i];
            if (p.startX <= gap.endX && p.endX >= gap.startX)
                return true;
        }
        return false;
    }

    private void SpawnTokenAt(GameObject prefab, Vector3 worldPos, Transform parent, List<TokenInstance> list)
    {
        GameObject go = Instantiate(prefab, worldPos, Quaternion.identity, parent);
        go.name = $"Token_{list.Count}";
        var inst = go.GetComponent<TokenInstance>();
        if (inst != null)
        {
            list.Add(inst);
        }
    }

    private Transform GetOrCreateTokensContainer(out TokenController controller)
    {
        Transform root = generatedPropsRoot;
        if (root == null)
        {
            Transform found = transform.Find("GeneratedProps");
            if (found == null)
            {
                var rGo = new GameObject("GeneratedProps");
                rGo.transform.SetParent(transform, false);
                found = rGo.transform;
            }
            generatedPropsRoot = found;
            root = found;
        }

        Transform tokensTr = root.Find("Tokens");
        if (tokensTr == null)
        {
            var go = new GameObject("Tokens");
            go.transform.SetParent(root, false);
            tokensTr = go.transform;
        }

        controller = tokensTr.GetComponent<TokenController>();
        if (controller == null)
        {
            controller = tokensTr.gameObject.AddComponent<TokenController>();
        }
        return tokensTr;
    }

    #endregion

    #region Layer Styling & Hierarchy Helpers

    private void ApplyLayerStylingFromProfile()
    {
        if (styleProfile == null || styleProfile.readability == null || !styleProfile.readability.applyLayerStylingOnGenerate)
            return;

        if (styleProfile.applySkyColorToCamera && Application.isPlaying && Camera.main != null)
        {
            Camera.main.backgroundColor = styleProfile.skyBackgroundColor;
        }

        ApplyLayerToTilemap(LevelRenderLayer.FarBackground, farBackgroundTilemap);
        ApplyLayerToTilemap(LevelRenderLayer.Background, backgroundTilemap);
        ApplyLayerToTilemap(LevelRenderLayer.PlayableLevel, groundTilemap);
        ApplyLayerToTilemap(LevelRenderLayer.Decoratives, decorativeTilemap);
        ApplyLayerToTilemap(LevelRenderLayer.Foreground, foregroundTilemap);
    }

    private void ApplyLayerToTilemap(LevelRenderLayer layer, Tilemap tm)
    {
        if (tm == null) return;
        LayerStyleSettings cfg = styleProfile.GetLayerSettings(layer);
        if (cfg == null) return;

        tm.color = cfg.tintColor;

        Vector3 lp = tm.transform.localPosition;
        bool zChanged = !Mathf.Approximately(lp.z, cfg.zOffset);
        if (zChanged)
        {
            lp.z = cfg.zOffset;
            tm.transform.localPosition = lp;
        }

        TilemapRenderer tmr = tm.GetComponent<TilemapRenderer>();
        if (tmr != null)
        {
            tmr.sortingLayerName = cfg.sortingLayerName;
            tmr.sortingOrder = cfg.sortingOrder;
            if (cfg.materialOverride != null)
            {
                tmr.sharedMaterial = cfg.materialOverride;
            }
        }

        ParallaxLayer parallax = tm.GetComponent<ParallaxLayer>();
        if (cfg.useParallax && parallax != null)
        {
            parallax.movementScale = cfg.parallaxMovementScale;
            if (zChanged) parallax.ResetBaseline();
        }
    }

    private Tilemap ResolveTilemap(LevelRenderLayer layer)
    {
        switch (layer)
        {
            case LevelRenderLayer.FarBackground:
                return farBackgroundTilemap != null ? farBackgroundTilemap : backgroundTilemap;
            case LevelRenderLayer.Background:
                return backgroundTilemap;
            case LevelRenderLayer.PlayableLevel:
                return groundTilemap;
            case LevelRenderLayer.Decoratives:
                return decorativeTilemap != null ? decorativeTilemap : groundTilemap;
            case LevelRenderLayer.Foreground:
                return foregroundTilemap;
            default:
                return decorativeTilemap;
        }
    }

    private Transform GetOrCreateLayerPropContainer(LevelRenderLayer layer)
    {
        if (layerPropContainers.TryGetValue(layer, out Transform existing) && existing != null)
            return existing;

        Transform root = generatedPropsRoot;
        if (root == null)
        {
            Transform found = transform.Find("GeneratedProps");
            if (found != null)
            {
                root = found;
            }
            else
            {
                var go = new GameObject("GeneratedProps");
                go.transform.SetParent(transform, false);
                root = go.transform;
            }
            generatedPropsRoot = root;
        }

        string childName = $"Props_{layer}";
        Transform container = root.Find(childName);
        if (container == null)
        {
            var go = new GameObject(childName);
            go.transform.SetParent(root, false);
            container = go.transform;
        }

        layerPropContainers[layer] = container;
        return container;
    }

    private void RefreshAllTilemapBounds()
    {
        if (groundTilemap != null)
        {
            groundTilemap.CompressBounds();
            var composite = groundTilemap.GetComponent<CompositeCollider2D>();
            if (composite != null) composite.GenerateGeometry();
        }
        if (backgroundTilemap != null) backgroundTilemap.CompressBounds();
        if (farBackgroundTilemap != null) farBackgroundTilemap.CompressBounds();
        if (foregroundTilemap != null) foregroundTilemap.CompressBounds();
        if (decorativeTilemap != null) decorativeTilemap.CompressBounds();
    }

    #endregion

    #region Utility & Cleanup

    private float ResolvePivotToVisibleBottom(WeightedPropEntry entry, Vector2 cellSize)
    {
        if (entry.pivotToVisibleBottomWorld > 0f)
            return entry.pivotToVisibleBottomWorld;

        if (entry.tile is Tile t && t.sprite != null)
            return t.sprite.bounds.center.y - t.sprite.bounds.min.y;

        if (entry.prefab != null)
        {
            var sr = entry.prefab.GetComponentInChildren<SpriteRenderer>();
            if (sr != null && sr.sprite != null)
                return (sr.sprite.bounds.center.y - sr.sprite.bounds.min.y) * Mathf.Abs(entry.prefab.transform.localScale.y);
        }

        return (entry.heightCells * cellSize.y) * 0.5f;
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

    private TileBase PickWeightedTile(List<WeightedTileEntry> entries, TileBase fallback)
    {
        if (entries == null || entries.Count == 0) return fallback;

        float total = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i] != null && entries[i].tile != null)
                total += entries[i].weight;
        }
        if (total <= 0f) return fallback;

        float r = RandomRange(0f, total);
        float acc = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            WeightedTileEntry e = entries[i];
            if (e == null || e.tile == null) continue;
            acc += e.weight;
            if (r <= acc) return e.tile;
        }
        return fallback;
    }

    private WeightedPropEntry PickWeightedProp(List<WeightedPropEntry> entries)
    {
        return PickWeightedPropIndex(entries, -1, out _);
    }

    private WeightedPropEntry PickWeightedPropIndex(List<WeightedPropEntry> entries, int avoidIndex, out int selectedIndex)
    {
        selectedIndex = -1;
        if (entries == null || entries.Count == 0) return null;

        int validCount = 0;
        float total = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i] != null && entries[i].IsValid)
            {
                validCount++;
                if (i != avoidIndex) total += entries[i].weight;
            }
        }

        // Fall back to allowing avoidIndex if it is the only valid entry.
        bool ignoreAvoid = (validCount <= 1 || total <= 0f);
        if (ignoreAvoid)
        {
            total = 0f;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] != null && entries[i].IsValid)
                    total += entries[i].weight;
            }
        }
        if (total <= 0f) return null;

        float r = RandomRange(0f, total);
        float acc = 0f;
        for (int i = 0; i < entries.Count; i++)
        {
            WeightedPropEntry e = entries[i];
            if (e == null || !e.IsValid) continue;
            if (!ignoreAvoid && i == avoidIndex) continue;
            acc += e.weight;
            if (r <= acc)
            {
                selectedIndex = i;
                return e;
            }
        }
        return null;
    }

    private bool IsNetworkServerListening()
    {
        return NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsServer;
    }

    private void SpawnEndGoal()
    {
        if (endGoalPrefab != null && groundTiles.Count > 2)
        {
            Vector2 cellSize = GetCellSize();
            Vector3Int goalCell = groundTiles[groundTiles.Count - 3];
            // Place center-top of the ground tile, then lift by prefab bottom-to-pivot distance so feet sit flush.
            Vector3 surfaceTopCenter = groundTilemap.CellToWorld(goalCell) + new Vector3(cellSize.x * 0.5f, cellSize.y, 0f);
            float bottomOffset = 0.55f;
            var sr = endGoalPrefab.GetComponentInChildren<SpriteRenderer>();
            if (sr != null && sr.sprite != null)
            {
                bottomOffset = (sr.sprite.bounds.extents.y - sr.sprite.bounds.center.y) * Mathf.Abs(endGoalPrefab.localScale.y);
            }
            Vector3 goalWorld = surfaceTopCenter + new Vector3(0f, bottomOffset, 0f);

            int roomId = GetRoomId();
            NetworkObject prefabNetObj = endGoalPrefab.GetComponent<NetworkObject>();
            if (MultiRoomManager.Instance != null && roomId != RoomEntity.UnassignedRoomId && prefabNetObj != null)
            {
                NetworkObject spawned = MultiRoomManager.SpawnInRoom(prefabNetObj, roomId, goalWorld, Quaternion.identity);
                endGoal = spawned != null ? spawned.transform : null;
            }
            else
            {
                endGoal = Instantiate(endGoalPrefab, goalWorld, Quaternion.identity);
                var netObj = endGoal.GetComponent<NetworkObject>();
                if (netObj != null) netObj.Spawn();
            }
        }
    }

    float RandomValue() => (float)sysRandom.NextDouble();

    int RandomRange(int min, int max) => max > min ? sysRandom.Next(min, max) : min;

    float RandomRange(float min, float max) => (float)(min + (max - min) * sysRandom.NextDouble());

    public void ClearAllTilemaps()
    {
        if (groundTilemap != null) groundTilemap.ClearAllTiles();
        if (backgroundTilemap != null) backgroundTilemap.ClearAllTiles();
        if (farBackgroundTilemap != null) farBackgroundTilemap.ClearAllTiles();
        if (foregroundTilemap != null) foregroundTilemap.ClearAllTiles();
        if (decorativeTilemap != null) decorativeTilemap.ClearAllTiles();
        RemoveStartBoundaryWallCollider();

        groundTiles.Clear();
        terrainMap.Clear();
        spawnedTokens.Clear();
        plannedEnemySpans.Clear();
        levelLength = 0;
        totalPropsPlaced = 0;
        totalParallaxPlaced = 0;
        totalTokensPlaced = 0;
        totalEnemiesPlaced = 0;
        staticEnemyCount = 0;
        patrollingEnemyCount = 0;

        bool canServerDespawn = IsNetworkServerListening() && !NetworkManager.Singleton.ShutdownInProgress;

        // Despawn & clear networked enemies cleanly
        for (int i = spawnedEnemies.Count - 1; i >= 0; i--)
        {
            EnemyController enemy = spawnedEnemies[i];
            if (enemy == null) continue;
            if (canServerDespawn)
            {
                var netObj = enemy.GetComponent<NetworkObject>();
                if (netObj != null && netObj.IsSpawned) netObj.Despawn(destroy: true);
                else Destroy(enemy.gameObject);
            }
            else if (!Application.isPlaying)
            {
                DestroyImmediate(enemy.gameObject);
            }
            else
            {
                Destroy(enemy.gameObject);
            }
        }
        spawnedEnemies.Clear();

        if (canServerDespawn && IsSpawned)
        {
            collectedTokenIndices.Clear();
            totalEnemiesDefeated.Value = 0;
        }

        // Destroy generated prefab props cleanly in both EditMode and PlayMode
        Transform propsRoot = generatedPropsRoot != null ? generatedPropsRoot : transform.Find("GeneratedProps");
        if (propsRoot != null)
        {
            for (int i = propsRoot.childCount - 1; i >= 0; i--)
            {
                Transform child = propsRoot.GetChild(i);
                for (int j = child.childCount - 1; j >= 0; j--)
                {
                    GameObject go = child.GetChild(j).gameObject;
                    if (Application.isPlaying) Destroy(go);
                    else DestroyImmediate(go);
                }
                var tc = child.GetComponent<TokenController>();
                if (tc != null) tc.RegisterTokens(System.Array.Empty<TokenInstance>());
            }
        }
        layerPropContainers.Clear();

        if (endGoal != null)
        {
            if (canServerDespawn)
            {
                NetworkObject netObj = endGoal.GetComponent<NetworkObject>();
                if (netObj != null && netObj.IsSpawned)
                    netObj.Despawn(destroy: true);
                else
                    Destroy(endGoal.gameObject);
            }
            else if (!Application.isPlaying)
            {
                DestroyImmediate(endGoal.gameObject);
            }
            else
            {
                Destroy(endGoal.gameObject);
            }
            endGoal = null;
        }
    }

    #endregion
}
