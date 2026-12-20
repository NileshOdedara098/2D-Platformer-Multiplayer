using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Platformer.Generation
{
    /// <summary>
    /// Target visual layer container used by <see cref="LevelVisualStyleProfile"/> rules.
    /// Maps directly to the Tilemap / hierarchy layers established in SampleScene.unity.
    /// </summary>
    public enum LevelRenderLayer
    {
        FarBackground = 0,
        Background = 1,
        PlayableLevel = 2,
        Decoratives = 3,
        Foreground = 4
    }

    /// <summary>
    /// Surface/spatial context that constrains where a prop rule is permitted to spawn.
    /// </summary>
    public enum PropSurfaceContext
    {
        FlatGround = 0,
        LedgeEdge = 1,
        WallSurface = 2,
        Ceiling = 3,
        MidgroundFloating = 4,
        ForegroundFrame = 5,
        GoalLandmark = 6
    }

    /// <summary>
    /// Placement strategy for multi-layered parallax scenery bands.
    /// </summary>
    public enum ParallaxBandMode
    {
        TiledHorizon = 0,
        ScatteredSky = 1,
        AccentCluster = 2
    }

    /// <summary>
    /// Visual and parallax configuration for a single rendering layer.
    /// Defaults reflect the exact values extracted from Assets/Scenes/SampleScene.unity.
    /// </summary>
    [Serializable]
    public class LayerStyleSettings
    {
        [Tooltip("Target layer slot.")]
        public LevelRenderLayer layer = LevelRenderLayer.PlayableLevel;

        [Tooltip("Unity Sorting Layer name (TagManager.asset currently defines 'Default').")]
        public string sortingLayerName = "Default";

        [Tooltip("Order in Layer used for back-to-front draw sorting.")]
        public int sortingOrder = 0;

        [Tooltip("Z depth offset applied to the layer container's local position.")]
        public float zOffset = 0f;

        [Tooltip("Color tint applied to the Tilemap or layer sprite container for atmospheric perspective.")]
        public Color tintColor = Color.white;

        [Tooltip("Movement multiplier written to ParallaxLayer (position = camera.position * movementScale).")]
        public Vector3 parallaxMovementScale = Vector3.zero;

        [Tooltip("Whether this layer updates a ParallaxLayer component on its Tilemap/container.")]
        public bool useParallax = false;

        [Range(0f, 2f)]
        [Tooltip("Global density scalar multiplied against spawn probabilities targeting this layer.")]
        public float spawnDensity = 1f;

        [Tooltip("Optional override Tilemap material (leave empty to keep the scene's URP Sprite-Unlit-Default material).")]
        public Material materialOverride;
    }

    /// <summary>
    /// Weighted tile entry used for terrain skinning variants.
    /// </summary>
    [Serializable]
    public class WeightedTileEntry
    {
        public TileBase tile;

        [Min(0.01f)]
        public float weight = 1f;
    }

    /// <summary>
    /// Weighted prop asset supporting either a TileBase (batched on Tilemap) or a GameObject prefab
    /// (instantiated under the layer's generated container hierarchy).
    /// </summary>
    [Serializable]
    public class WeightedPropEntry
    {
        [Tooltip("Tile asset placed on the target Tilemap (zero extra draw calls via Tilemap batching).")]
        public TileBase tile;

        [Tooltip("Optional prefab spawned under generatedPropsRoot if Tile is not assigned.")]
        public GameObject prefab;

        [Min(0.01f)]
        public float weight = 1f;

        [Min(0.25f)]
        [Tooltip("Visual width in grid cells (e.g., tree ≈ 2.8, fence ≈ 3.0, house ≈ 6.7, plant ≈ 1.1 at 0.4 cellSize).")]
        public float widthCells = 1f;

        [Min(0.25f)]
        [Tooltip("Visual height in grid cells (e.g., tree ≈ 5.1, fence ≈ 1.4, house ≈ 5.0, plant ≈ 1.0 at 0.4 cellSize).")]
        public float heightCells = 1f;

        [Min(0f)]
        [Tooltip("Exact distance in world units from sprite pivot to its lowest non-transparent pixel (0 = auto-derive from SpriteRenderer/tile sprite bounds).")]
        public float pivotToVisibleBottomWorld = 0f;

        [Tooltip("Base cell offset applied after surface snapping.")]
        public Vector3Int cellOffset = Vector3Int.zero;

        [Tooltip("Fine local offset in world units applied via Tilemap matrix or Transform position.")]
        public Vector2 localOffsetWorld = Vector2.zero;

        public bool IsValid => tile != null || prefab != null;
    }

    /// <summary>
    /// Pass 2 terrain skinning palette and organic edge/depth rules.
    /// </summary>
    [Serializable]
    public class TerrainSkinSettings
    {
        [Header("Main Ground Tiles (Empty = fallback to LevelGenerator fields)")]
        public List<WeightedTileEntry> groundTopTiles = new();
        public List<WeightedTileEntry> groundFillTiles = new();

        [Header("Floating Platform Tiles")]
        public TileBase floatingLeftEdgeTile;
        public TileBase floatingMiddleTile;
        public TileBase floatingRightEdgeTile;
        [Tooltip("Optional 1-cell-wide floating platform cap.")]
        public TileBase floatingSingleTile;

        [Header("Organic Depth & Cliff Silhouettes")]
        [Min(1)]
        [Tooltip("Base vertical fill depth below TileGroundTop (GamePlay.unity uses 10).")]
        public int baseGroundDepth = 10;

        [Tooltip("Adds deterministic vertical depth wobble along the bottom edge of terrain columns.")]
        public bool enableOrganicDepthVariation = true;

        [Range(0, 6)]
        public int depthJitterCells = 3;

        [Header("Subtle Ground Value Jitter")]
        public bool enableGroundTintJitter = false;

        [Range(0f, 0.15f)]
        [Tooltip("Subtle brightness jitter applied to deep fill tiles to reduce flat grid repetition.")]
        public float groundTintVariance = 0.04f;

        [Header("Background Cave / Cliff Backdrop")]
        [Tooltip("Paints recessed silhouette tiles (TileGroundDark) behind deep valleys/cliffs on the Background layer.")]
        public bool enableBackgroundCliffBackdrop = true;
        public TileBase backgroundBackdropTile;

        [Min(0)]
        [Tooltip("Extra horizontal margin in cells around valleys/cliffs for recessed backdrop silhouettes.")]
        public int backdropHorizontalPadding = 4;

        [Min(0)]
        [Tooltip("How many cells above the local valley floor the recessed silhouette rises.")]
        public int backdropRiseAboveFloor = 6;
    }

    /// <summary>
    /// Context-aware prop dressing rule supporting Poisson-like spacing, anchor+accent clustering,
    /// surface bottom-snapping, and deterministic visual variation.
    /// </summary>
    [Serializable]
    public class PropPlacementRule
    {
        public string ruleName = "New Prop Rule";
        public bool enabled = true;
        public PropSurfaceContext context = PropSurfaceContext.FlatGround;
        public LevelRenderLayer targetLayer = LevelRenderLayer.Decoratives;

        [Header("Assets")]
        public List<WeightedPropEntry> primaryEntries = new();
        [Tooltip("Optional smaller surrounding accents spawned near each anchor (e.g., plants around a tree).")]
        public List<WeightedPropEntry> accentEntries = new();

        [Header("Density & Spacing (Cells)")]
        [Range(0f, 1f)]
        public float spawnChance = 0.3f;

        [Min(0)]
        [Tooltip("Minimum horizontal distance between anchor placements (Poisson-like spacing).")]
        public int minSpacingCells = 4;

        [Min(0)]
        [Tooltip("Maximum stride when scanning candidate slots (0 = scan every valid cell).")]
        public int maxSpacingCells = 12;

        [Header("Natural Clustering")]
        public bool enableClustering = false;

        [Min(1)]
        public int clusterMinCount = 1;

        [Min(1)]
        public int clusterMaxCount = 2;

        [Min(0)]
        [Tooltip("Fixed step stride between members of a contiguous cluster (e.g., 3 for seamless fence runs). 0 = use clusterRadiusCells.")]
        public int clusterStepCells = 0;

        [Min(0)]
        [Tooltip("Radius in cells around an anchor for scattered cluster members and accents.")]
        public int clusterRadiusCells = 4;

        [Range(0f, 1f)]
        public float accentSpawnChance = 0.5f;

        [Min(0)]
        public int maxAccentsPerAnchor = 2;

        [Header("Surface Snapping & Edge Safety")]
        [Tooltip("Automatically offsets Y so the bottom edge of multi-cell sprites rests flush on the walkable top cell.")]
        public bool autoSnapBottomToSurface = true;

        [Tooltip("Fine vertical adjustment in world units after snapping (negative embeds slightly into the grass edge).")]
        public float surfaceSnapOffsetY = -0.015f;

        [Min(1)]
        [Tooltip("Minimum contiguous flat surface width required for this rule to place.")]
        public int requiredFlatSpanCells = 1;

        [Min(0)]
        [Tooltip("Keeps props away from take-off/landing ledge edges (unless context is LedgeEdge).")]
        public int minDistanceFromLedgeEdge = 1;

        [Min(0)]
        public int minDistanceFromSpawn = 2;

        [Min(0)]
        public int minDistanceFromGoal = 2;

        [Min(1)]
        public int clearVerticalCells = 1;

        public bool avoidOverlapOnLayer = true;

        [Header("Variation (Seeded PRNG)")]
        public bool allowFlipX = false;

        [Range(0f, 1f)]
        public float flipXChance = 0.25f;

        public bool allowFlipY = false;

        public Vector2 scaleRange = Vector2.one;
        public Vector2 rotationRangeDeg = Vector2.zero;
        public Vector2 localJitterWorld = Vector2.zero;

        [Header("Subtle Tint Jitter")]
        public Color tintColorA = Color.white;
        public Color tintColorB = Color.white;
    }

    /// <summary>
    /// Pass 4 parallax background band or framing layer rule.
    /// </summary>
    [Serializable]
    public class ParallaxBandRule
    {
        public string bandName = "Parallax Band";
        public bool enabled = true;
        public ParallaxBandMode mode = ParallaxBandMode.TiledHorizon;
        public LevelRenderLayer targetLayer = LevelRenderLayer.Background;

        [Header("Assets")]
        public List<WeightedPropEntry> entries = new();

        [Tooltip("Optional filler tile painted strictly beneath tiled horizon sprites (e.g., MidgroundFiller below midground).")]
        public TileBase belowHorizonFillerTile;

        [Tooltip("Bottom Y cell coordinate filled by belowHorizonFillerTile.")]
        public int fillerBottomY = -43;

        [Tooltip("How many cells below the band anchor Y the filler starts (prevents peeking above hill curves).")]
        public int fillerTopOffsetCells = -2;

        [Header("Bounds & Spacing (Cells)")]
        [Tooltip("Extra cells painted past the left edge of the level bounds.")]
        public int padLeftCells = 20;

        [Tooltip("Extra cells painted past the right edge of the level bounds.")]
        public int padRightCells = 40;

        [Tooltip("Base Y cell coordinate relative to the level's starting Y.")]
        public int baseYOffset = -6;

        [Tooltip("Limit this band strictly to the starting town zone (matches SampleScene urban opening).")]
        public bool startZoneOnly = false;

        [Min(1)]
        [Tooltip("Horizontal span in cells from level start when startZoneOnly is enabled.")]
        public int startZoneWidthCells = 28;

        [Tooltip("Avoid placing the same entry index twice consecutively (e.g., prevents identical adjacent buildings).")]
        public bool avoidConsecutiveDuplicates = false;

        [Tooltip("Random vertical drift step range across band segments or sky scatter.")]
        public Vector2Int yOffsetRange = new Vector2Int(0, 0);

        [Min(1)]
        [Tooltip("Horizontal repeat step for TiledHorizon (e.g., 75 for mountains, 50 for midground) or minimum spacing for ScatteredSky.")]
        public int spacingCells = 50;

        [Min(0)]
        public int maxJitterXCells = 4;

        [Range(0f, 1f)]
        public float spawnChance = 1f;

        [Header("Variation")]
        public bool allowFlipX = false;

        [Range(0f, 1f)]
        public float flipXChance = 0.25f;

        public Vector2 scaleRange = Vector2.one;
        public Color tintColorA = Color.white;
        public Color tintColorB = Color.white;
    }

    /// <summary>
    /// Pass 4 subtle foreground framing rules (left boundary pillar, high cave-lip overhangs).
    /// </summary>
    [Serializable]
    public class ForegroundFrameSettings
    {
        public bool enabled = true;
        public TileBase frameTile;

        [Tooltip("Places a tall dark/solid edge pillar just left of spawn to anchor the start of the frame.")]
        public bool buildStartBoundaryPillar = true;

        [Min(1)]
        public int pillarWidthCells = 2;

        [Min(4)]
        public int pillarHeightCells = 24;

        [Tooltip("Occasionally frames wide deep valleys with a high non-colliding overhang lip far above jump apex.")]
        public bool buildValleyOverhangs = true;

        [Range(0f, 1f)]
        public float overhangChance = 0.35f;

        [Min(3)]
        public int minValleySpanCells = 10;

        [Min(2)]
        public int overhangThicknessCells = 3;

        [Min(6)]
        [Tooltip("Minimum vertical clearance above walkable ground so overhangs never obscure jump sightlines.")]
        public int minClearanceAboveGroundCells = 10;
    }

    /// <summary>
    /// Pass 5 deterministic collectible token arc placement (mirrors SampleScene.unity curved coin arcs).
    /// </summary>
    [Serializable]
    public class TokenArcSettings
    {
        public bool enabled = true;

        [Tooltip("Token prefab (e.g., Assets/Prefabs/Token.prefab) animated in batch by TokenController.")]
        public GameObject tokenPrefab;

        [Range(0f, 1f)]
        [Tooltip("Chance to place a parabolic guiding token arc over a gap.")]
        public float gapArcChance = 0.7f;

        [Range(0f, 1f)]
        [Tooltip("Chance to place a hovering row of tokens above a floating platform.")]
        public float platformArcChance = 0.65f;

        [Min(1)]
        public int minGapWidthCells = 2;

        [Range(3, 7)]
        public int tokensPerGapArc = 5;

        [Min(0.4f)]
        [Tooltip("Peak height in world units above the gap takeoff surface.")]
        public float gapArcPeakHeightWorld = 1.25f;

        [Min(0.3f)]
        [Tooltip("Vertical clearance in world units above floating platform tops.")]
        public float platformTokenHeightWorld = 0.55f;

        [Min(8)]
        [Tooltip("Hard cap on generated tokens per level.")]
        public int maxTokensPerLevel = 80;
    }

    /// <summary>
    /// Pass 6 deterministic enemy spawning rules (static & patrolling networked enemies).
    /// </summary>
    [Serializable]
    public class EnemySpawnSettings
    {
        public bool enabled = true;

        [Tooltip("Networked enemy prefab (Assets/Prefabs/Enemy.prefab, registered in DefaultNetworkPrefabs).")]
        public GameObject enemyPrefab;

        [Min(0)]
        public int minEnemies = 3;

        [Min(0)]
        public int maxEnemies = 5;

        [Range(0f, 1f)]
        [Tooltip("Probability that a spawned enemy patrols back-and-forth instead of standing guard.")]
        public float patrollingChance = 0.6f;

        [Min(0.2f)]
        [Tooltip("Patrol travel speed in world units/sec (kept comfortably below player maxMoveSpeed = 4.2).")]
        public float patrolSpeed = 1.15f;

        [Min(4)]
        [Tooltip("Minimum flat ground span width (cells) required so players can safely avoid or stomp enemies.")]
        public int minSpanWidthCells = 7;

        [Min(1)]
        [Tooltip("Padding from span edges (cells) keeping patrol endpoints away from cliffs and steps.")]
        public int edgePaddingCells = 2;

        [Min(4)]
        public int minDistanceFromSpawnCells = 12;

        [Min(4)]
        public int minDistanceFromGoalCells = 10;

        [Min(6)]
        public int minSpacingBetweenEnemiesCells = 16;

        [Tooltip("Fine vertical placement adjustment in world units after snapping feet onto TileGroundTop.")]
        public float footOffsetWorld = 0f;
    }

    /// <summary>
    /// Player movement simulation settings used to mathematically verify level reachability.
    /// </summary>
    [Serializable]
    public class ReachabilitySettings
    {
        public bool enabled = true;

        [Range(1, 20)]
        [Tooltip("Maximum deterministic seed retry attempts if a layout fails reachability verification.")]
        public int maxGenerationAttempts = 6;

        [Range(0.5f, 1f)]
        [Tooltip("Fraction of simulated max horizontal jump distance required to pass a gap.")]
        public float horizontalSafetyFactor = 0.88f;

        [Range(0.5f, 1f)]
        [Tooltip("Fraction of simulated max jump apex height required to pass an upward step or platform.")]
        public float verticalSafetyFactor = 0.90f;

        [Tooltip("Ensures every enemy span provides clear headroom and jump-over clearance.")]
        public bool verifyEnemyClearance = true;
    }

    /// <summary>
    /// Gameplay readability safeguards enforced during Pass 3 & Pass 4.
    /// </summary>
    [Serializable]
    public class ReadabilitySettings
    {
        [Min(0)]
        [Tooltip("Clear zone in cells kept free of non-edge props around gap takeoff and landing lips.")]
        public int landingEdgeClearanceCells = 1;

        [Min(0)]
        [Tooltip("Keep foreground props strictly outside this vertical band above walkable ground.")]
        public int minHeadroomAboveWalkableCells = 8;

        [Min(0)]
        [Tooltip("Keep player spawn area uncluttered except intentional framing props.")]
        public int spawnSafeZoneCells = 2;

        [Min(0)]
        [Tooltip("Keep immediate goal trigger cell readable (flanked by GoalLandmark cluster).")]
        public int goalSafeZoneCells = 1;

        [Min(16)]
        [Tooltip("Hard upper cap on decorative prop instances per generated level.")]
        public int maxPropsPerLevel = 250;

        [Tooltip("Apply Sorting Layer, Order in Layer, tint color, and ParallaxLayer scale from this profile during generation.")]
        public bool applyLayerStylingOnGenerate = true;

        [Tooltip("Automatically emit a warning if a non-None collider TileBase is placed on a colliding Tilemap via a prop rule.")]
        public bool warnOnCollidingPropTiles = true;
    }

    /// <summary>
    /// Reusable, artist-tunable visual style profile replicating hand-authored composition rules
    /// extracted from SampleScene.unity while preserving deterministic seeded multiplayer sync.
    /// </summary>
    [CreateAssetMenu(fileName = "LevelVisualStyleProfile", menuName = "Platformer/Level Visual Style Profile")]
    public class LevelVisualStyleProfile : ScriptableObject
    {
        [Header("Style Identity & Atmosphere")]
        public string styleName = "Hand-Drawn Meadow (SampleScene)";

        [Tooltip("Reference sky color extracted from SampleScene.unity Main Camera (#CDDDF7).")]
        public Color skyBackgroundColor = new Color(0.802f, 0.868f, 0.972f, 1f);

        [Tooltip("If true, updates Camera.main.backgroundColor to skyBackgroundColor at runtime when generated.")]
        public bool applySkyColorToCamera = false;

        [Header("1. Layer Definitions")]
        public List<LayerStyleSettings> layers = new();

        [Header("2. Terrain Skinning")]
        public TerrainSkinSettings terrainSkin = new();

        [Header("3. Context-Aware Prop Dressing Rules")]
        public List<PropPlacementRule> propRules = new();

        [Header("4. Parallax Background Bands")]
        public List<ParallaxBandRule> parallaxBands = new();

        [Header("5. Foreground Framing")]
        public ForegroundFrameSettings foregroundFrame = new();

        [Header("6. Collectible Token Arcs (Pass 5)")]
        public TokenArcSettings tokenArcs = new();

        [Header("7. Networked Enemies (Pass 6)")]
        public EnemySpawnSettings enemies = new();

        [Header("8. Math Reachability Verification")]
        public ReachabilitySettings reachabilityVerification = new();

        [Header("9. Gameplay Readability Safeguards")]
        public ReadabilitySettings readability = new();

        /// <summary>
        /// Looks up layer style settings for the requested logical render layer.
        /// </summary>
        public LayerStyleSettings GetLayerSettings(LevelRenderLayer layer)
        {
            if (layers != null)
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    if (layers[i] != null && layers[i].layer == layer)
                        return layers[i];
                }
            }
            return null;
        }

        /// <summary>
        /// Populates default layer definitions matching the exact values audited from SampleScene.unity.
        /// Does not reference any asset GUIDs so it works safely in pure unit tests or new biomes.
        /// </summary>
        public void ApplySampleSceneLayerDefaults()
        {
            skyBackgroundColor = new Color(0.802f, 0.868f, 0.972f, 1f);
            layers = new List<LayerStyleSettings>
            {
                new LayerStyleSettings
                {
                    layer = LevelRenderLayer.FarBackground,
                    sortingLayerName = "Default",
                    sortingOrder = -2,
                    zOffset = 0f,
                    tintColor = new Color(0.837f, 0.840f, 0.849f, 1f),
                    useParallax = true,
                    // Note: ParallaxLayer computes camera.position * movementScale.
                    // Values match SampleScene.unity directly (Far=0.5, Mid=0.25).
                    parallaxMovementScale = new Vector3(0.5f, 0.5f, 0.5f),
                    spawnDensity = 1f
                },
                new LayerStyleSettings
                {
                    layer = LevelRenderLayer.Background,
                    sortingLayerName = "Default",
                    sortingOrder = -1,
                    zOffset = 0f,
                    tintColor = new Color(0.677f, 0.758f, 0.792f, 1f),
                    useParallax = true,
                    parallaxMovementScale = new Vector3(0.25f, 0.25f, 0.25f),
                    spawnDensity = 1f
                },
                new LayerStyleSettings
                {
                    layer = LevelRenderLayer.PlayableLevel,
                    sortingLayerName = "Default",
                    sortingOrder = 0,
                    zOffset = 0f,
                    tintColor = Color.white,
                    useParallax = false,
                    parallaxMovementScale = Vector3.zero,
                    spawnDensity = 1f
                },
                new LayerStyleSettings
                {
                    layer = LevelRenderLayer.Decoratives,
                    sortingLayerName = "Default",
                    sortingOrder = 0,
                    zOffset = 0f,
                    // White keeps props crisp & saturated like SampleScene.unity (where props lived on Level).
                    tintColor = Color.white,
                    useParallax = false,
                    parallaxMovementScale = Vector3.zero,
                    spawnDensity = 1f
                },
                new LayerStyleSettings
                {
                    layer = LevelRenderLayer.Foreground,
                    sortingLayerName = "Default",
                    sortingOrder = 5,
                    zOffset = 0f,
                    tintColor = Color.white,
                    useParallax = false,
                    parallaxMovementScale = Vector3.zero,
                    spawnDensity = 1f
                }
            };
        }

        private void OnValidate()
        {
            if (layers == null || layers.Count == 0)
            {
                ApplySampleSceneLayerDefaults();
            }

            if (propRules != null)
            {
                foreach (var rule in propRules)
                {
                    if (rule == null) continue;
                    rule.clusterMaxCount = Mathf.Max(rule.clusterMinCount, rule.clusterMaxCount);
                    if (rule.scaleRange.x <= 0f) rule.scaleRange.x = 1f;
                    if (rule.scaleRange.y < rule.scaleRange.x) rule.scaleRange.y = rule.scaleRange.x;
                }
            }

            if (parallaxBands != null)
            {
                foreach (var band in parallaxBands)
                {
                    if (band == null) continue;
                    if (band.scaleRange.x <= 0f) band.scaleRange.x = 1f;
                    if (band.scaleRange.y < band.scaleRange.x) band.scaleRange.y = band.scaleRange.x;
                    if (band.yOffsetRange.y < band.yOffsetRange.x) band.yOffsetRange.y = band.yOffsetRange.x;
                }
            }
        }
    }
}
