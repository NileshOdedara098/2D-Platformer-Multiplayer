using System.Collections.Generic;
using UnityEngine;

namespace Platformer.Movement
{
    /// <summary>
    /// Pure, stateless, tick-based deterministic movement simulation.
    /// Contains zero references to Time, Physics2D, NetworkManager, or scene objects,
    /// guaranteeing bit-for-bit parity across client prediction, server reconciliation,
    /// and Edit Mode procedural level-generation reachability queries.
    /// </summary>
    public static class MovementSimulator
    {
        private const int DefaultMaxSimTicks = 600;

        /// <summary>
        /// Advances <paramref name="state"/> by one fixed simulation tick and returns the
        /// resulting displacement and discrete events. Apply collision sweeps afterwards
        /// via <see cref="CollisionSweep2D.MoveAndCollide"/> and call
        /// <see cref="ApplyPostCollisionState"/> with the resolved contacts.
        /// </summary>
        public static MovementStepResult StepMovement(
            ref MovementState state,
            in MovementInput input,
            float fixedDeltaTime,
            MovementConfig config)
        {
            var result = new MovementStepResult();

            if (config == null || fixedDeltaTime <= 0f)
                return result;

            state.wasGrounded = state.isGrounded;

            // 1. Update integer tick timers (deterministic, rollback-safe).
            // Decrement happens AFTER the jump check below so coyoteTicks == N grants
            // exactly N airborne ticks of ledge forgiveness (and jumpBufferTicks == N
            // grants exactly N ticks after a press to land).
            if (state.isGrounded)
            {
                state.coyoteTicksRemaining = config.coyoteTicks;
                state.isJumping = false;
                state.jumpCutApplied = false;
            }

            bool freshJumpPress = input.jumpPressed;
            if (freshJumpPress)
            {
                state.jumpBufferTicksRemaining = config.jumpBufferTicks;
            }

            // 2. Horizontal acceleration, deceleration, and instant turn-around boost.
            float moveX = Mathf.Abs(input.moveX) > config.moveDeadzone ? Mathf.Clamp(input.moveX, -1f, 1f) : 0f;
            float targetSpeedX = moveX * config.maxMoveSpeed;

            if (moveX > 0f)
                state.facingDirection = 1;
            else if (moveX < 0f)
                state.facingDirection = -1;

            bool hasInput = moveX != 0f;
            bool isReversing = hasInput
                && Mathf.Abs(state.velocity.x) > 0.01f
                && Mathf.Sign(targetSpeedX) != Mathf.Sign(state.velocity.x);

            float accelRate;
            if (state.isGrounded)
            {
                if (!hasInput)
                    accelRate = config.groundDeceleration;
                else if (isReversing)
                    accelRate = config.groundTurnAcceleration;
                else
                    accelRate = config.groundAcceleration;
            }
            else
            {
                if (!hasInput)
                    accelRate = config.airDeceleration;
                else if (isReversing)
                    accelRate = config.airTurnAcceleration;
                else
                    accelRate = config.airAcceleration;
            }

            state.velocity.x = Mathf.MoveTowards(state.velocity.x, targetSpeedX, accelRate * fixedDeltaTime);

            // 3. Jump execution (ground or coyote time + buffered press).
            bool canJump = state.isGrounded || state.coyoteTicksRemaining > 0;
            bool hasBufferedJump = freshJumpPress || state.jumpBufferTicksRemaining > 0;

            if (canJump && hasBufferedJump)
            {
                bool wasCoyote = !state.isGrounded && state.coyoteTicksRemaining > 0;
                bool wasBuffered = !freshJumpPress && state.jumpBufferTicksRemaining > 0;

                state.velocity.y = config.JumpTakeOffVelocity;
                state.isGrounded = false;
                state.groundNormal = Vector2.up;
                state.coyoteTicksRemaining = 0;
                state.jumpBufferTicksRemaining = 0;
                state.isJumping = true;
                state.jumpCutApplied = false;

                result.jumped = true;
                result.usedCoyoteTime = wasCoyote;
                result.usedJumpBuffer = wasBuffered;
            }
            else
            {
                if (!state.isGrounded && state.coyoteTicksRemaining > 0)
                    state.coyoteTicksRemaining--;

                if (!freshJumpPress && state.jumpBufferTicksRemaining > 0)
                    state.jumpBufferTicksRemaining--;
            }

            // 4. Variable jump height (early release velocity cut; never cut on the takeoff tick).
            if (!result.jumped
                && (input.jumpReleased || !input.jumpHeld)
                && state.isJumping
                && !state.jumpCutApplied
                && state.velocity.y > 0f)
            {
                state.velocity.y *= config.jumpCutVelocityMultiplier;
                state.jumpCutApplied = true;
                result.jumpCut = true;
            }

            // 5. Asymmetric gravity (higher on fall and early-release ascent, subtle apex hang).
            float gravity = config.BaseGravity;
            bool nearApex = !state.isGrounded
                && Mathf.Abs(state.velocity.y) <= config.apexVelocityThreshold
                && input.jumpHeld;

            if (state.velocity.y < 0f)
            {
                gravity *= config.fallGravityMultiplier;
            }
            else if (state.velocity.y > 0f && !input.jumpHeld)
            {
                gravity *= config.lowJumpMultiplier;
            }
            else if (nearApex)
            {
                gravity *= config.apexGravityMultiplier;
            }

            state.velocity.y -= gravity * fixedDeltaTime;

            // 6. Deterministic terminal velocity clamp.
            if (state.velocity.y < -config.maxFallSpeed)
                state.velocity.y = -config.maxFallSpeed;

            // 7. Compute displacement delta for this tick.
            result.deltaPosition = state.velocity * fixedDeltaTime;
            return result;
        }

