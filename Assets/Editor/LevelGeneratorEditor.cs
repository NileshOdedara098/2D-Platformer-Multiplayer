using System.Collections.Generic;
using Platformer.Generation;
using UnityEditor;
using UnityEngine;
using UnityEngine.Tilemaps;

[CustomEditor(typeof(LevelGenerator))]
public class LevelGeneratorEditor : Editor
{
    private const string DefaultProfileAssetPath = "Assets/Data/SampleSceneVisualStyle.asset";
    private bool showDebugOptions = true;

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        LevelGenerator generator = (LevelGenerator)target;

        GUILayout.Space(12);
        EditorGUILayout.LabelField("4-Pass Procedural Controls", EditorStyles.boldLabel);

        // Quick-setup warnings for GamePlay.unity migration
        if (generator.styleProfile == null)
        {
            EditorGUILayout.HelpBox(
                "No LevelVisualStyleProfile assigned — generator will use legacy fallback plants/clouds. " +
                "Click 'Create SampleScene Style Profile' below to auto-build and wire one from Assets/Tiles/.",
                MessageType.Info);
        }

        if (generator.farBackgroundTilemap == null)
        {
            EditorGUILayout.HelpBox(
                "farBackgroundTilemap is unassigned. Assign the 'FarBackground' child Tilemap under Grid " +
                "so mountains and distant clouds sort behind Background (-2 vs -1).",
                MessageType.Warning);
        }

        GUILayout.Space(6);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Generate Level", GUILayout.Height(30)))
        {
            Undo.RecordObject(generator, "Generate Level");
            generator.RegenerateWithSeed(generator.editorPreviewSeed);
            EditorUtility.SetDirty(generator);
        }

        if (GUILayout.Button("Random Seed", GUILayout.Height(30), GUILayout.Width(110)))
        {
            Undo.RecordObject(generator, "Random Seed & Generate Level");
            generator.editorPreviewSeed = System.Environment.TickCount & 0x7FFFFFFF;
            generator.RegenerateWithSeed(generator.editorPreviewSeed);
            EditorUtility.SetDirty(generator);
        }

        if (GUILayout.Button("Clear Level", GUILayout.Height(30), GUILayout.Width(95)))
        {
            Undo.RecordObject(generator, "Clear Level");
            generator.ClearAllTilemaps();
            generator.levelGenerated = false;
            EditorUtility.SetDirty(generator);
        }
        EditorGUILayout.EndHorizontal();

        GUILayout.Space(4);
        if (GUILayout.Button("Create & Assign SampleScene Style Profile", GUILayout.Height(24)))
        {
            LevelVisualStyleProfile profile = CreateOrLoadSampleSceneStyleProfile();
            Undo.RecordObject(generator, "Assign SampleScene Style Profile");
            generator.styleProfile = profile;
            EditorUtility.SetDirty(generator);
        }

        GUILayout.Space(8);
        showDebugOptions = EditorGUILayout.Foldout(showDebugOptions, "Generation Telemetry & Debug");
        if (showDebugOptions)
        {
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("Last Seed Used", generator.LastSeedUsed.ToString());
            EditorGUILayout.LabelField("Level Length (cells)", generator.levelLength.ToString());
            EditorGUILayout.LabelField("Ground Top Cells", generator.groundTiles.Count.ToString());
            EditorGUILayout.LabelField("Flat Spans / Gaps / Floating", $"{generator.FlatSpanCount} / {generator.GapCount} / {generator.FloatingPlatformCount}");
            EditorGUILayout.LabelField("Props Placed (Pass 3)", generator.TotalPropsPlaced.ToString());
            EditorGUILayout.LabelField("Parallax Elements (Pass 4)", generator.TotalParallaxPlaced.ToString());
            EditorGUILayout.LabelField("Tokens Placed (Pass 5)", generator.TotalTokensPlaced.ToString());
            EditorGUILayout.LabelField("Enemies (Pass 6: Static / Patrol)", $"{generator.TotalEnemiesPlaced} ({generator.StaticEnemyCount} / {generator.PatrollingEnemyCount})");

            if (generator.LastVerificationReport != null)
            {
                MessageType mt = generator.LastVerificationReport.passed ? MessageType.Info : MessageType.Error;
                EditorGUILayout.HelpBox($"Reachability: {generator.LastVerificationReport}", mt);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Verify Reachability"))
            {
                var rep = generator.VerifyCurrentLevel();
                Debug.Log($"[LevelGenerator] Reachability Check -> {rep}");
            }
            if (GUILayout.Button("Print Level Info"))
            {
                Debug.Log(
                    $"[LevelGenerator] seed={generator.LastSeedUsed}, length={generator.levelLength}, " +
                    $"groundTops={generator.groundTiles.Count}, spans={generator.FlatSpanCount}, " +
                    $"gaps={generator.GapCount}, floating={generator.FloatingPlatformCount}, " +
                    $"props={generator.TotalPropsPlaced}, parallax={generator.TotalParallaxPlaced}, " +
                    $"tokens={generator.TotalTokensPlaced}, enemies={generator.TotalEnemiesPlaced} ({generator.StaticEnemyCount} static / {generator.PatrollingEnemyCount} patrol)");
            }
            EditorGUILayout.EndHorizontal();
            EditorGUI.indentLevel--;
        }
    }

