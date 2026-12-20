using System;
using Unity.Netcode;
using UnityEngine;

namespace Platformer.Movement
{
    /// <summary>
    /// Stateless per-tick movement input consumed identically by client prediction,
    /// server reconciliation, and offline level-generator reachability checks.
    /// </summary>
    [Serializable]
    public struct MovementInput : INetworkSerializable, IEquatable<MovementInput>
    {
        /// <summary>Horizontal axis input in [-1, 1].</summary>
        public float moveX;

        /// <summary>True while the jump button is currently held down.</summary>
        public bool jumpHeld;

        /// <summary>Edge-triggered press latched since the previous fixed tick.</summary>
        public bool jumpPressed;

        /// <summary>Edge-triggered release latched since the previous fixed tick.</summary>
        public bool jumpReleased;

        public MovementInput(float moveX, bool jumpHeld, bool jumpPressed, bool jumpReleased)
        {
            this.moveX = Mathf.Clamp(moveX, -1f, 1f);
            this.jumpHeld = jumpHeld;
            this.jumpPressed = jumpPressed;
            this.jumpReleased = jumpReleased;
        }

        public static MovementInput Idle => new MovementInput(0f, false, false, false);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref moveX);
            serializer.SerializeValue(ref jumpHeld);
            serializer.SerializeValue(ref jumpPressed);
            serializer.SerializeValue(ref jumpReleased);
        }

        public bool Equals(MovementInput other)
        {
            return Mathf.Approximately(moveX, other.moveX)
                && jumpHeld == other.jumpHeld
                && jumpPressed == other.jumpPressed
                && jumpReleased == other.jumpReleased;
        }

        public override bool Equals(object obj) => obj is MovementInput other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(moveX, jumpHeld, jumpPressed, jumpReleased);
    }

    /// <summary>
    /// Tick-stamped input packet sent from owning client to server for rollback/reconciliation.
    /// </summary>
    [Serializable]
    public struct InputPayload : INetworkSerializable
    {
        public int tick;
        public MovementInput input;

        public InputPayload(int tick, MovementInput input)
        {
            this.tick = tick;
            this.input = input;
        }

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref tick);
            serializer.SerializeValue(ref input);
        }
    }

    /// <summary>
    /// Complete deterministic kinematic simulation state for one fixed tick.
    /// Uses integer tick counters rather than floating-point Time.time timers so
    /// prediction, reconciliation, and offline trajectory queries match bit-for-bit.
    /// </summary>
    [Serializable]
    public struct MovementState : INetworkSerializable
    {
        public Vector2 position;
        public Vector2 velocity;
        public Vector2 groundNormal;

        public bool isGrounded;
        public bool wasGrounded;
        public bool isOnCeiling;
        public bool isTouchingWall;

        /// <summary>-1 when touching a wall to the right, +1 when touching a wall to the left, 0 otherwise.</summary>
        public int wallNormalX;

        /// <summary>Remaining fixed ticks during which a ledge-exit jump is still allowed.</summary>
        public int coyoteTicksRemaining;

        /// <summary>Remaining fixed ticks during which an early jump press remains buffered.</summary>
        public int jumpBufferTicksRemaining;

        /// <summary>True while ascending from a jump initiated by this state.</summary>
        public bool isJumping;

        /// <summary>True once variable-jump velocity cut has already been applied for the current jump.</summary>
        public bool jumpCutApplied;

        /// <summary>+1 facing right, -1 facing left.</summary>
        public int facingDirection;

        public static MovementState CreateDefault(Vector2 startPosition, bool grounded = true)
        {
            return new MovementState
            {
                position = startPosition,
                velocity = Vector2.zero,
                groundNormal = Vector2.up,
                isGrounded = grounded,
                wasGrounded = grounded,
                isOnCeiling = false,
                isTouchingWall = false,
                wallNormalX = 0,
                coyoteTicksRemaining = 0,
                jumpBufferTicksRemaining = 0,
                isJumping = false,
                jumpCutApplied = false,
                facingDirection = 1
            };
        }

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref position);
            serializer.SerializeValue(ref velocity);
            serializer.SerializeValue(ref groundNormal);
            serializer.SerializeValue(ref isGrounded);
            serializer.SerializeValue(ref wasGrounded);
            serializer.SerializeValue(ref isOnCeiling);
            serializer.SerializeValue(ref isTouchingWall);
            serializer.SerializeValue(ref wallNormalX);
            serializer.SerializeValue(ref coyoteTicksRemaining);
            serializer.SerializeValue(ref jumpBufferTicksRemaining);
            serializer.SerializeValue(ref isJumping);
            serializer.SerializeValue(ref jumpCutApplied);
            serializer.SerializeValue(ref facingDirection);
        }
    }

    /// <summary>
    /// Discrete event flags and displacement produced by a single call to
    /// <see cref="MovementSimulator.StepMovement"/>.
    /// </summary>
    public struct MovementStepResult
    {
        public Vector2 deltaPosition;
        public bool jumped;
        public bool usedCoyoteTime;
        public bool usedJumpBuffer;
        public bool jumpCut;
        public bool hitCeiling;
        public bool cornerCorrected;
        public bool landed;
    }

    /// <summary>
    /// One tick sample produced by <see cref="MovementSimulator.SimulateTrajectory"/>
    /// for procedural level-generation validation and editor gizmos.
    /// </summary>
    public readonly struct TrajectorySample
    {
        public readonly int tick;
        public readonly float time;
        public readonly Vector2 position;
        public readonly Vector2 velocity;
        public readonly bool isGrounded;

        public TrajectorySample(int tick, float time, Vector2 position, Vector2 velocity, bool isGrounded)
        {
            this.tick = tick;
            this.time = time;
            this.position = position;
            this.velocity = velocity;
            this.isGrounded = isGrounded;
        }
    }

    /// <summary>
    /// Result of a swept 2D collision move with anti-snag wall handling and corner correction.
    /// </summary>
    public struct SweepCollisionResult
    {
        public Vector2 finalPosition;
        public Vector2 resolvedVelocity;
        public Vector2 groundNormal;
        public bool isGrounded;
        public bool isOnCeiling;
        public bool isTouchingWall;
        public int wallNormalX;
        public bool cornerCorrected;
    }
}