        /// <summary>
        /// Writes collision sweep results back into <paramref name="state"/> while preserving
        /// upward jump velocity against vertical wall contacts and resetting ground normals
        /// when airborne.
        /// </summary>
        public static void ApplyPostCollisionState(
            ref MovementState state,
            in SweepCollisionResult sweep,
            ref MovementStepResult stepResult)
        {
            state.position = sweep.finalPosition;
            state.velocity = sweep.resolvedVelocity;
            state.isGrounded = sweep.isGrounded;
            state.groundNormal = sweep.isGrounded ? sweep.groundNormal : Vector2.up;
            state.isOnCeiling = sweep.isOnCeiling;
            state.isTouchingWall = sweep.isTouchingWall;
            state.wallNormalX = sweep.wallNormalX;

            stepResult.hitCeiling = sweep.isOnCeiling;
            stepResult.cornerCorrected = sweep.cornerCorrected;
            stepResult.landed = !state.wasGrounded && state.isGrounded;
        }

        /// <summary>
        /// Computes the exact peak vertical height (world units) achieved by stepping
        /// <see cref="StepMovement"/> with a held jump on flat ground.
        /// </summary>
        public static float GetMaxJumpHeight(MovementConfig config, float fixedDeltaTime = -1f)
        {
            if (config == null) return 0f;
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : config.referenceFixedDeltaTime;

            var state = MovementState.CreateDefault(Vector2.zero, grounded: true);
            float maxY = 0f;

            for (int tick = 0; tick < DefaultMaxSimTicks; tick++)
            {
                var input = new MovementInput(0f, jumpHeld: true, jumpPressed: tick == 0, jumpReleased: false);
                var step = StepMovement(ref state, in input, dt, config);
                state.position += step.deltaPosition;

                if (state.position.y > maxY)
                    maxY = state.position.y;

                if (tick > 0 && state.velocity.y <= 0f)
                    break;
            }

            return maxY;
        }

        /// <summary>
        /// Computes the exact horizontal distance (world units) covered by a full running
        /// jump returning to takeoff elevation (y = 0). Optionally adds coyote-time runway distance.
        /// </summary>
        public static float GetMaxHorizontalJumpDistance(
            MovementConfig config,
            float fixedDeltaTime = -1f,
            bool includeCoyoteTime = false)
        {
            return GetMaxJumpDistanceForElevation(config, 0f, fixedDeltaTime, includeCoyoteTime);
        }

        /// <summary>
        /// Computes the maximum horizontal distance (world units) reached at
        /// <paramref name="elevationDelta"/> relative to takeoff (positive = landing higher,
        /// negative = landing lower). Returns 0 if the elevation is unreachable.
        /// </summary>
        public static float GetMaxJumpDistanceForElevation(
            MovementConfig config,
            float elevationDelta,
            float fixedDeltaTime = -1f,
            bool includeCoyoteTime = false)
        {
            if (config == null) return 0f;
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : config.referenceFixedDeltaTime;

            // Start already at full horizontal run speed (worst-case best reach for level validation).
            var state = MovementState.CreateDefault(Vector2.zero, grounded: true);
            state.velocity.x = config.maxMoveSpeed;

            float peakY = 0f;
            float reachX = 0f;
            bool passedApex = false;
            bool reachedElevation = false;

            for (int tick = 0; tick < DefaultMaxSimTicks; tick++)
            {
                Vector2 prevPos = state.position;
                var input = new MovementInput(1f, jumpHeld: true, jumpPressed: tick == 0, jumpReleased: false);
                var step = StepMovement(ref state, in input, dt, config);
                state.position += step.deltaPosition;

                if (state.position.y > peakY)
                    peakY = state.position.y;
                if (tick > 0 && state.velocity.y <= 0f)
                    passedApex = true;

                if (passedApex && prevPos.y >= elevationDelta && state.position.y <= elevationDelta)
                {
                    float denom = prevPos.y - state.position.y;
                    float t = denom > 0.00001f ? (prevPos.y - elevationDelta) / denom : 1f;
                    reachX = Mathf.Lerp(prevPos.x, state.position.x, t);
                    reachedElevation = true;
                    break;
                }
            }

            if (!reachedElevation || peakY < elevationDelta)
                return 0f;

            if (includeCoyoteTime && config.coyoteTicks > 0)
            {
                reachX += config.maxMoveSpeed * config.coyoteTicks * dt;
            }

            return reachX;
        }

