using Platformer.Core;
using Platformer.Gameplay;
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

        bool jump;
        Vector2 move;
        SpriteRenderer spriteRenderer;
        public Animator animator;

        public Bounds Bounds => collider2d.bounds;

        private NetworkVariable<int> direction = new NetworkVariable<int>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private NetworkVariable<float> velocityX = new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private NetworkVariable<bool> grounded = new NetworkVariable<bool>(true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // Add NetworkVariables for critical state
        // Fixed NetworkVariable declaration
        public NetworkVariable<bool> netControlEnabled = new NetworkVariable<bool>(
            false,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner // Only server can write
        );

        public NetworkVariable<int> netHealth = new NetworkVariable<int>(1,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Owner // Only server can write
        );

        // Replace controlEnabled with network-aware property
        public bool controlEnabled
        {
            get => IsOwner ? _localControlEnabled : netControlEnabled.Value;
            set
            {
                if (IsOwner) _localControlEnabled = value;
                netControlEnabled.Value = value;
            }
        }
        private bool _localControlEnabled;
        private _2DPlatformerMultiplayer inputWrapper;

        void Awake()
        {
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
            if (IsOwner && controlEnabled)
            {
                // Get input from New Input System
                Vector2 moveInput = moveAction.ReadValue<Vector2>();
                move.x = moveInput.x;

                bool jumpPressed = jumpAction.triggered && jumpAction.ReadValue<float>() > 0.5f;
                bool jumpReleased = jumpAction.triggered && jumpAction.ReadValue<float>() < 0.5f;

                if (jumpState == JumpState.Grounded && jumpPressed)
                    jumpState = JumpState.PrepareToJump;
                else if (jumpReleased)
                {
                    stopJump = true;
                    Schedule<PlayerStopJump>().player = this;
                }

                if (moveInput.x > 0.01f)
                    direction.Value = 1;
                else if (moveInput.x <= -0.01f)
                    direction.Value = -1;

                // Set valocity value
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

        void OnDestroy()
        {
            inputWrapper?.Dispose(); // Disposes the InputActionAsset and avoids memory leak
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
                    jumpState = JumpState.Grounded;
                    break;
            }
        }

        protected override void ComputeVelocity()
        {
            if (jump && IsGrounded)
            {
                velocity.y = jumpTakeOffSpeed * GameController.Instance.model.jumpModifier;
                jump = false;
            }
            else if (stopJump)
            {
                stopJump = false;
                if (velocity.y > 0)
                {
                    velocity.y = velocity.y * GameController.Instance.model.jumpDeceleration;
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

                var spawnEvent = Simulation.Schedule<PlayerSpawn>(0);
                spawnEvent.OwnerClientId = OwnerClientId; // Set ownership context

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

        // Server-side health validation
        [ServerRpc]
        public void TakeDamageServerRpc()
        {
            if (netHealth.Value > 0) netHealth.Value--;
            if (netHealth.Value <= 0) RespawnServerRpc();
        }

        [ServerRpc]
        private void RespawnServerRpc()
        {
            netHealth.Value = 3;
            RespawnClientRpc(GameController.Instance.model.spawnPoint.transform.position);
        }

        [ClientRpc]
        private void RespawnClientRpc(Vector3 position)
        {
            Teleport(position);
            // Local effects
        }

    }
}