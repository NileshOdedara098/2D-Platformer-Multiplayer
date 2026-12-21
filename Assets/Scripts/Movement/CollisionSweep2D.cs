using UnityEngine;

namespace Platformer.Movement
{
    /// <summary>
    /// Zero-allocation swept 2D collider solver with:
    /// - Synchronous Physics2D shape casts from the virtual sweep position (works cleanly in
    ///   separated X-then-Y passes and rollback resimulation without SyncTransforms stalls)
    /// - Skin-width separation and clamped non-negative travel distances
    /// - Zero wall-snagging (vertical wall contacts NEVER kill upward jump velocity)
    /// - Upward corner correction (head-bonk ledge forgiveness) with lateral clearance checks
    /// - Slope projection along active ground normal when grounded
    /// - Overlap depenetration safety net using exact pointB - pointA separation
    /// </summary>
    public static class CollisionSweep2D
    {
        private static readonly Collider2D[] OverlapBuffer = new Collider2D[8];

        /// <summary>
        /// Performs a separated X-then-Y swept move using <paramref name="collider"/>'s shape
        /// anchored at <paramref name="startPosition"/>.
        /// </summary>
        public static SweepCollisionResult MoveAndCollide(
            Rigidbody2D body,
            Collider2D collider,
            Vector2 startPosition,
            Vector2 deltaPosition,
            Vector2 currentVelocity,
            Vector2 previousGroundNormal,
            bool wasGrounded,
            ContactFilter2D contactFilter,
            RaycastHit2D[] hitBuffer,
            MovementConfig config)
        {
            var result = new SweepCollisionResult
            {
                finalPosition = startPosition,
                resolvedVelocity = currentVelocity,
                groundNormal = Vector2.up,
                isGrounded = false,
                isOnCeiling = false,
                isTouchingWall = false,
                wallNormalX = 0,
                cornerCorrected = false
            };

            if (body == null || config == null)
            {
                result.finalPosition = startPosition + deltaPosition;
                return result;
            }

            float skin = config.skinWidth;
            float minMove = config.minMoveDistance;
            Vector2 pos = startPosition;
            Vector2 vel = currentVelocity;

            // Resolve collider geometry in local-to-body space so Step 2 always casts from
            // the updated post-Step-1 virtual position rather than a stale Transform position.
            Vector2 boxCenterOffset = Vector2.zero;
            Vector2 boxSize = new Vector2(0.32f, 0.54f);
            bool hasBox = false;
            if (collider is BoxCollider2D box)
            {
                Vector3 lossy = box.transform.lossyScale;
                boxCenterOffset = new Vector2(box.offset.x * lossy.x, box.offset.y * lossy.y);
                boxSize = new Vector2(
                    Mathf.Abs(box.size.x * lossy.x),
                    Mathf.Abs(box.size.y * lossy.y));
                hasBox = true;
            }
            else if (collider != null)
            {
                Bounds b = collider.bounds;
                boxCenterOffset = (Vector2)b.center - body.position;
                boxSize = b.size;
                hasBox = true;
            }

            // Slightly inset cast box by skin width so sliding flush against walls/floors
            // never registers false lateral contact on adjacent tile seams.
            Vector2 castSize = new Vector2(
                Mathf.Max(0.02f, boxSize.x - skin * 2f),
                Mathf.Max(0.02f, boxSize.y - skin * 2f));

            // Step 0: Safety depenetration if collider somehow started overlapping geometry.
            if (collider != null && config.maxDepenetrationPerTick > 0f)
            {
                pos = Depenetrate(collider, pos, contactFilter, config.maxDepenetrationPerTick);
            }

            // Step 1: Horizontal sweep (along slope tangent if grounded, pure horizontal if airborne).
            Vector2 moveAxisX = wasGrounded && previousGroundNormal.y > config.minGroundNormalY
                ? new Vector2(previousGroundNormal.y, -previousGroundNormal.x).normalized
                : Vector2.right;

            Vector2 moveX = moveAxisX * deltaPosition.x;
            float distX = moveX.magnitude;

            if (distX > minMove)
            {
                Vector2 dirX = moveX / distX;
                int count = CastShape(body, hasBox, pos + boxCenterOffset, castSize, dirX, contactFilter, hitBuffer, distX + skin);
                float allowedDist = distX;

                for (int i = 0; i < count; i++)
                {
                    RaycastHit2D hit = hitBuffer[i];
                    if (hit.collider == null || hit.collider == collider)
                        continue;

                    Vector2 normal = hit.normal;

                    // Walkable slope contact during horizontal move.
                    if (normal.y > config.minGroundNormalY)
                    {
                        result.isGrounded = true;
                        result.groundNormal = normal;

                        float projection = Vector2.Dot(vel, normal);
                        if (projection < 0f)
                            vel -= projection * normal;
                    }
                    else
                    {
                        // Vertical wall or steep slope: clamp distance, cancel ONLY horizontal motion
                        // pointing into the wall. NEVER arrest upward or downward vel.y!
                        bool isWall = Mathf.Abs(normal.x) > 0.5f && normal.y > -config.minCeilingNormalY;
                        if (isWall)
                        {
                            result.isTouchingWall = true;
                            result.wallNormalX = normal.x >= 0f ? 1 : -1;

                            if (vel.x * normal.x < 0f)
                                vel.x = 0f;
                        }
                    }

                    // Anti-snag fix: clamp modifiedDist >= 0 so skin overlaps never push backward.
                    float modifiedDist = Mathf.Max(0f, hit.distance - skin);
                    if (modifiedDist < allowedDist)
                        allowedDist = modifiedDist;
                }

                pos += dirX * allowedDist;
            }

            // Step 2: Vertical sweep from the updated post-Step-1 position.
            Vector2 moveY = Vector2.up * deltaPosition.y;
            float distY = moveY.magnitude;

            // When resting on ground/walls, ensure downward cast checks at least the standing-probe
            // distance so minor contact-offset rounding never causes 1-tick grounded flicker.
            if (distY > minMove)
            {
                Vector2 dirY = deltaPosition.y >= 0f ? Vector2.up : Vector2.down;
                float castDistY = (wasGrounded && dirY.y < 0f)
                    ? Mathf.Max(distY + skin, skin * 2.5f)
                    : (distY + skin);
                int count = CastShape(body, hasBox, pos + boxCenterOffset, castSize, dirY, contactFilter, hitBuffer, castDistY);
                float allowedDist = distY;
                bool blockedByCeiling = false;

                for (int i = 0; i < count; i++)
                {
                    RaycastHit2D hit = hitBuffer[i];
                    if (hit.collider == null || hit.collider == collider)
                        continue;

                    Vector2 normal = hit.normal;

                    if (dirY.y < 0f && normal.y > config.minGroundNormalY)
                    {
                        result.isGrounded = true;
                        result.groundNormal = normal;
                        if (vel.y < 0f)
                            vel.y = 0f;
                    }
                    else if (dirY.y > 0f && normal.y < -config.minCeilingNormalY)
                    {
                        blockedByCeiling = true;
                    }
                    else if (Mathf.Abs(normal.x) > 0.5f)
                    {
                        // Grazing a vertical wall edge during vertical travel: record contact
                        // but preserve BOTH vel.y and vel.x so jumps never snag on vertical walls!
                        result.isTouchingWall = true;
                        result.wallNormalX = normal.x >= 0f ? 1 : -1;
                        continue;
                    }

                    float modifiedDist = Mathf.Max(0f, hit.distance - skin);
                    if (modifiedDist < allowedDist)
                        allowedDist = modifiedDist;
                }

                // Step 2b: Head-bonk corner correction (nudge player laterally around thin ceiling corners).
                if (blockedByCeiling && vel.y > 0f && hasBox && config.cornerCorrectionMaxDistance > 0f)
                {
                    if (TryCornerCorrection(pos + boxCenterOffset, castSize, deltaPosition.y, contactFilter, collider, hitBuffer, config, out float nudgeX))
                    {
                        pos.x += nudgeX;
                        blockedByCeiling = false;
                        allowedDist = distY;
                        result.cornerCorrected = true;
                    }
                }

                if (blockedByCeiling)
                {
                    result.isOnCeiling = true;
                    if (vel.y > 0f)
                        vel.y = 0f;
                }

                pos += dirY * allowedDist;
            }
            else if (wasGrounded)
            {
                // Small downward probe so standing still on flat ground/slopes keeps isGrounded stable.
                int count = CastShape(body, hasBox, pos + boxCenterOffset, castSize, Vector2.down, contactFilter, hitBuffer, skin * 2.5f);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit2D hit = hitBuffer[i];
                    if (hit.collider == null || hit.collider == collider)
                        continue;

                    if (hit.normal.y > config.minGroundNormalY)
                    {
                        result.isGrounded = true;
                        result.groundNormal = hit.normal;
                        break;
                    }
                }
            }

