using System.Collections.Generic;
using Platformer.Movement;
using UnityEngine;

namespace Platformer.Generation
{
    /// <summary>
    /// Structured result of deterministic player-movement reachability verification.
    /// </summary>
    public sealed class ReachabilityReport
    {
        public bool passed = true;
        public string failureReason = string.Empty;
        public int attemptsUsed = 1;
        public int gapsChecked;
        public int platformsChecked;
        public int stepsChecked;
        public int enemiesChecked;
        public float maxJumpHeightWorld;
        public float maxHorizontalJumpWorld;
        public float worstGapMarginWorld = float.PositiveInfinity;
        public float worstHeightMarginWorld = float.PositiveInfinity;

        public override string ToString()
        {
            string gapM = float.IsInfinity(worstGapMarginWorld) ? "n/a" : $"{worstGapMarginWorld:F2}u";
            string hM = float.IsInfinity(worstHeightMarginWorld) ? "n/a" : $"{worstHeightMarginWorld:F2}u";
            return passed
                ? $"PASS (attempts={attemptsUsed}, gaps={gapsChecked}, platforms={platformsChecked}, steps={stepsChecked}, enemies={enemiesChecked}, minGapMargin={gapM}, minHeightMargin={hM})"
                : $"FAIL: {failureReason} (attempts={attemptsUsed})";
        }
    }

