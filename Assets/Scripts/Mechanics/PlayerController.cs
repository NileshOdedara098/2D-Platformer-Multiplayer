using Platformer.Core;
using Platformer.Gameplay;
using Platformer.Model;
using Platformer.Movement;
using Platformer.Networking;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Precision 2D multiplayer platformer controller powered by a pure, tick-based
    /// deterministic simulation (<see cref="MovementSimulator"/>) and anti-snag swept
    /// collisions (<see cref="CollisionSweep2D"/>).
    ///
    /// Owning client samples input in Update() into latched edge flags and consumes them
    /// once per FixedUpdate tick as an <see cref="InputPayload"/>. The exact same
    /// <see cref="MovementConfig"/> is shared with <see cref="LevelGenerator"/> so
    /// procedural jump gaps and platform heights match runtime physics exactly.
    /// </summary>
    public class PlayerController : KinematicObject
    {
        [Header("Input")]
        public PlayerInput playerInput;
        private InputAction moveAction;
        private InputAction jumpAction;

        [Header("Deterministic Movement Config")]
        [Tooltip("Shared physics parameters asset used by both this controller and LevelGenerator.")]
        public MovementConfig movementConfig;

        [Tooltip("Optional explicit solid collision layer mask. Defaults to the Physics2D collision matrix for this GameObject's layer.")]
        public LayerMask collisionMask;

        [Header("Audio")]
        public AudioClip jumpAudio;
        public AudioClip respawnAudio;
        public AudioClip ouchAudio;

        [Header("Legacy Fallback Tuning (used only if MovementConfig is unassigned)")]
        public float maxSpeed = 4.2f;
        public float jumpTakeOffSpeed = 10.8f;

        [Header("State & References")]
        public JumpState jumpState = JumpState.Grounded;
        public Collider2D collider2d;
        public AudioSource audioSource;
        public Health health;
        public bool controlEnabled = true;
        public Animator animator;
        [Tooltip("Room-local Y threshold below which this player triggers death/respawn.")]
        public float deathPlaneLocalY = -10f;

        SpriteRenderer spriteRenderer;
        OwnerNetworkAnimator ownerNetworkAnimator;
        RoomEntity roomEntity;
        readonly PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        public Bounds Bounds => collider2d != null ? collider2d.bounds : new Bounds(transform.position, Vector3.zero);

        /// <summary>Current deterministic simulation state (authoritative on owning client).</summary>
        public MovementState CurrentMovementState => movementState;

        /// <summary>Last fixed simulation tick processed by this controller.</summary>
        public int CurrentTick => currentTick;

        private MovementState movementState;
        private MovementConfig activeConfig;
        private bool ownsRuntimeConfig;
        private int currentTick;

        // Input buffered from Update() and consumed atomically on each FixedUpdate tick.
        private float cachedMoveX;
        private bool cachedJumpHeld;
        private bool pendingJumpPressed;
        private bool pendingJumpReleased;

        private readonly NetworkVariable<int> direction = new NetworkVariable<int>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<float> velocityX = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<bool> grounded = new NetworkVariable<bool>(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Server-authoritative control gate (matches existing GameController & VictoryZone contracts).
        public NetworkVariable<bool> netControlEnabled = new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server
        );

        public bool ControlEnabled => netControlEnabled.Value;
        private _2DPlatformerMultiplayer inputWrapper;

        void Awake()
        {
            body = GetComponent<Rigidbody2D>();
            health = GetComponent<Health>();
            collider2d = GetComponent<Collider2D>();
            roomEntity = GetComponent<RoomEntity>();
#if !UNITY_SERVER
            audioSource = GetComponent<AudioSource>();
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
            ownerNetworkAnimator = GetComponent<OwnerNetworkAnimator>();
#endif

            ResolveActiveConfig();

#if !UNITY_SERVER
            if (playerInput == null)
                playerInput = gameObject.AddComponent<PlayerInput>();

            inputWrapper = new _2DPlatformerMultiplayer();
            playerInput.actions = inputWrapper.asset;

            moveAction = inputWrapper.Player.Move;
            jumpAction = inputWrapper.Player.Jump;

            inputWrapper.Player.Enable();
#endif

            Vector2 initialPos = body != null ? body.position : (Vector2)transform.position;
            movementState = MovementState.CreateDefault(initialPos, grounded: false);
        }

        protected override void Start()
        {
            base.Start();
            ConfigureContactFilter();
        }

        private void ResolveActiveConfig()
        {
            if (movementConfig != null)
            {
                activeConfig = movementConfig;
                ownsRuntimeConfig = false;
            }
            else if (activeConfig == null)
            {
                activeConfig = MovementConfig.CreateRuntimeDefault();
                activeConfig.maxMoveSpeed = Mathf.Max(0.1f, maxSpeed);
                activeConfig.minGroundNormalY = minGroundNormalY;
                ownsRuntimeConfig = true;
            }
        }

        private void ConfigureContactFilter()
        {
            contactFilter.useTriggers = false;
            int mask = collisionMask.value != 0
                ? collisionMask.value
                : Physics2D.GetLayerCollisionMask(gameObject.layer);
            contactFilter.SetLayerMask(mask);
            contactFilter.useLayerMask = true;
        }

        protected override void Update()
        {
#if UNITY_SERVER
            return;
#else
            // Capture local player input strictly on the owning client and latch edge events
            // so taps occurring between fixed ticks are never dropped or double-processed.
            if (IsOwner && ControlEnabled && (MatchMakerManager.Instance == null || !MatchMakerManager.Instance._gameEnded))
            {
                Vector2 moveInput = moveAction.ReadValue<Vector2>();
                cachedMoveX = moveInput.x;
                cachedJumpHeld = jumpAction.IsPressed();

                if (jumpAction.WasPressedThisFrame())
                    pendingJumpPressed = true;

                if (jumpAction.WasReleasedThisFrame())
                    pendingJumpReleased = true;
            }
            else
            {
                cachedMoveX = 0f;
                cachedJumpHeld = false;
            }

            // Apply smoothed visual orientation & animator parameters from latest synced state.
            ApplyVisuals();
#endif
        }

        protected override void FixedUpdate()
        {
            if (!IsOwner || body == null)
                return;

            // Guard against external components (e.g. NGO) switching the owner body back to Dynamic.
            if (body.bodyType != RigidbodyType2D.Kinematic)
                body.bodyType = RigidbodyType2D.Kinematic;

            ResolveActiveConfig();

            bool allowInput = ControlEnabled && (MatchMakerManager.Instance == null || !MatchMakerManager.Instance._gameEnded);
            MovementInput input = allowInput
                ? new MovementInput(cachedMoveX, cachedJumpHeld, pendingJumpPressed, pendingJumpReleased)
                : MovementInput.Idle;

            // Atomically consume edge-triggered jump flags for this tick.
            pendingJumpPressed = false;
            pendingJumpReleased = false;

            var payload = new InputPayload(currentTick, input);
            MovementStepResult stepResult = StepSimulationTick(in payload, Time.fixedDeltaTime);
            currentTick++;

            HandleStepEvents(in stepResult);
            SyncNetworkVariables();

            // Room-local fall-out-of-world guard (works at any spatial grid offset along X).
            if (!isDead && IsBelowRoomDeathPlane(movementState.position))
            {
                HandleDeath();
            }
        }

        private bool IsBelowRoomDeathPlane(Vector2 worldPos)
        {
            Vector3 roomOrigin = roomEntity != null ? roomEntity.GetRoomOrigin() : Vector3.zero;
            float thresholdLocalY = deathPlaneLocalY;
            if (MultiRoomManager.Instance != null && roomEntity != null)
            {
                LevelGenerator lg = MultiRoomManager.Instance.GetLevelGeneratorForRoom(roomEntity.EffectiveRoomId);
                if (lg != null) thresholdLocalY = lg.deathPlaneLocalY;
            }
            return (worldPos.y - roomOrigin.y) < thresholdLocalY;
        }

        public Vector3 ResolveRespawnPosition()
        {
            if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
            if (roomEntity != null && roomEntity.EffectiveRoomId != RoomEntity.UnassignedRoomId)
            {
                if (MultiRoomManager.Instance != null)
                {
                    return MultiRoomManager.Instance.GetRoomSpawnPosition(roomEntity.EffectiveRoomId);
                }
                return roomEntity.GetRoomOrigin() + new Vector3(1.2f, 1.5f, 0f);
            }

            if (GameController.Instance != null && GameController.Instance.model.spawnPoint != null)
            {
                return GameController.Instance.model.spawnPoint.transform.position;
            }
            return transform.position;
        }

        /// <summary>
        /// Executes one deterministic movement + anti-snag collision tick.
        /// Can be invoked directly by server reconciliation, replay buffers, or tests.
        /// </summary>
        public MovementStepResult SimulateExternalTick(in InputPayload payload, float fixedDeltaTime)
        {
            ResolveActiveConfig();
            return StepSimulationTick(in payload, fixedDeltaTime);
        }

        private MovementStepResult StepSimulationTick(in InputPayload payload, float fixedDeltaTime)
        {
            MovementStepResult stepResult = MovementSimulator.StepMovement(
                ref movementState,
                in payload.input,
                fixedDeltaTime,
                activeConfig);

            SweepCollisionResult sweep = CollisionSweep2D.MoveAndCollide(
                body,
                collider2d,
                movementState.position,
                stepResult.deltaPosition,
                movementState.velocity,
                movementState.groundNormal,
                movementState.wasGrounded,
                contactFilter,
                hitBuffer,
                activeConfig);

            MovementSimulator.ApplyPostCollisionState(ref movementState, in sweep, ref stepResult);

            // Unity 6 API: Kinematic body motion uses MovePosition + zero linearVelocity.
            body.linearVelocity = Vector2.zero;
            body.MovePosition(movementState.position);

            // Mirror state onto legacy KinematicObject fields for compatibility.
            velocity = movementState.velocity;
            groundNormal = movementState.groundNormal;
            IsGrounded = movementState.isGrounded;

            return stepResult;
        }

        private void HandleStepEvents(in MovementStepResult stepResult)
        {
            if (stepResult.jumped)
            {
                jumpState = JumpState.InFlight;
                Schedule<PlayerJumped>().player = this;
            }
            else if (stepResult.landed)
            {
                jumpState = JumpState.Grounded;
                Schedule<PlayerLanded>().player = this;
            }
            else if (movementState.isGrounded)
            {
                jumpState = JumpState.Grounded;
            }
            else
            {
                jumpState = JumpState.InFlight;
            }

            if (stepResult.jumpCut)
            {
                Schedule<PlayerStopJump>().player = this;
            }
        }

        private void SyncNetworkVariables()
        {
            if (!IsSpawned || !IsOwner)
                return;

            float speedNorm = activeConfig != null && activeConfig.maxMoveSpeed > 0.001f
                ? Mathf.Abs(movementState.velocity.x) / activeConfig.maxMoveSpeed
                : 0f;

            if (direction.Value != movementState.facingDirection)
                direction.Value = movementState.facingDirection;

            if (Mathf.Abs(velocityX.Value - speedNorm) > 0.01f)
                velocityX.Value = speedNorm;

            if (grounded.Value != movementState.isGrounded)
                grounded.Value = movementState.isGrounded;
        }

        private void ApplyVisuals()
        {
#if !UNITY_SERVER
            int dir = IsOwner ? movementState.facingDirection : direction.Value;
            if (spriteRenderer != null)
            {
                if (dir >= 1)
                    spriteRenderer.flipX = false;
                else if (dir <= -1)
                    spriteRenderer.flipX = true;
            }

            if (animator != null && (IsOwner || ownerNetworkAnimator == null))
            {
                bool isGroundedVis = IsOwner ? movementState.isGrounded : grounded.Value;
                float speedVis = IsOwner
                    ? (activeConfig != null && activeConfig.maxMoveSpeed > 0.001f
                        ? Mathf.Abs(movementState.velocity.x) / activeConfig.maxMoveSpeed
                        : 0f)
                    : velocityX.Value;

                animator.SetBool("grounded", isGroundedVis);
                animator.SetFloat("velocityX", speedVis);
            }
#endif
        }

        public override void Bounce(float value)
        {
            base.Bounce(value);
            movementState.velocity.y = value;
            movementState.isGrounded = false;
            movementState.groundNormal = Vector2.up;
            movementState.coyoteTicksRemaining = 0;
            movementState.isJumping = value > 0f;
            movementState.jumpCutApplied = false;
        }

        public override void Bounce(Vector2 dir)
        {
            base.Bounce(dir);
            movementState.velocity = dir;
            movementState.isGrounded = false;
            movementState.groundNormal = Vector2.up;
            movementState.coyoteTicksRemaining = 0;
            movementState.isJumping = dir.y > 0f;
            movementState.jumpCutApplied = false;
        }

        public override void Teleport(Vector3 position)
        {
            base.Teleport(position);
            movementState = MovementState.CreateDefault(position, grounded: false);
            pendingJumpPressed = false;
            pendingJumpReleased = false;
        }

        public override void OnDestroy()
        {
            inputWrapper?.Disable();
            inputWrapper?.Dispose();

            if (ownsRuntimeConfig && activeConfig != null)
            {
                Destroy(activeConfig);
                activeConfig = null;
            }

            base.OnDestroy();
        }

        public enum JumpState
        {
            Grounded,
            PrepareToJump,
            Jumping,
            InFlight,
            Landed
        }

        public override void OnNetworkSpawn()
        {
            direction.OnValueChanged += On_Direction_StateChanged;
            velocityX.OnValueChanged += On_velocityX_StateChanged;
            grounded.OnValueChanged += On_grounded_StateChanged;
            if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
            if (roomEntity != null) roomEntity.OnRoomIdChanged += OnRoomIdChanged;

            if (IsOwner)
            {
                if (body != null && body.bodyType != RigidbodyType2D.Kinematic)
                    body.bodyType = RigidbodyType2D.Kinematic;

#if !UNITY_SERVER
                if (IsLocalPlayer && MatchMakerManager.Instance != null && MatchMakerManager.Instance.m_PlayerControls != null)
                {
                    MatchMakerManager.Instance.m_PlayerControls.SetActive(true);
                }
#endif

                if (GameController.Instance != null)
                {
                    GameController.Instance.model.player = this;
                }
                else
                {
                    Debug.Log("GameController Instance null");
                }

                Respawn();

#if !UNITY_SERVER
                if (spriteRenderer != null)
                {
                    spriteRenderer.sortingOrder = 5;
                }
#endif
            }
            else
            {
#if !UNITY_SERVER
                if (spriteRenderer != null)
                {
                    spriteRenderer.sortingOrder = 4;
                }
#endif
            }
        }

        public override void OnNetworkDespawn()
        {
            direction.OnValueChanged -= On_Direction_StateChanged;
            velocityX.OnValueChanged -= On_velocityX_StateChanged;
            grounded.OnValueChanged -= On_grounded_StateChanged;
            if (roomEntity != null) roomEntity.OnRoomIdChanged -= OnRoomIdChanged;
        }

        private void OnRoomIdChanged(int previousRoomId, int newRoomId)
        {
#if !UNITY_SERVER
            if (IsOwner && newRoomId != RoomEntity.UnassignedRoomId &&
                GameController.Instance != null && GameController.Instance.model.virtualCamera != null)
            {
                GameController.Instance.model.virtualCamera.Follow = transform;
                GameController.Instance.model.virtualCamera.LookAt = transform;
            }
#endif
        }

        public void On_Direction_StateChanged(int previous, int current)
        {
#if !UNITY_SERVER
            if (spriteRenderer == null) return;
            if (current >= 1)
                spriteRenderer.flipX = false;
            else if (current <= -1)
                spriteRenderer.flipX = true;
#endif
        }

        public void On_velocityX_StateChanged(float previous, float current)
        {
#if !UNITY_SERVER
            // OwnerNetworkAnimator is the single writer for remote Animator parameters.
            if (animator != null && ownerNetworkAnimator == null)
                animator.SetFloat("velocityX", current);
#endif
        }

        public void On_grounded_StateChanged(bool previous, bool current)
        {
#if !UNITY_SERVER
            if (animator != null && ownerNetworkAnimator == null)
                animator.SetBool("grounded", current);
#endif
        }

        private bool isDead;
        private float invulnerableUntil;

        public bool IsDead => isDead;
        public bool IsInvulnerable => Time.time < invulnerableUntil;

        public void HandleDeath()
        {
            if (isDead) return;
            isDead = true;
            SetControlEnabled(false);
            HandleDeathEffects();
            StartCoroutine(RespawnAfterDelay(2f));
        }

        private void HandleDeathEffects()
        {
#if !UNITY_SERVER
            if (IsOwner)
            {
                if (animator != null)
                {
                    animator.SetTrigger("hurt");
                    animator.SetBool("dead", true);
                }
                if (audioSource && ouchAudio)
                    audioSource.PlayOneShot(ouchAudio);
                if (GameController.Instance != null && GameController.Instance.model.virtualCamera != null)
                {
                    GameController.Instance.model.virtualCamera.Follow = null;
                    GameController.Instance.model.virtualCamera.LookAt = null;
                }
            }
#endif
        }

        private IEnumerator RespawnAfterDelay(float delay)
        {
            yield return new WaitForSeconds(delay);
            Respawn();
        }

        private void Respawn()
        {
            isDead = false;
            invulnerableUntil = Time.time + 0.75f;
            if (health != null)
            {
                health.ResetHealth();
            }
            Teleport(ResolveRespawnPosition());
            SetControlEnabled(true);

#if !UNITY_SERVER
            if (IsOwner)
            {
                if (animator != null)
                    animator.SetBool("dead", false);
                if (audioSource && respawnAudio)
                    audioSource.PlayOneShot(respawnAudio);
                if (GameController.Instance != null && GameController.Instance.model.virtualCamera != null)
                {
                    GameController.Instance.model.virtualCamera.Follow = transform;
                    GameController.Instance.model.virtualCamera.LookAt = transform;
                }
            }
#endif
        }

        private void SetControlEnabled(bool enabled)
        {
            if (!IsSpawned) return;
            if (IsServer)
            {
                netControlEnabled.Value = enabled;
            }
            else if (IsOwner)
            {
                SetControlEnabledRpc(enabled);
            }
        }

        [Rpc(SendTo.Server)]
        private void SetControlEnabledRpc(bool enabled)
        {
            netControlEnabled.Value = enabled;
        }
    }
}