            // Ensure airborne state never retains a stale slope normal.
            if (!result.isGrounded)
                result.groundNormal = Vector2.up;

            result.finalPosition = pos;
            result.resolvedVelocity = vel;
            return result;
        }

        private static int CastShape(
            Rigidbody2D body,
            bool hasBox,
            Vector2 boxCenter,
            Vector2 boxSize,
            Vector2 direction,
            ContactFilter2D contactFilter,
            RaycastHit2D[] hitBuffer,
            float distance)
        {
            if (hasBox)
                return Physics2D.BoxCast(boxCenter, boxSize, 0f, direction, contactFilter, hitBuffer, distance);

            return body.Cast(direction, contactFilter, hitBuffer, distance);
        }

        private static bool TryCornerCorrection(
            Vector2 boxCenter,
            Vector2 boxSize,
            float deltaY,
            ContactFilter2D contactFilter,
            Collider2D selfCollider,
            RaycastHit2D[] hitBuffer,
            MovementConfig config,
            out float nudgeX)
        {
            float maxOffset = config.cornerCorrectionMaxDistance;
            int steps = Mathf.Max(1, config.cornerCorrectionSteps);
            float castDistance = Mathf.Max(config.skinWidth * 2f, deltaY + config.skinWidth);

            for (int step = 1; step <= steps; step++)
            {
                float offset = (maxOffset * step) / steps;

                if (IsPathClear(boxCenter, boxSize, Vector2.right, offset, contactFilter, selfCollider, hitBuffer)
                    && IsPathClear(boxCenter + Vector2.right * offset, boxSize, Vector2.up, castDistance, contactFilter, selfCollider, hitBuffer))
                {
                    nudgeX = offset;
                    return true;
                }

                if (IsPathClear(boxCenter, boxSize, Vector2.left, offset, contactFilter, selfCollider, hitBuffer)
                    && IsPathClear(boxCenter + Vector2.left * offset, boxSize, Vector2.up, castDistance, contactFilter, selfCollider, hitBuffer))
                {
                    nudgeX = -offset;
                    return true;
                }
            }

            nudgeX = 0f;
            return false;
        }

