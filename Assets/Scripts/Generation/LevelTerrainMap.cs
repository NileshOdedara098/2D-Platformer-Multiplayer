using System.Collections.Generic;
using UnityEngine;

namespace Platformer.Generation
{
    /// <summary>
    /// Contiguous horizontal surface span extracted from Pass 1 traversal generation.
    /// </summary>
    public readonly struct SurfaceSpan
    {
        public readonly int startX;
        public readonly int endX;
        public readonly int y;
        public readonly bool isFloating;
        public readonly bool isStartArea;
        public readonly bool isGoalArea;
        public readonly bool isRampStep;

        public int Width => endX - startX + 1;

        public SurfaceSpan(
            int startX,
            int endX,
            int y,
            bool isFloating,
            bool isStartArea,
            bool isGoalArea,
            bool isRampStep)
        {
            this.startX = startX;
            this.endX = endX;
            this.y = y;
            this.isFloating = isFloating;
            this.isStartArea = isStartArea;
            this.isGoalArea = isGoalArea;
            this.isRampStep = isRampStep;
        }
    }

    /// <summary>
    /// Gap or recessed valley interval used for background cliff silhouettes and foreground overhangs.
    /// </summary>
    public readonly struct GapSpan
    {
        public readonly int startX;
        public readonly int endX;
        public readonly int floorY;

        public int Width => endX - startX + 1;

        public GapSpan(int startX, int endX, int floorY)
        {
            this.startX = startX;
            this.endX = endX;
            this.floorY = floorY;
        }
    }

    /// <summary>
    /// Surface anchor candidate queried by Pass 3 prop dressing.
    /// </summary>
    public readonly struct PropAnchorCandidate
    {
        public readonly Vector3Int surfaceCell;
        public readonly PropSurfaceContext context;
        public readonly int spanWidth;
        public readonly int distanceFromLeftEdge;
        public readonly int distanceFromRightEdge;
        public readonly Vector2Int outwardNormal;

        public int EdgeDistance => Mathf.Min(distanceFromLeftEdge, distanceFromRightEdge);

        public PropAnchorCandidate(
            Vector3Int surfaceCell,
            PropSurfaceContext context,
            int spanWidth,
            int distanceFromLeftEdge,
            int distanceFromRightEdge,
            Vector2Int outwardNormal)
        {
            this.surfaceCell = surfaceCell;
            this.context = context;
            this.spanWidth = spanWidth;
            this.distanceFromLeftEdge = distanceFromLeftEdge;
            this.distanceFromRightEdge = distanceFromRightEdge;
            this.outwardNormal = outwardNormal;
        }
    }

    /// <summary>
    /// Lightweight spatial occupancy model populated during Pass 1 (Traversal Skeleton)
    /// so Passes 2, 3, and 4 can reason deterministically about flat spans, ledge edges,
    /// walls, ceilings, gaps, valleys, and prop overlap intervals without querying scene physics.
    /// </summary>
    public sealed class LevelTerrainMap
    {
        public readonly List<Vector3Int> groundTopCells = new();
        public readonly List<SurfaceSpan> surfaceSpans = new();
        public readonly List<SurfaceSpan> floatingPlatforms = new();
        public readonly List<GapSpan> gaps = new();

        private readonly HashSet<Vector2Int> solidGroundTops = new();
        private readonly HashSet<Vector2Int> solidFloatingCells = new();
        private readonly Dictionary<int, int> highestWalkableYByX = new();
        private readonly Dictionary<int, int> lowestGroundTopYByX = new();
        private readonly Dictionary<LevelRenderLayer, List<RectInt>> occupiedPropsByLayer = new();

        public int minX = int.MaxValue;
        public int maxX = int.MinValue;
        public int minY = int.MaxValue;
        public int maxY = int.MinValue;

        public int spawnX;
        public int spawnY;
        public int goalX;
        public int goalY;
        public bool hasGoalAnchor;

        public int Width => minX <= maxX ? (maxX - minX + 1) : 0;

        public void Clear()
        {
            groundTopCells.Clear();
            surfaceSpans.Clear();
            floatingPlatforms.Clear();
            gaps.Clear();
            solidGroundTops.Clear();
            solidFloatingCells.Clear();
            highestWalkableYByX.Clear();
            lowestGroundTopYByX.Clear();
            occupiedPropsByLayer.Clear();

            minX = int.MaxValue;
            maxX = int.MinValue;
            minY = int.MaxValue;
            maxY = int.MinValue;
            spawnX = 0;
            spawnY = 0;
            goalX = 0;
            goalY = 0;
            hasGoalAnchor = false;
        }

        public void AddGroundTop(int x, int y)
        {
            var key = new Vector2Int(x, y);
            if (!solidGroundTops.Add(key)) return;

            groundTopCells.Add(new Vector3Int(x, y, 0));
            RegisterWalkableBounds(x, y, isMainGround: true);
        }

