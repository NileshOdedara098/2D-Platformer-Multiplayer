using Platformer.Core;
using Platformer.Gameplay;
using Platformer.Model;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    /// <summary>
    /// This is the main class used to implement control of the player.
    /// It is a superset of the AnimationController class, but is inlined to allow for any kind of customisation.
    /// </summary>
    public class PlayerController : KinematicObject
    {
        // Add Input System Fields
        public PlayerInput playerInput;
        private InputAction moveAction;
        private InputAction jumpAction;

        public AudioClip jumpAudio;
        public AudioClip respawnAudio;
        public AudioClip ouchAudio;

        /// <summary>
        /// Max horizontal speed of the player.
        /// </summary>
        public float maxSpeed = 7;
        /// <summary>
        /// Initial jump velocity at the start of a jump.
        /// </summary>
        public float jumpTakeOffSpeed = 7;

        public JumpState jumpState = JumpState.Grounded;
        private bool stopJump;
        /*internal new*/
        public Collider2D collider2d;
        /*internal new*/
        public AudioSource audioSource;
        public Health health;
        public bool controlEnabled = true;

        bool jump;
        Vector2 move;
        SpriteRenderer spriteRenderer;
        public Animator animator;
        readonly PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        public Bounds Bounds => collider2d.bounds;

        private NetworkVariable<int> direction = new NetworkVariable<int>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private NetworkVariable<float> velocityX = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private NetworkVariable<bool> grounded = new NetworkVariable<bool>(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Change NetworkVariable write permissions to Server
        public NetworkVariable<bool> netControlEnabled = new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server // Changed to Server
        );

        // Remove the old controlEnabled property and replace with direct access
        public bool ControlEnabled => netControlEnabled.Value;
        private _2DPlatformerMultiplayer inputWrapper;

        void Awake()
        {
            health = GetComponent<Health>();
            audioSource = GetComponent<AudioSource>();
            collider2d = GetComponent<Collider2D>();
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
            // Initialize Input System            
            if (playerInput == null)
                playerInput = gameObject.AddComponent<PlayerInput>();

            inputWrapper = new _2DPlatformerMultiplayer();
            playerInput.actions = inputWrapper.asset;

            moveAction = inputWrapper.Player.Move;
            jumpAction = inputWrapper.Player.Jump;

            inputWrapper.Player.Enable();
        }

        protected override void Update()
        {
            if (IsOwner && ControlEnabled)
            {
                if (MatchMakerManager.Instance != null && MatchMakerManager.Instance._gameEnded)
                    return;

                // Get input from New Input System
                Vector2 moveInput = moveAction.ReadValue<Vector2>();
                move.x = moveInput.x;

                // Proper jump input handling (Input System 6.7)
                bool jumpPressed = jumpAction.WasPressedThisFrame();
                bool jumpReleased = jumpAction.WasReleasedThisFrame();

                // FIX: Use IsGrounded instead of jumpState for jump initiation
                if (IsGrounded && jumpPressed)
                    jumpState = JumpState.PrepareToJump;
                else if (jumpReleased)
                {
                    stopJump = true;
                    Schedule<PlayerStopJump>().player = this;
                }

                if (moveInput.x > 0.01f)
                    direction.Value = 1;
                else if (moveInput.x < -0.01f)
                    direction.Value = -1;

                velocityX.Value = Mathf.Abs(velocity.x) / maxSpeed;
                grounded.Value = IsGrounded;
            }
            else
            {
                move.x = 0;
            }
            UpdateJumpState();
            base.Update();
        }

        public override void OnDestroy()
        {
            inputWrapper?.Disable();
            inputWrapper?.Dispose(); // Disposes the InputActionAsset and avoids memory leak
            base.OnDestroy();
        }

        void UpdateJumpState()
        {
            jump = false;
            switch (jumpState)
            {
                case JumpState.PrepareToJump:
                    jumpState = JumpState.Jumping;
                    jump = true;
                    stopJump = false;
                    break;
                case JumpState.Jumping:
                    if (!IsGrounded)
                    {
                        Schedule<PlayerJumped>().player = this;
                        jumpState = JumpState.InFlight;
                    }
                    break;
                case JumpState.InFlight:
                    if (IsGrounded)
                    {
                        Schedule<PlayerLanded>().player = this;
                        jumpState = JumpState.Landed;
                    }
                    break;
                case JumpState.Landed:
                    // Properly transition to Grounded state
                    jumpState = JumpState.Grounded;
                    break;
            }
        }

        protected override void ComputeVelocity()
        {
            if (jump && IsGrounded)
            {
                velocity.y = jumpTakeOffSpeed * (GameController.Instance != null ? GameController.Instance.model.jumpModifier : model.jumpModifier);
                jump = false;
            }
            else if (stopJump)
            {
                stopJump = false;
                if (velocity.y > 0)
                {
                    velocity.y = velocity.y * (GameController.Instance != null ? GameController.Instance.model.jumpDeceleration : model.jumpDeceleration);
                }
            }

            if (direction.Value >= 1)
                spriteRenderer.flipX = false;
            else if (direction.Value <= -1)
                spriteRenderer.flipX = true;

            animator.SetBool("grounded", grounded.Value);
            animator.SetFloat("velocityX", velocityX.Value);

            targetVelocity = move * maxSpeed;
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

            // has the Authority to update the object.
            if (IsOwner)
            {
                if (IsLocalPlayer)
                {
                    MatchMakerManager.Instance.m_PlayerControls.SetActive(true);
                }

                if (GameController.Instance != null)
                {
                    GameController.Instance.model.player = this;
                }
                else
                {
                    Debug.Log("GameController Instance null");
                }

                // Setup spawn time values
                Respawn();

                if (spriteRenderer != null)
                {
                    spriteRenderer.sortingOrder = 5;
                }
            }
            else
            {
                if (spriteRenderer != null)
                {
                    spriteRenderer.sortingOrder = 4;
                }
            }
        }

        public override void OnNetworkDespawn()
        {
            direction.OnValueChanged -= On_Direction_StateChanged;
            velocityX.OnValueChanged -= On_velocityX_StateChanged;
            grounded.OnValueChanged -= On_grounded_StateChanged;
        }

        public void On_Direction_StateChanged(int previous, int current)
        {
            if (direction.Value >= 1)
                spriteRenderer.flipX = false;
            else if (direction.Value <= -1)
                spriteRenderer.flipX = true;
        }

        public void On_velocityX_StateChanged(float previous, float current)
        {
            animator.SetFloat("velocityX", velocityX.Value);
        }

        public void On_grounded_StateChanged(bool previous, bool current)
        {
            animator.SetBool("grounded", grounded.Value);
        }

        public void HandleDeath()
        {
            SetControlEnabled(false);
            HandleDeathEffects();
            StartCoroutine(RespawnAfterDelay(2f));
        }

        private void HandleDeathEffects()
        {
            if (IsOwner)
            {
                animator.SetTrigger("hurt");
                animator.SetBool("dead", true);
                if (audioSource && ouchAudio)
                    audioSource.PlayOneShot(ouchAudio);
                if (GameController.Instance != null && GameController.Instance.model.virtualCamera != null)
                {
                    GameController.Instance.model.virtualCamera.Follow = null;
                    GameController.Instance.model.virtualCamera.LookAt = null;
                }
            }
        }

        private IEnumerator RespawnAfterDelay(float delay)
        {
            yield return new WaitForSeconds(delay);
            Respawn();
        }

        private void Respawn()
        {
            if (GameController.Instance != null && GameController.Instance.model.spawnPoint != null)
            {
                Teleport(GameController.Instance.model.spawnPoint.transform.position);
            }
            SetControlEnabled(true);

            if (IsOwner)
            {
                animator.SetBool("dead", false);
                if (audioSource && respawnAudio)
                    audioSource.PlayOneShot(respawnAudio);
                if (GameController.Instance != null && GameController.Instance.model.virtualCamera != null)
                {
                    GameController.Instance.model.virtualCamera.Follow = transform;
                    GameController.Instance.model.virtualCamera.LookAt = transform;
                }
            }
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