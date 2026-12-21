using System.Collections.Generic;
using NUnit.Framework;
using Platformer.Movement;
using UnityEngine;

namespace Game2DPlatformerMultiplayer.Tests.EditMode
{
    public class MovementSimulationTests
    {
        private MovementConfig config;
        private const float FixedDt = 0.02f;

        [SetUp]
        public void SetUp()
        {
            config = MovementConfig.CreateRuntimeDefault();
        }

        [TearDown]
        public void TearDown()
        {
            if (config != null)
                Object.DestroyImmediate(config);
        }

        [Test]
        public void StepMovement_IsBitForBitDeterministic_ForIdenticalInputs()
        {
            var inputs = new[]
            {
                new MovementInput(1f, false, false, false),
                new MovementInput(1f, false, false, false),
                new MovementInput(1f, true, true, false),
                new MovementInput(1f, true, false, false),
                new MovementInput(1f, true, false, false),
                new MovementInput(1f, false, false, true),
                new MovementInput(-1f, false, false, false),
                new MovementInput(-1f, false, false, false),
                new MovementInput(0f, false, false, false),
            };

            var samplesA = new List<TrajectorySample>();
            var samplesB = new List<TrajectorySample>();

            config.SimulateTrajectory(new Vector2(2f, 1f), inputs, FixedDt, samplesA);
            config.SimulateTrajectory(new Vector2(2f, 1f), inputs, FixedDt, samplesB);

            Assert.AreEqual(samplesA.Count, samplesB.Count);
            for (int i = 0; i < samplesA.Count; i++)
            {
                Assert.AreEqual(samplesA[i].position.x, samplesB[i].position.x);
                Assert.AreEqual(samplesA[i].position.y, samplesB[i].position.y);
                Assert.AreEqual(samplesA[i].velocity.x, samplesB[i].velocity.x);
                Assert.AreEqual(samplesA[i].velocity.y, samplesB[i].velocity.y);
                Assert.AreEqual(samplesA[i].isGrounded, samplesB[i].isGrounded);
            }
        }

        [Test]
        public void CoyoteTime_AllowsJumpWithinTickWindow_AndRejectsAfterExpiry()
        {
            config.coyoteTicks = 6;

            // Within window: walk off ledge for 5 ticks, jump on tick 5.
            var stateOk = MovementState.CreateDefault(Vector2.zero, grounded: true);
            MovementSimulator.StepMovement(ref stateOk, MovementInput.Idle, FixedDt, config);
            stateOk.isGrounded = false;

            MovementStepResult jumpResult = default;
            for (int i = 0; i < 6; i++)
            {
                bool press = i == 5;
                var inp = new MovementInput(0f, press, press, false);
                jumpResult = MovementSimulator.StepMovement(ref stateOk, in inp, FixedDt, config);
            }

            Assert.IsTrue(jumpResult.jumped, "Jump should succeed on the last valid coyote tick.");
            Assert.IsTrue(jumpResult.usedCoyoteTime);

            // Expired: walk off ledge and wait 6 ticks without jumping, then press on tick 6.
            var stateLate = MovementState.CreateDefault(Vector2.zero, grounded: true);
            MovementSimulator.StepMovement(ref stateLate, MovementInput.Idle, FixedDt, config);
            stateLate.isGrounded = false;

            for (int i = 0; i < 6; i++)
                MovementSimulator.StepMovement(ref stateLate, MovementInput.Idle, FixedDt, config);

            var lateInput = new MovementInput(0f, true, true, false);
            var lateResult = MovementSimulator.StepMovement(ref stateLate, in lateInput, FixedDt, config);
            Assert.IsFalse(lateResult.jumped, "Jump must not fire once coyoteTicksRemaining reaches 0.");
        }

        [Test]
        public void JumpBuffer_ExecutesOnExactLandingTick()
        {
            config.jumpBufferTicks = 7;

            var state = MovementState.CreateDefault(Vector2.up * 2f, grounded: false);
            state.coyoteTicksRemaining = 0;

            // Press jump while airborne 4 ticks before landing.
            var press = new MovementInput(0f, true, true, false);
            var first = MovementSimulator.StepMovement(ref state, in press, FixedDt, config);
            Assert.IsFalse(first.jumped);

            for (int i = 0; i < 3; i++)
            {
                var hold = new MovementInput(0f, true, false, false);
                var mid = MovementSimulator.StepMovement(ref state, in hold, FixedDt, config);
                Assert.IsFalse(mid.jumped);
            }

            // Land on ground -> buffered jump fires immediately on this tick.
            state.isGrounded = true;
            var landingInput = new MovementInput(0f, true, false, false);
            var landedStep = MovementSimulator.StepMovement(ref state, in landingInput, FixedDt, config);

            Assert.IsTrue(landedStep.jumped, "Buffered jump should trigger on the exact landing tick.");
            Assert.IsTrue(landedStep.usedJumpBuffer);
            Assert.Greater(state.velocity.y, 0f);
        }

        [Test]
        public void VariableJumpHeight_EarlyReleaseProducesLowerApexThanFullHold()
        {
            float fullHeight = config.GetMaxJumpHeight(FixedDt);

            var state = MovementState.CreateDefault(Vector2.zero, grounded: true);
            float shortHeight = 0f;
            for (int tick = 0; tick < 200; tick++)
            {
                bool press = tick == 0;
                bool held = tick < 3;
                bool released = tick == 3;
                var inp = new MovementInput(0f, held, press, released);
                var step = MovementSimulator.StepMovement(ref state, in inp, FixedDt, config);
                state.position += step.deltaPosition;
                if (state.position.y > shortHeight) shortHeight = state.position.y;
                if (tick > 0 && state.velocity.y <= 0f) break;
            }

            Assert.Greater(fullHeight, config.jumpHeight * 0.85f);
            Assert.Less(shortHeight, fullHeight * 0.75f, "Releasing jump early must noticeably lower jump apex.");
        }