    [MenuItem("Tools/Platformer/Create SampleScene Visual Style Profile")]
    public static LevelVisualStyleProfile CreateOrLoadSampleSceneStyleProfile()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Data"))
        {
            AssetDatabase.CreateFolder("Assets", "Data");
        }

        LevelVisualStyleProfile existing = AssetDatabase.LoadAssetAtPath<LevelVisualStyleProfile>(DefaultProfileAssetPath);
        LevelVisualStyleProfile profile = existing != null
            ? existing
            : ScriptableObject.CreateInstance<LevelVisualStyleProfile>();

        PopulateFromSampleSceneAudit(profile);

        if (existing == null)
        {
            AssetDatabase.CreateAsset(profile, DefaultProfileAssetPath);
        }
        else
        {
            EditorUtility.SetDirty(profile);
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Selection.activeObject = profile;
        Debug.Log($"[LevelGeneratorEditor] SampleScene visual style profile saved to {DefaultProfileAssetPath}.");
        return profile;
    }

    private static void PopulateFromSampleSceneAudit(LevelVisualStyleProfile profile)
    {
        profile.styleName = "Hand-Drawn Meadow (SampleScene)";
        profile.applySkyColorToCamera = true;
        profile.ApplySampleSceneLayerDefaults();

        TileBase ground = LoadTile("TileGround");
        TileBase groundTop = LoadTile("TileGroundTop");
        TileBase groundDark = LoadTile("TileGroundDark");
        TileBase floatLeft = LoadTile("TileFloatingLeftEdge");
        TileBase floatMid = LoadTile("TileFloatingTileMiddle");
        TileBase floatRight = LoadTile("TileFloatingRightEdge");
        TileBase plant = LoadTile("plant");
        TileBase fence = LoadTile("fence");
        TileBase tree = LoadTile("tree");
        TileBase house = LoadTile("house");
        TileBase cloud = LoadTile("cloud");
        TileBase mountains = LoadTile("mountains");
        TileBase midground = LoadTile("midground");
        TileBase midgroundFiller = LoadTile("MidgroundFiller");
        TileBase hillside = LoadTile("hillside");
        TileBase shortBuilding = LoadTile("ShortBuilding");
        TileBase tallBuilding = LoadTile("TallBuilding");

        // Pass 2: Terrain Skinning
        profile.terrainSkin = new TerrainSkinSettings
        {
            groundTopTiles = groundTop != null ? new List<WeightedTileEntry> { new WeightedTileEntry { tile = groundTop, weight = 1f } } : new List<WeightedTileEntry>(),
            groundFillTiles = ground != null ? new List<WeightedTileEntry> { new WeightedTileEntry { tile = ground, weight = 1f } } : new List<WeightedTileEntry>(),
            floatingLeftEdgeTile = floatLeft,
            floatingMiddleTile = floatMid,
            floatingRightEdgeTile = floatRight,
            floatingSingleTile = floatMid,
            baseGroundDepth = 16,
            enableOrganicDepthVariation = false,
            depthJitterCells = 0,
            enableGroundTintJitter = false,
            groundTintVariance = 0f,
            // Disabled: blocky dark-blue TileGroundDark rectangles looked unnatural behind gaps.
            enableBackgroundCliffBackdrop = false,
            backgroundBackdropTile = groundDark,
            backdropHorizontalPadding = 0,
            backdropRiseAboveFloor = 0
        };

        // Pass 3: Context-Aware Prop Dressing (exact measured PNG alpha bounds from Assets/Environment/Sprites/)
        profile.propRules = new List<PropPlacementRule>
        {
            // Hero Goal Landmark (house flanked by grounded trees & plants, matching SampleScene ref_end_house)
            new PropPlacementRule
            {
                ruleName = "Goal Landmark House Cluster",
                enabled = true,
                context = PropSurfaceContext.GoalLandmark,
                targetLayer = LevelRenderLayer.Decoratives,
                primaryEntries = house != null
                    ? new List<WeightedPropEntry>
                    {
                        new WeightedPropEntry { tile = house, weight = 1f, widthCells = 6.7f, heightCells = 5.0f, pivotToVisibleBottomWorld = 1.000f }
                    }
                    : new List<WeightedPropEntry>(),
                accentEntries = CreateEntries(
                    (tree, 1.2f, 2.8f, 5.1f, 1.004f, 0),
                    (plant, 1.5f, 1.1f, 1.0f, 0.1933f, 0)),
                spawnChance = 1f,
                minSpacingCells = 1,
                maxSpacingCells = 1,
                enableClustering = false,
                clusterMinCount = 1,
                clusterMaxCount = 1,
                clusterRadiusCells = 6,
                accentSpawnChance = 0.85f,
                maxAccentsPerAnchor = 3,
                autoSnapBottomToSurface = true,
                surfaceSnapOffsetY = -0.02f,
                requiredFlatSpanCells = 1,
                minDistanceFromLedgeEdge = 0,
                minDistanceFromSpawn = 0,
                minDistanceFromGoal = 0,
                allowFlipX = false,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            },

            // Trees (anchor props spaced generously + flanked by grounded plant accents)
            new PropPlacementRule
            {
                ruleName = "Flat Ground Trees",
                enabled = true,
                context = PropSurfaceContext.FlatGround,
                targetLayer = LevelRenderLayer.Decoratives,
                primaryEntries = CreateEntries((tree, 1f, 2.8f, 5.1f, 1.004f, 0)),
                accentEntries = CreateEntries((plant, 1f, 1.1f, 1.0f, 0.1933f, 0)),
                spawnChance = 0.48f,
                minSpacingCells = 14,
                maxSpacingCells = 24,
                enableClustering = false,
                clusterRadiusCells = 3,
                accentSpawnChance = 0.7f,
                maxAccentsPerAnchor = 2,
                autoSnapBottomToSurface = true,
                surfaceSnapOffsetY = -0.02f,
                requiredFlatSpanCells = 5,
                minDistanceFromLedgeEdge = 2,
                minDistanceFromSpawn = 3,
                minDistanceFromGoal = 14,
                allowFlipX = true,
                flipXChance = 0.35f,
                scaleRange = new Vector2(0.90f, 1.12f),
                tintColorA = new Color(0.96f, 0.98f, 0.96f, 1f),
                tintColorB = Color.white
            },

            // Single Isolated Fences (no long stretched runs, exact 12px transparent bottom compensation)
            new PropPlacementRule
            {
                ruleName = "Flat Ground Single Fences",
                enabled = true,
                context = PropSurfaceContext.FlatGround,
                targetLayer = LevelRenderLayer.Decoratives,
                primaryEntries = CreateEntries((fence, 1f, 3.0f, 1.4f, 0.203f, 0)),
                spawnChance = 0.38f,
                minSpacingCells = 16,
                maxSpacingCells = 30,
                enableClustering = false,
                clusterMinCount = 1,
                clusterMaxCount = 1,
                clusterStepCells = 0,
                clusterRadiusCells = 0,
                autoSnapBottomToSurface = true,
                surfaceSnapOffsetY = -0.015f,
                requiredFlatSpanCells = 6,
                minDistanceFromLedgeEdge = 2,
                minDistanceFromSpawn = 3,
                minDistanceFromGoal = 14,
                allowFlipX = false,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            },

            // Ground Foliage Scatter (flipXChance = 0.26 matching 7/27 flips in SampleScene)
            new PropPlacementRule
            {
                ruleName = "Flat Ground Plants",
                enabled = true,
                context = PropSurfaceContext.FlatGround,
                targetLayer = LevelRenderLayer.Decoratives,
                primaryEntries = CreateEntries((plant, 1f, 1.1f, 1.0f, 0.1933f, 0)),
                spawnChance = 0.26f,
                minSpacingCells = 4,
                maxSpacingCells = 10,
                enableClustering = true,
                clusterMinCount = 1,
                clusterMaxCount = 2,
                clusterStepCells = 2,
                clusterRadiusCells = 2,
                autoSnapBottomToSurface = true,
                surfaceSnapOffsetY = -0.02f,
                requiredFlatSpanCells = 3,
                minDistanceFromLedgeEdge = 1,
                minDistanceFromSpawn = 2,
                minDistanceFromGoal = 5,
                allowFlipX = true,
                flipXChance = 0.26f,
                scaleRange = new Vector2(0.85f, 1.15f),
                tintColorA = new Color(0.94f, 0.98f, 0.94f, 1f),
                tintColorB = Color.white
            }
        };

        // Pass 4: Parallax Bands (horizon heights calibrated to GamePlay.unity y=0 terrain)
        profile.parallaxBands = new List<ParallaxBandRule>
        {
            new ParallaxBandRule
            {
                bandName = "Far Mountains Horizon",
                enabled = true,
                mode = ParallaxBandMode.TiledHorizon,
                targetLayer = LevelRenderLayer.FarBackground,
                entries = CreateEntries((mountains, 1f, 75f, 20.2f, 4.04f, 0)),
                padLeftCells = 24,
                padRightCells = 75,
                baseYOffset = 0,
                yOffsetRange = new Vector2Int(0, 0),
                spacingCells = 75,
                spawnChance = 1f,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            },
            new ParallaxBandRule
            {
                bandName = "Far Sky Clouds",
                enabled = true,
                mode = ParallaxBandMode.ScatteredSky,
                targetLayer = LevelRenderLayer.FarBackground,
                entries = CreateEntries((cloud, 1f, 6.4f, 1.7f, 0.35f, 0)),
                padLeftCells = 20,
                padRightCells = 40,
                baseYOffset = 10,
                yOffsetRange = new Vector2Int(-2, 3),
                spacingCells = 18,
                maxJitterXCells = 4,
                spawnChance = 0.65f,
                allowFlipX = true,
                flipXChance = 0.5f,
                scaleRange = new Vector2(0.88f, 1.12f),
                tintColorA = new Color(0.95f, 0.97f, 1f, 0.95f),
                tintColorB = Color.white
            },
            new ParallaxBandRule
            {
                bandName = "Midground Rolling Hills + Filler",
                enabled = true,
                mode = ParallaxBandMode.TiledHorizon,
                targetLayer = LevelRenderLayer.Background,
                entries = CreateEntries((midground, 1f, 50f, 8.2f, 1.645f, 0)),
                belowHorizonFillerTile = midgroundFiller,
                fillerBottomY = -43,
                fillerTopOffsetCells = -2,
                padLeftCells = 24,
                padRightCells = 60,
                baseYOffset = 0,
                yOffsetRange = new Vector2Int(0, 0),
                spacingCells = 50,
                spawnChance = 1f,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            },
            new ParallaxBandRule
            {
                bandName = "Midground Clouds",
                enabled = true,
                mode = ParallaxBandMode.ScatteredSky,
                targetLayer = LevelRenderLayer.Background,
                entries = CreateEntries((cloud, 1f, 6.4f, 1.7f, 0.35f, 0)),
                padLeftCells = 24,
                padRightCells = 40,
                baseYOffset = 15,
                yOffsetRange = new Vector2Int(-2, 3),
                spacingCells = 20,
                maxJitterXCells = 5,
                spawnChance = 0.55f,
                allowFlipX = true,
                flipXChance = 0.5f,
                scaleRange = new Vector2(0.92f, 1.12f),
                tintColorA = new Color(0.93f, 0.96f, 1f, 0.92f),
                tintColorB = Color.white
            },
            new ParallaxBandRule
            {
                bandName = "Start-Town Urban Skyline",
                enabled = true,
                mode = ParallaxBandMode.AccentCluster,
                targetLayer = LevelRenderLayer.Background,
                startZoneOnly = true,
                startZoneWidthCells = 24,
                avoidConsecutiveDuplicates = true,
                entries = CreateEntries(
                    (shortBuilding, 1.5f, 7.0f, 8.8f, 1.75f, 0),
                    (tallBuilding, 1.2f, 8.8f, 12.8f, 2.56f, 2)),
                padLeftCells = 2,
                padRightCells = 0,
                baseYOffset = 4,
                yOffsetRange = new Vector2Int(0, 0),
                spacingCells = 9,
                maxJitterXCells = 1,
                spawnChance = 0.9f,
                allowFlipX = true,
                flipXChance = 0.5f,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            },
            new ParallaxBandRule
            {
                bandName = "Background Hillside Accents (Disabled)",
                enabled = false,
                mode = ParallaxBandMode.AccentCluster,
                targetLayer = LevelRenderLayer.Background,
                entries = CreateEntries((hillside, 1f, 17.5f, 3.6f, 0.71f, 0)),
                padLeftCells = 10,
                padRightCells = 30,
                baseYOffset = -2,
                yOffsetRange = new Vector2Int(-1, 1),
                spacingCells = 85,
                maxJitterXCells = 8,
                spawnChance = 0.2f,
                allowFlipX = true,
                flipXChance = 0.5f,
                scaleRange = Vector2.one,
                tintColorA = Color.white,
                tintColorB = Color.white
            }
        };

        // Pass 4: Foreground Framing (clean left start boundary pillar; no floating valley overhangs)
        profile.foregroundFrame = new ForegroundFrameSettings
        {
            enabled = true,
            frameTile = ground,
            buildStartBoundaryPillar = true,
            pillarWidthCells = 2,
            pillarHeightCells = 28,
            buildValleyOverhangs = false,
            overhangChance = 0f,
            minValleySpanCells = 10,
            overhangThicknessCells = 3,
            minClearanceAboveGroundCells = 10
        };

        // Pass 5: Collectible Token Arcs (mirrors SampleScene curved coin arcs)
        GameObject tokenPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Token.prefab");
        profile.tokenArcs = new TokenArcSettings
        {
            enabled = true,
            tokenPrefab = tokenPrefab,
            gapArcChance = 0.75f,
            platformArcChance = 0.65f,
            minGapWidthCells = 2,
            tokensPerGapArc = 5,
            gapArcPeakHeightWorld = 1.25f,
            platformTokenHeightWorld = 0.55f,
            maxTokensPerLevel = 80
        };

        // Pass 6: Networked Static & Patrolling Enemies (3..5 per level, safe stomp/avoid margins)
        GameObject enemyPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Enemy.prefab");
        profile.enemies = new EnemySpawnSettings
        {
            enabled = true,
            enemyPrefab = enemyPrefab,
            minEnemies = 3,
            maxEnemies = 5,
            patrollingChance = 0.6f,
            patrolSpeed = 1.15f,
            minSpanWidthCells = 7,
            edgePaddingCells = 2,
            minDistanceFromSpawnCells = 12,
            minDistanceFromGoalCells = 10,
            minSpacingBetweenEnemiesCells = 16,
            // Exact measured EnemyIdle.png bottom transparent padding (-0.26 wu) + subtle -0.015 grass tuck.
            footOffsetWorld = -0.275f
        };

        // Math Reachability Verification (MovementSimulator-driven)
        profile.reachabilityVerification = new ReachabilitySettings
        {
            enabled = true,
            maxGenerationAttempts = 6,
            horizontalSafetyFactor = 0.88f,
            verticalSafetyFactor = 0.90f,
            verifyEnemyClearance = true
        };

        // Readability Safeguards
        profile.readability = new ReadabilitySettings
        {
            landingEdgeClearanceCells = 1,
            minHeadroomAboveWalkableCells = 8,
            spawnSafeZoneCells = 2,
            goalSafeZoneCells = 1,
            maxPropsPerLevel = 250,
            applyLayerStylingOnGenerate = true,
            warnOnCollidingPropTiles = true
        };
    }

    private static TileBase LoadTile(string assetName)
    {
        return AssetDatabase.LoadAssetAtPath<TileBase>($"Assets/Tiles/{assetName}.asset");
    }

    private static List<WeightedPropEntry> CreateEntries(params (TileBase tile, float weight, float w, float h, float pivotToVisBot, int offsetY)[] items)
    {
        var list = new List<WeightedPropEntry>();
        foreach (var item in items)
        {
            if (item.tile == null) continue;
            list.Add(new WeightedPropEntry
            {
                tile = item.tile,
                weight = item.weight,
                widthCells = item.w,
                heightCells = item.h,
                pivotToVisibleBottomWorld = item.pivotToVisBot,
                cellOffset = new Vector3Int(0, item.offsetY, 0)
            });
        }
        return list;
    }
}