        private static bool IsPathClear(
            Vector2 boxCenter,
            Vector2 boxSize,
            Vector2 direction,
            float castDistance,
            ContactFilter2D contactFilter,
            Collider2D selfCollider,
            RaycastHit2D[] hitBuffer)
        {
            int count = Physics2D.BoxCast(boxCenter, boxSize, 0f, direction, contactFilter, hitBuffer, castDistance);
            for (int i = 0; i < count; i++)
            {
                if (hitBuffer[i].collider != null && hitBuffer[i].collider != selfCollider)
                    return false;
            }
            return true;
        }

        private static Vector2 Depenetrate(
            Collider2D selfCollider,
            Vector2 currentPos,
            ContactFilter2D contactFilter,
            float maxPush)
        {
            int count = selfCollider.Overlap(contactFilter, OverlapBuffer);
            Vector2 correction = Vector2.zero;
            // Collider2D.Distance() reports overlap between expanded Box2D contact-offset skins
            // (defaultContactOffset on BOTH colliders). Ignore resting skin contact so flat-ground
            // idle states never get bounced upward and lose grounding every other tick.
            float skinAllowance = Physics2D.defaultContactOffset * 2f;

            for (int i = 0; i < count; i++)
            {
                Collider2D other = OverlapBuffer[i];
                if (other == null || other == selfCollider)
                    continue;

                ColliderDistance2D dist = selfCollider.Distance(other);
                correction += ComputeDepenetrationOffset(in dist, skinAllowance);
            }

            if (correction.sqrMagnitude > maxPush * maxPush)
                correction = correction.normalized * maxPush;

            return currentPos + correction;
        }

        /// <summary>
        /// Computes the outward push needed to resolve a true geometric overlap while ignoring
        /// Box2D's combined contact-offset skin margin.
        /// </summary>
        public static Vector2 ComputeDepenetrationOffset(in ColliderDistance2D dist, float skinAllowance)
        {
            if (!dist.isOverlapped)
                return Vector2.zero;

            float truePenetration = -dist.distance - Mathf.Max(0f, skinAllowance);
            if (truePenetration <= 0f)
                return Vector2.zero;

            // pointB (on other) - pointA (on self) points outward from the overlapping collider.
            Vector2 delta = dist.pointB - dist.pointA;
            float deltaLen = delta.magnitude;
            if (deltaLen <= 0.00001f)
                return Vector2.zero;

            return delta * (truePenetration / deltaLen);
        }
    }
}