        [Test]
        public void TerminalVelocity_ClampsDownwardSpeedDeterministically()
        {
            var state = MovementState.CreateDefault(Vector2.up * 50f, grounded: false);
            state.coyoteTicksRemaining = 0;

            for (int i = 0; i < 300; i++)
                MovementSimulator.StepMovement(ref state, MovementInput.Idle, FixedDt, config);

            Assert.AreEqual(-config.maxFallSpeed, state.velocity.y, 0.0001f);
        }

        [Test]
        public void TurnAroundBoost_AcceleratesFasterWhenReversingDirection()
        {
            var forward = MovementState.CreateDefault(Vector2.zero, grounded: true);
            var reversing = MovementState.CreateDefault(Vector2.zero, grounded: true);
            reversing.velocity.x = config.maxMoveSpeed;

            var inputRight = new MovementInput(1f, false, false, false);
            var inputLeft = new MovementInput(-1f, false, false, false);

            MovementSimulator.StepMovement(ref forward, in inputRight, FixedDt, config);
            MovementSimulator.StepMovement(ref reversing, in inputLeft, FixedDt, config);

            float forwardDelta = Mathf.Abs(forward.velocity.x);
            float reverseDelta = Mathf.Abs(reversing.velocity.x - config.maxMoveSpeed);

            Assert.Greater(reverseDelta, forwardDelta, "Turn-around boost should change speed faster than forward acceleration.");
        }

        [Test]
        public void ApplyPostCollisionState_WallContactPreservesUpwardVelocity()
        {
            var state = MovementState.CreateDefault(Vector2.zero, grounded: false);
            state.velocity = new Vector2(0f, 8.5f);

            var sweep = new SweepCollisionResult
            {
                finalPosition = new Vector2(1f, 0.17f),
                resolvedVelocity = new Vector2(0f, 8.5f),
                groundNormal = Vector2.up,
                isGrounded = false,
                isOnCeiling = false,
                isTouchingWall = true,
                wallNormalX = -1,
                cornerCorrected = false
            };

            var stepResult = new MovementStepResult();
            MovementSimulator.ApplyPostCollisionState(ref state, in sweep, ref stepResult);

            Assert.AreEqual(8.5f, state.velocity.y, 0.0001f);
            Assert.IsTrue(state.isTouchingWall);
            Assert.AreEqual(-1, state.wallNormalX);
            Assert.AreEqual(Vector2.up, state.groundNormal);
        }

        [Test]
        public void TraversalQueries_MatchDiscreteJumpArcAndRejectUnreachableTargets()
        {
            float maxHeight = config.GetMaxJumpHeight(FixedDt);
            float maxDist = config.GetMaxHorizontalJumpDistance(FixedDt);
            float maxDistWithCoyote = config.GetMaxHorizontalJumpDistance(FixedDt, includeCoyoteTime: true);

            Assert.Greater(maxHeight, 1.5f);
            Assert.Greater(maxDist, 2.0f);
            Assert.Greater(maxDistWithCoyote, maxDist);

            Assert.IsTrue(config.CanReachPoint(Vector2.zero, new Vector2(maxDist * 0.8f, 0f), FixedDt));
            Assert.IsFalse(config.CanReachPoint(Vector2.zero, new Vector2(maxDist * 1.25f, 0f), FixedDt));
            Assert.IsFalse(config.CanReachPoint(Vector2.zero, new Vector2(0f, maxHeight + 0.5f), FixedDt));
            Assert.AreEqual(0f, config.GetMaxJumpDistanceForElevation(maxHeight + 0.5f, FixedDt));
        }

        [Test]
        public void ComputeDepenetrationOffset_IgnoresContactOffsetSkin_AndResolvesOnlyTrueOverlap()
        {
            const float skinAllowance = 0.02f;

            // Resting contact-offset phantom overlap (raw gap +0.005, dist -0.015) -> must NOT push up.
            var resting = new ColliderDistance2D
            {
                isValid = true,
                distance = -0.015f,
                pointA = new Vector2(0f, -0.605f),
                pointB = new Vector2(0f, -0.590f),
            };
            Assert.AreEqual(Vector2.zero, CollisionSweep2D.ComputeDepenetrationOffset(in resting, skinAllowance));

            // True geometric overlap of 0.015 (dist = -0.035) -> must push out by exactly 0.015 (not 0.035).
            var trueOverlap = new ColliderDistance2D
            {
                isValid = true,
                distance = -0.035f,
                pointA = new Vector2(0f, -0.625f),
                pointB = new Vector2(0f, -0.590f),
            };
            Vector2 offset = CollisionSweep2D.ComputeDepenetrationOffset(in trueOverlap, skinAllowance);
            Assert.AreEqual(0f, offset.x, 0.0001f);
            Assert.AreEqual(0.015f, offset.y, 0.0001f);
        }

        [Test]
        public void ColorBasedOnOwnerId_ProducesBrightDistinctColors()
        {
            var seen = new HashSet<Color>();
            for (ulong id = 0; id < 8; id++)
            {
                Color c = ColorBasedOnOwnerId.GetColorForOwner(id);
                Color.RGBToHSV(c, out _, out float s, out float v);
                Assert.GreaterOrEqual(v, 0.8f, $"Owner {id} color is too dark: {c}");
                Assert.GreaterOrEqual(s, 0.4f, $"Owner {id} color lacks contrast: {c}");
                Assert.IsTrue(seen.Add(c), $"Duplicate color for owner {id}: {c}");
            }
        }
    }
}
