using UnityEngine;
using Platformer.Gameplay;
using static Platformer.Core.Simulation;
using Platformer.Model;
using Platformer.Core;
using Unity.Netcode;

namespace Platformer.Mechanics
{
    /// <summary>
    /// This is the main class used to implement control of the player.
    /// It is a superset of the AnimationController class, but is inlined to allow for any kind of customisation.
    /// </summary>
    public class PlayerController : KinematicObject
    {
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
        internal Animator animator;

        public Bounds Bounds => collider2d.bounds;

        private NetworkVariable<int> direction = new NetworkVariable<int>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        // Add NetworkVariables for critical state
        public NetworkVariable<bool> netControlEnabled = new NetworkVariable<bool>();
        public NetworkVariable<int> netHealth = new NetworkVariable<int>(3);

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

        void Awake()
        {
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
        }

        protected override void Update()
        {
            if (IsOwner && controlEnabled)
            {
                move.x = Input.GetAxis("Horizontal");
                if (jumpState == JumpState.Grounded && Input.GetButtonDown("Jump"))
                    jumpState = JumpState.PrepareToJump;
                else if (Input.GetButtonUp("Jump"))
                {
                    stopJump = true;
                    Schedule<PlayerStopJump>().player = this;
                }
            }
            else
            {
                move.x = 0;
            }
            UpdateJumpState();
            base.Update();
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

            if (move.x > 0.01f)
                spriteRenderer.flipX = false;
            else if (move.x < -0.01f)
                spriteRenderer.flipX = true;

            animator.SetBool("grounded", IsGrounded);
            animator.SetFloat("velocityX", Mathf.Abs(velocity.x) / maxSpeed);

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
            direction.OnValueChanged += OnStateChanged;

            // has the Authority to update the object.
            if (IsOwner)
            {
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
            direction.OnValueChanged -= OnStateChanged;
        }

        public void OnStateChanged(int previous, int current)
        {
            // note: `State.Value` will be equal to `current` here
            if (direction.Value > 0.01f)
            {
                spriteRenderer.flipX = false;
            }
            else if (direction.Value < -0.01f)
            {
                spriteRenderer.flipX = true;
            }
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