    /// <summary>
    /// Verifies that a generated <see cref="LevelTerrainMap"/> is mathematically traversable
    /// from spawn to goal using the exact tick-based <see cref="MovementSimulator"/> physics.
    /// </summary>
    public static class LevelReachabilityVerifier
    {
        public static ReachabilityReport Verify(
            LevelTerrainMap terrainMap,
            MovementConfig movementConfig,
            Vector2 cellSize,
            float fixedDeltaTime,
            ReachabilitySettings settings,
            IReadOnlyList<Vector2Int> enemySpans = null)
        {
            var report = new ReachabilityReport();
            if (terrainMap == null || terrainMap.surfaceSpans.Count == 0)
            {
                report.passed = false;
                report.failureReason = "Terrain map has no walkable surface spans.";
                return report;
            }

            MovementConfig cfg = movementConfig != null ? movementConfig : MovementConfig.CreateRuntimeDefault();
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : cfg.referenceFixedDeltaTime;
            float hSafety = settings != null ? Mathf.Clamp(settings.horizontalSafetyFactor, 0.5f, 1f) : 0.88f;
            float vSafety = settings != null ? Mathf.Clamp(settings.verticalSafetyFactor, 0.5f, 1f) : 0.90f;

            report.maxJumpHeightWorld = MovementSimulator.GetMaxJumpHeight(cfg, dt);
            report.maxHorizontalJumpWorld = MovementSimulator.GetMaxHorizontalJumpDistance(cfg, dt, includeCoyoteTime: false);

            float safeHorizontalWorld = report.maxHorizontalJumpWorld * hSafety;
            float safeVerticalWorld = report.maxJumpHeightWorld * vSafety;

            // 1. Verify spawn and goal anchors exist
            if (!terrainMap.hasGoalAnchor)
            {
                report.passed = false;
                report.failureReason = "Missing valid goal anchor.";
                return report;
            }

            // 2. Verify every consecutive surface transition (gap or upward step) along the main ground path
            for (int i = 0; i < terrainMap.surfaceSpans.Count - 1; i++)
            {
                SurfaceSpan a = terrainMap.surfaceSpans[i];
                SurfaceSpan b = terrainMap.surfaceSpans[i + 1];

                int gapCells = b.startX - a.endX - 1;
                int dyCells = b.y - a.y;
                float elevationWorld = dyCells * cellSize.y;

                if (gapCells > 0)
                {
                    report.gapsChecked++;
                    float gapWorld = gapCells * cellSize.x;

                    // Check if a floating platform bridges this gap cleanly
                    bool bridged = TryFindBridgingPlatform(terrainMap, a, b, safeHorizontalWorld, safeVerticalWorld, cellSize);
                    if (!bridged)
                    {
                        float reachable = MovementSimulator.GetMaxJumpDistanceForElevation(cfg, elevationWorld, dt, includeCoyoteTime: false) * hSafety;
                        float margin = reachable - gapWorld;
                        if (margin < report.worstGapMarginWorld)
                            report.worstGapMarginWorld = margin;

                        if (gapWorld > reachable)
                        {
                            report.passed = false;
                            report.failureReason = $"Unreachable gap x=[{a.endX}->{b.startX}] ({gapWorld:F2}u > safe {reachable:F2}u, dy={elevationWorld:F2}u).";
                            return report;
                        }
                    }
                }
                else if (dyCells > 0)
                {
                    report.stepsChecked++;
                    float margin = safeVerticalWorld - elevationWorld;
                    if (margin < report.worstHeightMarginWorld)
                        report.worstHeightMarginWorld = margin;

                    if (elevationWorld > safeVerticalWorld)
                    {
                        report.passed = false;
                        report.failureReason = $"Unreachable step x={b.startX} (dy={elevationWorld:F2}u > safe {safeVerticalWorld:F2}u).";
                        return report;
                    }
                }
            }

            // 3. Verify every floating platform is reachable from its entry ground height
            for (int p = 0; p < terrainMap.floatingPlatforms.Count; p++)
            {
                SurfaceSpan plat = terrainMap.floatingPlatforms[p];
                report.platformsChecked++;

                // Find ground directly before platform
                int takeoffY = FindNearestGroundTopY(terrainMap, plat.startX - 1, plat.y);
                float liftWorld = (plat.y - takeoffY) * cellSize.y;
                float margin = safeVerticalWorld - liftWorld;
                if (margin < report.worstHeightMarginWorld)
                    report.worstHeightMarginWorld = margin;

                if (liftWorld > safeVerticalWorld)
                {
                    report.passed = false;
                    report.failureReason = $"Floating platform x=[{plat.startX}..{plat.endX}] too high ({liftWorld:F2}u > safe {safeVerticalWorld:F2}u).";
                    return report;
                }
            }

            // 4. Verify enemy avoidance clearance (if provided)
            if (enemySpans != null && (settings == null || settings.verifyEnemyClearance))
            {
                for (int e = 0; e < enemySpans.Count; e++)
                {
                    report.enemiesChecked++;
                    Vector2Int spanInfo = enemySpans[e]; // x = spanWidthCells, y = 1 if clear to jump over
                    if (spanInfo.x < 5 || spanInfo.y == 0)
                    {
                        report.passed = false;
                        report.failureReason = $"Enemy span width ({spanInfo.x} cells) too narrow for safe jump/stomp.";
                        return report;
                    }
                }
            }

            // Clean up temporary config if we created one
            if (movementConfig == null && cfg != null)
            {
                Object.DestroyImmediate(cfg);
            }

            return report;
        }

        private static bool TryFindBridgingPlatform(
            LevelTerrainMap map,
            SurfaceSpan from,
            SurfaceSpan to,
            float safeHorizontalWorld,
            float safeVerticalWorld,
            Vector2 cellSize)
        {
            for (int i = 0; i < map.floatingPlatforms.Count; i++)
            {
                SurfaceSpan plat = map.floatingPlatforms[i];
                if (plat.endX < from.endX || plat.startX > to.startX) continue;

                float distIn = Mathf.Max(0, plat.startX - from.endX - 1) * cellSize.x;
                float distOut = Mathf.Max(0, to.startX - plat.endX - 1) * cellSize.x;
                float liftIn = Mathf.Max(0, plat.y - from.y) * cellSize.y;

                if (distIn <= safeHorizontalWorld && distOut <= safeHorizontalWorld && liftIn <= safeVerticalWorld)
                    return true;
            }
            return false;
        }

        private static int FindNearestGroundTopY(LevelTerrainMap map, int targetX, int fallbackY)
        {
            for (int dx = 0; dx <= 4; dx++)
            {
                if (map.TryGetLowestGroundTopY(targetX - dx, out int y))
                    return y;
            }
            return fallbackY - 2;
        }
    }
}
