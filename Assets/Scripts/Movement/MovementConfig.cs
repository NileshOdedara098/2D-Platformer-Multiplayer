using System.Collections.Generic;
using UnityEngine;

namespace Platformer.Movement
{
    /// <summary>
    /// Single source of truth for deterministic character movement physics.
    /// Shared by the runtime <see cref="Platformer.Mechanics.PlayerController"/>,
    /// multiplayer prediction/reconciliation, and offline procedural level generation.
    /// </summary>
    [CreateAssetMenu(fileName = "MovementConfig", menuName = "Platformer/Movement Config")]
    public class MovementConfig : ScriptableObject
    {
        [Header("Horizontal Movement")]
        [Min(0.1f)]
        [Tooltip("Maximum horizontal run speed in world units/second.")]
        public float maxMoveSpeed = 4.2f;

        [Min(0.1f)]
        [Tooltip("Horizontal acceleration on the ground (units/s²).")]
        public float groundAcceleration = 48f;

        [Min(0.1f)]
        [Tooltip("Horizontal deceleration when releasing input on the ground (units/s²).")]
        public float groundDeceleration = 56f;

        [Min(0.1f)]
        [Tooltip("Extra-snappy acceleration when reversing direction on the ground (units/s²).")]
        public float groundTurnAcceleration = 85f;

        [Min(0.1f)]
        [Tooltip("Horizontal acceleration while airborne (units/s²).")]
        public float airAcceleration = 32f;

        [Min(0.1f)]
        [Tooltip("Horizontal deceleration when releasing input while airborne (units/s²).")]
        public float airDeceleration = 18f;

        [Min(0.1f)]
        [Tooltip("Horizontal acceleration when reversing direction mid-air (units/s²).")]
        public float airTurnAcceleration = 48f;

        [Range(0f, 0.25f)]
        [Tooltip("Horizontal analog stick deadzone.")]
        public float moveDeadzone = 0.05f;

        [Header("Jump Kinematics")]
        [Min(0.1f)]
        [Tooltip("Target apex height of a full held jump in world units. " +
                 "At Grid CellSize 0.4, 1.85 units ≈ 4.6 tiles.")]
        public float jumpHeight = 1.85f;

        [Min(0.05f)]
        [Tooltip("Time in seconds to reach the apex of a full held jump.")]
        public float timeToApex = 0.34f;

        [Range(0.1f, 1f)]
        [Tooltip("Multiplier applied to upward velocity on the tick jump is released early.")]
        public float jumpCutVelocityMultiplier = 0.45f;

        [Min(1f)]
        [Tooltip("Gravity multiplier while falling (velocity.y <= 0).")]
        public float fallGravityMultiplier = 1.65f;

        [Min(1f)]
        [Tooltip("Gravity multiplier while rising after releasing jump early.")]
        public float lowJumpMultiplier = 2.2f;

        [Min(0f)]
        [Tooltip("Absolute vertical speed threshold around the jump apex where apexGravityMultiplier applies.")]
        public float apexVelocityThreshold = 0.9f;

        [Range(0.5f, 1.5f)]
        [Tooltip("Gravity multiplier near jump apex for subtle hang-time control (1.0 disables).")]
        public float apexGravityMultiplier = 0.9f;

        [Min(1f)]
        [Tooltip("Maximum downward fall speed in world units/second (terminal velocity).")]
        public float maxFallSpeed = 14f;

        [Header("Precision Assist (Fixed Ticks)")]
        [Min(0)]
        [Tooltip("Ticks after walking off a ledge during which jumping is still allowed (6 ticks = 0.12s at 50 Hz).")]
        public int coyoteTicks = 6;

        [Min(0)]
        [Tooltip("Ticks before landing during which a jump press is buffered (7 ticks = 0.14s at 50 Hz).")]
        public int jumpBufferTicks = 7;

        [Header("Collision & Anti-Snag")]
        [Range(0.1f, 0.99f)]
        [Tooltip("Minimum surface normal.y treated as walkable ground.")]
        public float minGroundNormalY = 0.65f;

        [Range(0.1f, 0.99f)]
        [Tooltip("Minimum -normal.y treated as a ceiling hit.")]
        public float minCeilingNormalY = 0.65f;

        [Range(0.001f, 0.05f)]
        [Tooltip("Skin width kept between the player collider and nearby solids to prevent snagging/tunneling.")]
        public float skinWidth = 0.01f;

        [Min(0f)]
        [Tooltip("Minimum movement magnitude before executing a Physics2D cast.")]
        public float minMoveDistance = 0.0005f;

        [Min(0f)]
        [Tooltip("Maximum horizontal nudge (world units) to slip past head-bonk corners during upward jumps (~2-3 px at 32 PPU).")]
        public float cornerCorrectionMaxDistance = 0.09f;

        [Range(1, 8)]
        [Tooltip("Number of lateral probe increments tested per side during corner correction.")]
        public int cornerCorrectionSteps = 4;

        [Min(0f)]
        [Tooltip("Upward slope step offset allowed when resolving small overlaps.")]
        public float maxDepenetrationPerTick = 0.1f;

        [Header("Simulation Reference")]
        [Min(0.001f)]
        [Tooltip("Default fixed tick delta used when level generation queries run without specifying one.")]
        public float referenceFixedDeltaTime = 0.02f;

        /// <summary>Base upward gravity magnitude (positive scalar, units/s²).</summary>
        public float BaseGravity => (2f * jumpHeight) / (timeToApex * timeToApex);