        /// <summary>
        /// Simulates an explicit input sequence using the exact tick-based movement math.
        /// Ideal for level-generator reachability probes, automated tests, and editor gizmos.
        /// </summary>
        public static void SimulateTrajectory(
            MovementConfig config,
            Vector2 startPosition,
            IReadOnlyList<MovementInput> inputs,
            float fixedDeltaTime,
            List<TrajectorySample> outputSamples,
            bool startGrounded = true)
        {
            if (outputSamples == null) return;
            outputSamples.Clear();
            if (config == null || inputs == null || fixedDeltaTime <= 0f) return;

            var state = MovementState.CreateDefault(startPosition, startGrounded);
            outputSamples.Add(new TrajectorySample(0, 0f, state.position, state.velocity, state.isGrounded));

            for (int i = 0; i < inputs.Count; i++)
            {
                MovementInput input = inputs[i];
                var step = StepMovement(ref state, in input, fixedDeltaTime, config);
                state.position += step.deltaPosition;
                outputSamples.Add(new TrajectorySample(i + 1, (i + 1) * fixedDeltaTime, state.position, state.velocity, state.isGrounded));
            }
        }

        /// <summary>
        /// Simulates a full-speed held jump arc until returning to <paramref name="groundY"/>
        /// (or starting Y if not provided).
        /// </summary>
        public static void SimulateMaxJumpArc(
            MovementConfig config,
            Vector2 startPosition,
            float direction,
            float fixedDeltaTime,
            List<TrajectorySample> outputSamples,
            float groundY = float.NegativeInfinity)
        {
            if (outputSamples == null) return;
            outputSamples.Clear();
            if (config == null || fixedDeltaTime <= 0f) return;

            float dir = direction >= 0f ? 1f : -1f;
            float floorY = float.IsNegativeInfinity(groundY) ? startPosition.y : groundY;

            var state = MovementState.CreateDefault(startPosition, grounded: true);
            state.velocity.x = dir * config.maxMoveSpeed;
            outputSamples.Add(new TrajectorySample(0, 0f, state.position, state.velocity, state.isGrounded));

            for (int tick = 0; tick < DefaultMaxSimTicks; tick++)
            {
                var input = new MovementInput(dir, jumpHeld: true, jumpPressed: tick == 0, jumpReleased: false);
                var step = StepMovement(ref state, in input, fixedDeltaTime, config);
                state.position += step.deltaPosition;

                bool landed = tick > 0 && state.velocity.y <= 0f && state.position.y <= floorY;
                if (landed)
                {
                    state.position.y = floorY;
                    state.velocity.y = 0f;
                    state.isGrounded = true;
                }

                outputSamples.Add(new TrajectorySample(tick + 1, (tick + 1) * fixedDeltaTime, state.position, state.velocity, state.isGrounded));

                if (landed)
                    break;
            }
        }

        /// <summary>
        /// Returns true if a running full jump from <paramref name="start"/> can clear the horizontal
        /// and vertical distance to <paramref name="target"/> after subtracting safety margins.
        /// </summary>
        public static bool CanReachPoint(
            MovementConfig config,
            Vector2 start,
            Vector2 target,
            float fixedDeltaTime = -1f,
            float horizontalMargin = 0f,
            float verticalMargin = 0f,
            bool includeCoyoteTime = false)
        {
            if (config == null) return false;
            float dx = Mathf.Abs(target.x - start.x) + Mathf.Max(0f, horizontalMargin);
            float dy = (target.y - start.y) + Mathf.Max(0f, verticalMargin);

            float maxHeight = GetMaxJumpHeight(config, fixedDeltaTime);
            if (dy > maxHeight)
                return false;

            float maxReach = GetMaxJumpDistanceForElevation(config, dy, fixedDeltaTime, includeCoyoteTime);
            return dx <= maxReach;
        }
    }
}