        public void AddFloatingPlatformCell(int x, int y)
        {
            var key = new Vector2Int(x, y);
            solidFloatingCells.Add(key);
            RegisterWalkableBounds(x, y, isMainGround: false);
        }

        public void AddFloatingPlatform(int startX, int y, int width)
        {
            if (width <= 0) return;
            for (int i = 0; i < width; i++)
            {
                AddFloatingPlatformCell(startX + i, y);
            }
            floatingPlatforms.Add(new SurfaceSpan(startX, startX + width - 1, y, true, false, false, false));
        }

        public void AddGap(int startX, int endX, int floorY)
        {
            if (endX >= startX)
            {
                gaps.Add(new GapSpan(startX, endX, floorY));
            }
        }

        public bool HasGroundTop(int x, int y) => solidGroundTops.Contains(new Vector2Int(x, y));

        public bool HasAnyWalkableSurface(int x, int y)
        {
            var key = new Vector2Int(x, y);
            return solidGroundTops.Contains(key) || solidFloatingCells.Contains(key);
        }

        public bool TryGetHighestWalkableY(int x, out int y) => highestWalkableYByX.TryGetValue(x, out y);

        public bool TryGetLowestGroundTopY(int x, out int y) => lowestGroundTopYByX.TryGetValue(x, out y);

        /// <summary>
        /// Builds contiguous flat surface spans deterministically from recorded main ground columns.
        /// Must be called once at the end of Pass 1 before Passes 2–4 run.
        /// </summary>
        public void BuildSurfaceSpans(int startAreaMaxX, int goalAreaMinX)
        {
            surfaceSpans.Clear();
            if (groundTopCells.Count == 0) return;

            var sorted = new List<Vector3Int>(groundTopCells);
            sorted.Sort((a, b) =>
            {
                int cmp = a.y.CompareTo(b.y);
                return cmp != 0 ? cmp : a.x.CompareTo(b.x);
            });

            int runStart = sorted[0].x;
            int runEnd = sorted[0].x;
            int runY = sorted[0].y;

            for (int i = 1; i < sorted.Count; i++)
            {
                Vector3Int cell = sorted[i];
                if (cell.y == runY && cell.x == runEnd + 1)
                {
                    runEnd = cell.x;
                }
                else
                {
                    FlushSpan(runStart, runEnd, runY, startAreaMaxX, goalAreaMinX);
                    runStart = cell.x;
                    runEnd = cell.x;
                    runY = cell.y;
                }
            }
            FlushSpan(runStart, runEnd, runY, startAreaMaxX, goalAreaMinX);

            // Sort left-to-right for deterministic PRNG consumption across host & clients.
            surfaceSpans.Sort((a, b) =>
            {
                int cmp = a.startX.CompareTo(b.startX);
                return cmp != 0 ? cmp : a.y.CompareTo(b.y);
            });
        }

        private void FlushSpan(int startX, int endX, int y, int startAreaMaxX, int goalAreaMinX)
        {
            int width = endX - startX + 1;
            bool isStart = startX <= startAreaMaxX;
            bool isGoal = hasGoalAnchor && endX >= goalAreaMinX;
            bool isRamp = width == 1 && !isStart && !isGoal;
            surfaceSpans.Add(new SurfaceSpan(startX, endX, y, false, isStart, isGoal, isRamp));
        }

