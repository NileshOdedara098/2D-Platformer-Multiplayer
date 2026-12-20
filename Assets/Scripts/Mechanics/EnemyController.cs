using Platformer.Gameplay;
using Unity.Netcode;
using UnityEngine;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Networked static or patrolling enemy with deterministic ServerTime-driven patrol motion
    /// and server-authoritative stomp/death synchronization across all clients.
    /// Safe to use in offline scenes (falls back cleanly when not spawned by NetworkManager).
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class EnemyController : NetworkBehaviour
    {
        [Header("Legacy Offline Patrol")]
        public PatrolPath path;
        public AudioClip ouch;

        [Header("Preview / Offline Config")]
        [SerializeField] private bool offlineIsPatrolling;
        [SerializeField] private Vector2 offlinePatrolStart;
        [SerializeField] private Vector2 offlinePatrolEnd;
        [SerializeField] private float offlinePatrolSpeed = 1.15f;

        // Server-authoritative synced configuration & state (zero per-frame Transform RPC cost).
        public readonly NetworkVariable<bool> netIsPatrolling = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        public readonly NetworkVariable<Vector2> netPatrolStart = new(
            Vector2.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        public readonly NetworkVariable<Vector2> netPatrolEnd = new(
            Vector2.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        public readonly NetworkVariable<float> netPatrolSpeed = new(
            1.15f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        public readonly NetworkVariable<bool> netIsDead = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        internal PatrolPath.Mover mover;
        internal AnimationController control;
        internal Collider2D _collider;
        internal AudioSource _audio;
        private SpriteRenderer spriteRenderer;
        private Animator animator;
        private bool localDead;
        private Vector2 lastPos;

        public Bounds Bounds => _collider != null ? _collider.bounds : new Bounds(transform.position, Vector3.one * 0.5f);
        public bool IsDead => IsSpawned ? netIsDead.Value : localDead;
        public bool IsPatrolling => IsSpawned ? netIsPatrolling.Value : offlineIsPatrolling;
        public Vector2 PatrolStart => IsSpawned ? netPatrolStart.Value : offlinePatrolStart;
        public Vector2 PatrolEnd => IsSpawned ? netPatrolEnd.Value : offlinePatrolEnd;

        void Awake()
        {
            control = GetComponent<AnimationController>();
            _collider = GetComponent<Collider2D>();
            _audio = GetComponent<AudioSource>();
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
            lastPos = transform.position;
        }

        public override void OnNetworkSpawn()
        {
            netIsDead.OnValueChanged += OnDeadChanged;

            if (IsServer)
            {
                netIsPatrolling.Value = offlineIsPatrolling;
                netPatrolStart.Value = offlinePatrolStart;
                netPatrolEnd.Value = offlinePatrolEnd;
                netPatrolSpeed.Value = offlinePatrolSpeed;
            }

            if (control != null)
            {
                // Networked deterministic patrol drives transform directly so AnimationController
                // does not fight ServerTime positioning.
                control.enabled = false;
            }

            if (netIsDead.Value)
            {
                ApplyDeathVisuals(playSound: false);
            }
            else
            {
                UpdateDeterministicPatrol(GetSyncedTime());
            }
        }

        public override void OnNetworkDespawn()
        {
            netIsDead.OnValueChanged -= OnDeadChanged;
            base.OnNetworkDespawn();
        }

        /// <summary>
        /// Configures patrol parameters before calling NetworkObject.Spawn() (server) or in EditMode previews.
        /// </summary>
        public void ConfigureServerSide(bool isPatrolling, Vector2 startWorld, Vector2 endWorld, float speed)
        {
            offlineIsPatrolling = isPatrolling;
            offlinePatrolStart = startWorld;
            offlinePatrolEnd = endWorld;
            offlinePatrolSpeed = Mathf.Max(0.1f, speed);

            if (IsSpawned && IsServer)
            {
                netIsPatrolling.Value = offlineIsPatrolling;
                netPatrolStart.Value = offlinePatrolStart;
                netPatrolEnd.Value = offlinePatrolEnd;
                netPatrolSpeed.Value = offlinePatrolSpeed;
            }

            if (control != null)
            {
                control.enabled = false;
            }
            transform.position = new Vector3(startWorld.x, startWorld.y, transform.position.z);
            lastPos = startWorld;
        }

        void OnTriggerEnter2D(Collider2D other)
        {
            TryHandlePlayerContact(other.GetComponent<PlayerController>());
        }

        void OnCollisionEnter2D(Collision2D collision)
        {
            TryHandlePlayerContact(collision.gameObject.GetComponent<PlayerController>());
        }

        private void TryHandlePlayerContact(PlayerController player)
        {
            if (IsDead || player == null) return;
            if (player.IsSpawned && !player.IsLocalPlayer) return;

            var ev = Schedule<PlayerEnemyCollision>();
            ev.player = player;
            ev.enemy = this;
        }

        /// <summary>
        /// Triggers death locally (offline) or requests server-authoritative kill sync (online).
        /// </summary>
        public void RequestKill()
        {
            if (IsDead) return;

            if (IsSpawned)
            {
                if (IsServer)
                    netIsDead.Value = true;
                else
                    RequestKillServerRpc();
            }
            else
            {
                localDead = true;
                ApplyDeathVisuals(playSound: true);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestKillServerRpc()
        {
            if (!netIsDead.Value)
            {
                netIsDead.Value = true;
            }
        }

        private void OnDeadChanged(bool _, bool dead)
        {
            if (dead)
            {
                ApplyDeathVisuals(playSound: true);
            }
        }

        private void ApplyDeathVisuals(bool playSound)
        {
            localDead = true;
            if (_collider != null) _collider.enabled = false;
            if (control != null) control.enabled = false;

            // Clear squash & fade visual cue for defeated enemy
            Vector3 s = transform.localScale;
            transform.localScale = new Vector3(s.x * 1.15f, s.y * 0.35f, s.z);
            if (spriteRenderer != null)
            {
                Color c = spriteRenderer.color;
                c.a = 0.55f;
                spriteRenderer.color = c;
            }

            if (playSound && _audio != null && ouch != null)
            {
                _audio.PlayOneShot(ouch);
            }
        }

        void Update()
        {
            if (IsDead) return;

            // Legacy SampleScene PatrolPath support
            if (!IsSpawned && path != null && control != null && control.enabled)
            {
                if (mover == null) mover = path.CreateMover(control.maxSpeed * 0.5f);
                control.move.x = Mathf.Clamp(mover.Position.x - transform.position.x, -1, 1);
                return;
            }

            UpdateDeterministicPatrol(GetSyncedTime());
        }

        private void UpdateDeterministicPatrol(double time)
        {
            bool patrolling = IsSpawned ? netIsPatrolling.Value : offlineIsPatrolling;
            Vector2 start = IsSpawned ? netPatrolStart.Value : offlinePatrolStart;
            Vector2 end = IsSpawned ? netPatrolEnd.Value : offlinePatrolEnd;
            float speed = IsSpawned ? netPatrolSpeed.Value : offlinePatrolSpeed;

            if (!patrolling)
            {
                if (animator != null)
                {
                    animator.SetBool("grounded", true);
                    animator.SetFloat("velocityX", 0f);
                }
                return;
            }

            float dist = Vector2.Distance(start, end);
            if (dist < 0.05f || speed <= 0.01f) return;

            float travelled = Mathf.PingPong((float)(time * speed), dist);
            float t = travelled / dist;
            Vector2 targetPos = Vector2.Lerp(start, end, t);

            float dx = targetPos.x - lastPos.x;
            transform.position = new Vector3(targetPos.x, targetPos.y, transform.position.z);
            lastPos = targetPos;

            if (spriteRenderer != null && Mathf.Abs(dx) > 0.0001f)
            {
                spriteRenderer.flipX = dx < 0f;
            }

            if (animator != null)
            {
                animator.SetBool("grounded", true);
                animator.SetFloat("velocityX", Mathf.Clamp01(speed / 2f));
            }
        }

        private double GetSyncedTime()
        {
            if (IsSpawned && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                return NetworkManager.Singleton.ServerTime.Time;
            return Time.time;
        }

        void OnDrawGizmosSelected()
        {
            if (!IsPatrolling) return;
            Vector2 a = PatrolStart;
            Vector2 b = PatrolEnd;
            Gizmos.color = new Color(1f, 0.45f, 0.2f, 0.9f);
            Gizmos.DrawLine(new Vector3(a.x, a.y, 0f), new Vector3(b.x, b.y, 0f));
            Gizmos.DrawWireSphere(new Vector3(a.x, a.y, 0f), 0.12f);
            Gizmos.DrawWireSphere(new Vector3(b.x, b.y, 0f), 0.12f);
        }
    }
}