        /// <summary>Initial upward velocity required to reach <see cref="jumpHeight"/> in <see cref="timeToApex"/>.</summary>
        public float JumpTakeOffVelocity => BaseGravity * timeToApex;

        /// <summary>Gravity magnitude applied when descending (positive scalar, units/s²).</summary>
        public float FallGravity => BaseGravity * fallGravityMultiplier;

        /// <summary>Gravity magnitude applied when rising after early jump release (positive scalar, units/s²).</summary>
        public float LowJumpGravity => BaseGravity * lowJumpMultiplier;

        /// <summary>Exact peak height achieved by the discrete tick simulator for a full held jump.</summary>
        public float GetMaxJumpHeight(float fixedDeltaTime = -1f)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            return MovementSimulator.GetMaxJumpHeight(this, dt);
        }

        /// <summary>Exact horizontal distance covered by a full running jump returning to starting elevation.</summary>
        public float GetMaxHorizontalJumpDistance(float fixedDeltaTime = -1f, bool includeCoyoteTime = false)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            return MovementSimulator.GetMaxHorizontalJumpDistance(this, dt, includeCoyoteTime);
        }

        /// <summary>Exact horizontal reach when landing at an elevation delta relative to takeoff.</summary>
        public float GetMaxJumpDistanceForElevation(float elevationDelta, float fixedDeltaTime = -1f, bool includeCoyoteTime = false)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            return MovementSimulator.GetMaxJumpDistanceForElevation(this, elevationDelta, dt, includeCoyoteTime);
        }

        /// <summary>Simulates an arbitrary sequence of inputs using the exact runtime movement step.</summary>
        public void SimulateTrajectory(
            Vector2 startPosition,
            IReadOnlyList<MovementInput> inputs,
            float fixedDeltaTime,
            List<TrajectorySample> outputSamples,
            bool startGrounded = true)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            MovementSimulator.SimulateTrajectory(this, startPosition, inputs, dt, outputSamples, startGrounded);
        }

        /// <summary>Simulates a full-speed held jump arc from takeoff until landing at <paramref name="groundY"/>.</summary>
        public void SimulateMaxJumpArc(
            Vector2 startPosition,
            float direction,
            float fixedDeltaTime,
            List<TrajectorySample> outputSamples,
            float groundY = float.NegativeInfinity)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            MovementSimulator.SimulateMaxJumpArc(this, startPosition, direction, dt, outputSamples, groundY);
        }

        /// <summary>Returns true if a running full jump from <paramref name="start"/> can reach <paramref name="target"/>.</summary>
        public bool CanReachPoint(
            Vector2 start,
            Vector2 target,
            float fixedDeltaTime = -1f,
            float horizontalMargin = 0f,
            float verticalMargin = 0f,
            bool includeCoyoteTime = false)
        {
            float dt = fixedDeltaTime > 0f ? fixedDeltaTime : referenceFixedDeltaTime;
            return MovementSimulator.CanReachPoint(this, start, target, dt, horizontalMargin, verticalMargin, includeCoyoteTime);
        }

        private void OnValidate()
        {
            maxMoveSpeed = Mathf.Max(0.1f, maxMoveSpeed);
            groundAcceleration = Mathf.Max(0.1f, groundAcceleration);
            groundDeceleration = Mathf.Max(0.1f, groundDeceleration);
            groundTurnAcceleration = Mathf.Max(0.1f, groundTurnAcceleration);
            airAcceleration = Mathf.Max(0.1f, airAcceleration);
            airDeceleration = Mathf.Max(0.1f, airDeceleration);
            airTurnAcceleration = Mathf.Max(0.1f, airTurnAcceleration);
            jumpHeight = Mathf.Max(0.1f, jumpHeight);
            timeToApex = Mathf.Max(0.05f, timeToApex);
            jumpCutVelocityMultiplier = Mathf.Clamp(jumpCutVelocityMultiplier, 0.1f, 1f);
            fallGravityMultiplier = Mathf.Max(1f, fallGravityMultiplier);
            lowJumpMultiplier = Mathf.Max(1f, lowJumpMultiplier);
            apexVelocityThreshold = Mathf.Max(0f, apexVelocityThreshold);
            apexGravityMultiplier = Mathf.Clamp(apexGravityMultiplier, 0.5f, 1.5f);
            maxFallSpeed = Mathf.Max(1f, maxFallSpeed);
            coyoteTicks = Mathf.Max(0, coyoteTicks);
            jumpBufferTicks = Mathf.Max(0, jumpBufferTicks);
            skinWidth = Mathf.Clamp(skinWidth, 0.001f, 0.05f);
            minMoveDistance = Mathf.Max(0f, minMoveDistance);
            cornerCorrectionMaxDistance = Mathf.Max(0f, cornerCorrectionMaxDistance);
            cornerCorrectionSteps = Mathf.Clamp(cornerCorrectionSteps, 1, 8);
            maxDepenetrationPerTick = Mathf.Max(0f, maxDepenetrationPerTick);
            referenceFixedDeltaTime = Mathf.Max(0.001f, referenceFixedDeltaTime);
        }

        /// <summary>Creates an in-memory default config for tests or fallback runtime safety.</summary>
        public static MovementConfig CreateRuntimeDefault()
        {
            var cfg = CreateInstance<MovementConfig>();
            cfg.hideFlags = HideFlags.DontSave;
            return cfg;
        }
    }
}