        /// <summary>
        /// Collects deterministic surface candidates matching the requested context.
        /// </summary>
        public void CollectCandidates(PropSurfaceContext context, List<PropAnchorCandidate> results)
        {
            results.Clear();

            switch (context)
            {
                case PropSurfaceContext.FlatGround:
                    for (int i = 0; i < surfaceSpans.Count; i++)
                    {
                        SurfaceSpan span = surfaceSpans[i];
                        if (span.isRampStep) continue;
                        for (int x = span.startX; x <= span.endX; x++)
                        {
                            results.Add(new PropAnchorCandidate(
                                new Vector3Int(x, span.y, 0),
                                PropSurfaceContext.FlatGround,
                                span.Width,
                                x - span.startX,
                                span.endX - x,
                                Vector2Int.up));
                        }
                    }
                    break;

                case PropSurfaceContext.LedgeEdge:
                    for (int i = 0; i < surfaceSpans.Count; i++)
                    {
                        SurfaceSpan span = surfaceSpans[i];
                        if (span.Width < 2) continue;

                        results.Add(new PropAnchorCandidate(
                            new Vector3Int(span.startX, span.y, 0),
                            PropSurfaceContext.LedgeEdge,
                            span.Width,
                            0,
                            span.Width - 1,
                            Vector2Int.left));

                        results.Add(new PropAnchorCandidate(
                            new Vector3Int(span.endX, span.y, 0),
                            PropSurfaceContext.LedgeEdge,
                            span.Width,
                            span.Width - 1,
                            0,
                            Vector2Int.right));
                    }
                    break;

                case PropSurfaceContext.MidgroundFloating:
                    for (int i = 0; i < floatingPlatforms.Count; i++)
                    {
                        SurfaceSpan plat = floatingPlatforms[i];
                        for (int x = plat.startX; x <= plat.endX; x++)
                        {
                            results.Add(new PropAnchorCandidate(
                                new Vector3Int(x, plat.y, 0),
                                PropSurfaceContext.MidgroundFloating,
                                plat.Width,
                                x - plat.startX,
                                plat.endX - x,
                                Vector2Int.up));
                        }
                    }
                    break;

                case PropSurfaceContext.WallSurface:
                    for (int i = 0; i < surfaceSpans.Count; i++)
                    {
                        SurfaceSpan span = surfaceSpans[i];
                        // Exposed vertical cliff step faces between adjacent ground heights.
                        int leftNeighborY;
                        if (TryGetLowestGroundTopY(span.startX - 1, out leftNeighborY) && leftNeighborY < span.y - 1)
                        {
                            for (int wy = leftNeighborY + 1; wy < span.y; wy++)
                            {
                                results.Add(new PropAnchorCandidate(
                                    new Vector3Int(span.startX - 1, wy, 0),
                                    PropSurfaceContext.WallSurface,
                                    span.y - leftNeighborY - 1,
                                    wy - leftNeighborY - 1,
                                    span.y - 1 - wy,
                                    Vector2Int.left));
                            }
                        }

                        int rightNeighborY;
                        if (TryGetLowestGroundTopY(span.endX + 1, out rightNeighborY) && rightNeighborY < span.y - 1)
                        {
                            for (int wy = rightNeighborY + 1; wy < span.y; wy++)
                            {
                                results.Add(new PropAnchorCandidate(
                                    new Vector3Int(span.endX + 1, wy, 0),
                                    PropSurfaceContext.WallSurface,
                                    span.y - rightNeighborY - 1,
                                    wy - rightNeighborY - 1,
                                    span.y - 1 - wy,
                                    Vector2Int.right));
                            }
                        }
                    }
                    break;

                case PropSurfaceContext.Ceiling:
                    for (int i = 0; i < floatingPlatforms.Count; i++)
                    {
                        SurfaceSpan plat = floatingPlatforms[i];
                        for (int x = plat.startX; x <= plat.endX; x++)
                        {
                            results.Add(new PropAnchorCandidate(
                                new Vector3Int(x, plat.y - 1, 0),
                                PropSurfaceContext.Ceiling,
                                plat.Width,
                                x - plat.startX,
                                plat.endX - x,
                                Vector2Int.down));
                        }
                    }
                    break;

                case PropSurfaceContext.GoalLandmark:
                    if (hasGoalAnchor)
                    {
                        SurfaceSpan goalSpan = FindSpanAt(goalX, goalY);
                        results.Add(new PropAnchorCandidate(
                            new Vector3Int(goalX, goalY, 0),
                            PropSurfaceContext.GoalLandmark,
                            goalSpan.Width,
                            Mathf.Max(0, goalX - goalSpan.startX),
                            Mathf.Max(0, goalSpan.endX - goalX),
                            Vector2Int.up));
                    }
                    break;

                case PropSurfaceContext.ForegroundFrame:
                    // Handled during Pass 4 framing from level bounds & gaps.
                    break;
            }
        }

        private SurfaceSpan FindSpanAt(int x, int y)
        {
            for (int i = 0; i < surfaceSpans.Count; i++)
            {
                SurfaceSpan s = surfaceSpans[i];
                if (s.y == y && x >= s.startX && x <= s.endX)
                    return s;
            }
            return new SurfaceSpan(x, x, y, false, false, true, false);
        }

        public bool IsPropFootprintFree(LevelRenderLayer layer, RectInt footprint)
        {
            if (!occupiedPropsByLayer.TryGetValue(layer, out List<RectInt> list))
                return true;

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Overlaps(footprint))
                    return false;
            }
            return true;
        }

        public void ReservePropFootprint(LevelRenderLayer layer, RectInt footprint)
        {
            if (!occupiedPropsByLayer.TryGetValue(layer, out List<RectInt> list))
            {
                list = new List<RectInt>();
                occupiedPropsByLayer[layer] = list;
            }
            list.Add(footprint);
        }

        private void RegisterWalkableBounds(int x, int y, bool isMainGround)
        {
            if (x < minX) minX = x;
            if (x > maxX) maxX = x;
            if (y < minY) minY = y;
            if (y > maxY) maxY = y;

            if (!highestWalkableYByX.TryGetValue(x, out int prevMax) || y > prevMax)
                highestWalkableYByX[x] = y;

            if (isMainGround)
            {
                if (!lowestGroundTopYByX.TryGetValue(x, out int prevMin) || y < prevMin)
                    lowestGroundTopYByX[x] = y;
            }
        }
    }
}
