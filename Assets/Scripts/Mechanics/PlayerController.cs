using Platformer.Core;
using Platformer.Gameplay;
using Platformer.Model;
using Unity.Netcode;
using UnityEngine;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    /// <summary>
    /// This is the main class used to implement control of the player.
    /// It is a superset of the AnimationController class, but is inlined to allow for any kind of customisation.
    /// </summary>
    public class PlayerController : NetworkBehaviour
    {
        public AudioClip jumpAudio;
        public AudioClip respawnAudio;
        public AudioClip ouchAudio;

        public KinematicObject kinematic;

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
        internal Animator animator;
        readonly PlatformerModel model = Simulation.GetModel<PlatformerModel>();

        public Bounds Bounds => collider2d.bounds;

        private NetworkVariable<int> direction = new NetworkVariable<int>(1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        void Awake()
        {
            health = GetComponent<Health>();
            audioSource = GetComponent<AudioSource>();
            collider2d = GetComponent<Collider2D>();
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
        }

        private void Update()
        {
            // IsOwner will also work in a distributed-authoritative scenario as the owner 
            // has the Authority to update the object.
            if (!IsOwner || !IsSpawned) return;

            if (controlEnabled)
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
            kinematic.targetVelocity = Vector2.zero;
            ComputeVelocity();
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
                    if (!kinematic.IsGrounded)
                    {
                        Schedule<PlayerJumped>().player = this;
                        jumpState = JumpState.InFlight;
                    }
                    break;
                case JumpState.InFlight:
                    if (kinematic.IsGrounded)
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

        private void ComputeVelocity()
        {
            if (jump && kinematic.IsGrounded)
            {
                kinematic.velocity.y = jumpTakeOffSpeed * model.jumpModifier;
                jump = false;
            }
            else if (stopJump)
            {
                stopJump = false;
                if (kinematic.velocity.y > 0)
                {
                    kinematic.velocity.y = kinematic.velocity.y * model.jumpDeceleration;
                }
            }

            if (move.x > 0.01f)
            {
                spriteRenderer.flipX = false;
                direction.Value = 1;
            }
            else if (move.x < -0.01f)
            {
                spriteRenderer.flipX = true;
                direction.Value = -1;
            }

            animator.SetBool("grounded", kinematic.IsGrounded);
            animator.SetFloat("velocityX", Mathf.Abs(kinematic.velocity.x) / maxSpeed);

            kinematic.targetVelocity = move * maxSpeed;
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
                GameController.Instance.model.player = this;

                var player = model.player;
                player.collider2d.enabled = true;
                player.controlEnabled = false;
                if (player.audioSource && player.respawnAudio)
                    player.audioSource.PlayOneShot(player.respawnAudio);
                player.health.Increment();
                player.kinematic.Teleport(model.spawnPoint.transform.position);
                player.jumpState = PlayerController.JumpState.Grounded;
                player.animator.SetBool("dead", false);
                model.virtualCamera.Follow = player.transform;
                model.virtualCamera.LookAt = player.transform;
                Simulation.Schedule<EnablePlayerInput>(2f);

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

    }
}