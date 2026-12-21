using System.Collections;
using Platformer.Gameplay;
using Platformer.Networking;
using Unity.Netcode;
using UnityEngine;
using static Platformer.Core.Simulation;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Networked static or patrolling enemy with deterministic ServerTime-driven patrol motion,
    /// synced facing/animator state, and server-authoritative death animation + despawn across all clients.
    /// Safe to use in offline scenes (falls back cleanly when not spawned by NetworkManager).
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class EnemyController : NetworkBehaviour
    {
        [Header("Legacy Offline Patrol")]
        public PatrolPath path;
        public AudioClip ouch;

        [Header("Death Feedback")]
        [Min(0.1f)]
        [Tooltip("Seconds to play squash/fade/death clip before despawning the enemy across all clients.")]
        public float deathDespawnDelay = 0.45f;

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

        /// <summary>Optional server-side callback fired once when this enemy is defeated.</summary>
        public System.Action onDefeatedServerCallback;

        internal PatrolPath.Mover mover;
        internal AnimationController control;
        internal Collider2D _collider;
        internal AudioSource _audio;
        private SpriteRenderer spriteRenderer;
        private Animator animator;
        private RoomEntity roomEntity;
        private bool localDead;
        private bool deathRoutineStarted;
        private Vector2 lastPos;
        private Vector3 initialScale;
        private Color initialColor = Color.white;

        private static readonly int AnimVelocityX = Animator.StringToHash("velocityX");
        private static readonly int AnimGrounded = Animator.StringToHash("grounded");
        private static readonly int AnimDeath = Animator.StringToHash("death");

        public Bounds Bounds => _collider != null ? _collider.bounds : new Bounds(transform.position, Vector3.one * 0.5f);
        public bool IsDead => IsSpawned ? netIsDead.Value : localDead;
        public bool IsPatrolling => IsSpawned ? netIsPatrolling.Value : offlineIsPatrolling;
        public Vector2 PatrolStart => (IsSpawned ? netPatrolStart.Value : offlinePatrolStart) + GetRoomOrigin2D();
        public Vector2 PatrolEnd => (IsSpawned ? netPatrolEnd.Value : offlinePatrolEnd) + GetRoomOrigin2D();

        private Vector2 GetRoomOrigin2D()
        {
            if (roomEntity == null) roomEntity = GetComponent<RoomEntity>();
            if (roomEntity == null || roomEntity.EffectiveRoomId == RoomEntity.UnassignedRoomId)
                return Vector2.zero;
            Vector3 origin = roomEntity.GetRoomOrigin();
            return new Vector2(origin.x, origin.y);
        }

        void Awake()
        {
            control = GetComponent<AnimationController>();
            _collider = GetComponent<Collider2D>();
            roomEntity = GetComponent<RoomEntity>();
#if !UNITY_SERVER
            _audio = GetComponent<AudioSource>();
            spriteRenderer = GetComponent<SpriteRenderer>();
            animator = GetComponent<Animator>();
            if (spriteRenderer != null) initialColor = spriteRenderer.color;
#endif
            lastPos = transform.position;
            initialScale = transform.localScale;
        }

        public override void OnNetworkSpawn()
        {
            netIsDead.OnValueChanged += OnDeadChanged;
            netIsPatrolling.OnValueChanged += OnPatrolConfigChangedBool;
            netPatrolStart.OnValueChanged += OnPatrolConfigChangedVec2;
            netPatrolEnd.OnValueChanged += OnPatrolConfigChangedVec2;
            netPatrolSpeed.OnValueChanged += OnPatrolConfigChangedFloat;

            if (IsServer)
            {
                netIsPatrolling.Value = offlineIsPatrolling;
                netPatrolStart.Value = offlinePatrolStart;
                netPatrolEnd.Value = offlinePatrolEnd;
                netPatrolSpeed.Value = offlinePatrolSpeed;
            }

            if (control != null)
            {
                // Deterministic ServerTime patrol drives transform directly so AnimationController
                // does not fight synced positioning.
                control.enabled = false;
            }

            if (netIsDead.Value)
            {
                BeginDeathSequence(playSound: false);
            }
            else
            {
                UpdateDeterministicPatrol(GetSyncedTime());
            }
        }

        public override void OnNetworkDespawn()
        {
            netIsDead.OnValueChanged -= OnDeadChanged;
            netIsPatrolling.OnValueChanged -= OnPatrolConfigChangedBool;
            netPatrolStart.OnValueChanged -= OnPatrolConfigChangedVec2;
            netPatrolEnd.OnValueChanged -= OnPatrolConfigChangedVec2;
            netPatrolSpeed.OnValueChanged -= OnPatrolConfigChangedFloat;
            base.OnNetworkDespawn();
        }

        private void OnPatrolConfigChangedBool(bool _, bool __) => UpdateDeterministicPatrol(GetSyncedTime());
        private void OnPatrolConfigChangedVec2(Vector2 _, Vector2 __) => UpdateDeterministicPatrol(GetSyncedTime());
        private void OnPatrolConfigChangedFloat(float _, float __) => UpdateDeterministicPatrol(GetSyncedTime());

        /// <summary>
        /// Configures patrol parameters before calling NetworkObject.Spawn() (server) or in EditMode previews.
        /// Stores coordinates in room-local space when a <see cref="RoomEntity"/> is attached.
        /// </summary>
        public void ConfigureServerSide(bool isPatrolling, Vector2 startPos, Vector2 endPos, float speed, bool coordinatesAreRoomLocal = false)
        {
            Vector2 origin = coordinatesAreRoomLocal ? Vector2.zero : GetRoomOrigin2D();
            offlineIsPatrolling = isPatrolling;
            offlinePatrolStart = startPos - origin;
            offlinePatrolEnd = endPos - origin;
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
            Vector2 startWorld = offlinePatrolStart + GetRoomOrigin2D();
            transform.position = new Vector3(startWorld.x, startWorld.y, transform.position.z);
            lastPos = startWorld;
            UpdateDeterministicPatrol(GetSyncedTime());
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
            if (player.IsDead || player.IsInvulnerable) return;

            var ev = Schedule<PlayerEnemyCollision>();
            ev.player = player;
            ev.enemy = this;
        }

        /// <summary>
        /// Triggers death locally (offline) or requests server-authoritative kill + despawn sync (online).
        /// </summary>
        public void RequestKill()
        {
            if (IsDead) return;

            if (IsSpawned)
            {
                if (IsServer)
                    KillOnServer();
                else
                    RequestKillServerRpc();
            }
            else
            {
                BeginDeathSequence(playSound: true);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestKillServerRpc(RpcParams rpcParams = default)
        {
            if (MultiRoomManager.Instance != null && roomEntity != null && roomEntity.EffectiveRoomId != RoomEntity.UnassignedRoomId)
            {
                if (!MultiRoomManager.Instance.TryGetClientRoom(rpcParams.Receive.SenderClientId, out int senderRoomId) ||
                    senderRoomId != roomEntity.EffectiveRoomId)
                {
                    return;
                }
            }
            KillOnServer();
        }

        private void KillOnServer()
        {
            if (netIsDead.Value) return;
            netIsDead.Value = true;
            onDefeatedServerCallback?.Invoke();
        }

        private void OnDeadChanged(bool _, bool dead)
        {
            if (dead)
            {
                BeginDeathSequence(playSound: true);
            }
        }

        private void BeginDeathSequence(bool playSound)
        {
            if (deathRoutineStarted) return;
            deathRoutineStarted = true;
            localDead = true;

            if (_collider != null) _collider.enabled = false;
            if (control != null) control.enabled = false;
#if !UNITY_SERVER
            if (animator != null)
            {
                animator.SetFloat(AnimVelocityX, 0f);
                animator.SetTrigger(AnimDeath);
            }
            if (playSound && _audio != null && ouch != null)
            {
                _audio.PlayOneShot(ouch);
            }
#endif

            StartCoroutine(DeathAnimateAndDespawn());
        }

        private IEnumerator DeathAnimateAndDespawn()
        {
            float duration = Mathf.Max(0.1f, deathDespawnDelay);
#if UNITY_SERVER
            yield return new WaitForSeconds(duration);
#else
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);

                // Crisp squash & fade-out curve
                float sx = Mathf.Lerp(1f, 1.25f, t);
                float sy = Mathf.Lerp(1f, 0.2f, t);
                transform.localScale = new Vector3(initialScale.x * sx, initialScale.y * sy, initialScale.z);

                if (spriteRenderer != null)
                {
                    Color c = initialColor;
                    c.a = Mathf.Lerp(initialColor.a, 0f, t);
                    spriteRenderer.color = c;
                }
                yield return null;
            }
#endif

            if (IsSpawned)
            {
                if (IsServer && NetworkObject != null && NetworkObject.IsSpawned)
                {
                    NetworkObject.Despawn(destroy: true);
                }
            }
            else if (Application.isPlaying)
            {
                Destroy(gameObject);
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
            Vector2 origin = GetRoomOrigin2D();
            Vector2 startLocal = IsSpawned ? netPatrolStart.Value : offlinePatrolStart;
            Vector2 endLocal = IsSpawned ? netPatrolEnd.Value : offlinePatrolEnd;
            Vector2 start = startLocal + origin;
            Vector2 end = endLocal + origin;
            float speed = IsSpawned ? netPatrolSpeed.Value : offlinePatrolSpeed;

            if (!patrolling)
            {
                if (IsSpawned && (startLocal.sqrMagnitude > 0.0001f || endLocal.sqrMagnitude > 0.0001f))
                {
                    transform.position = new Vector3(start.x, start.y, transform.position.z);
                    lastPos = start;
                }
#if !UNITY_SERVER
                if (animator != null)
                {
                    animator.SetBool(AnimGrounded, true);
                    animator.SetFloat(AnimVelocityX, 0f);
                }
#endif
                return;
            }

            float dist = Vector2.Distance(start, end);
            if (dist < 0.05f || speed <= 0.01f)
            {
#if !UNITY_SERVER
                if (animator != null)
                {
                    animator.SetBool(AnimGrounded, true);
                    animator.SetFloat(AnimVelocityX, 0f);
                }
#endif
                return;
            }

            // Deterministic PingPong position + exact derivative direction from ServerTime.
            float cycle = dist * 2f;
            float phase = (float)((time * speed) % cycle);
            if (phase < 0f) phase += cycle;

            bool movingForward = phase <= dist;
            float travelled = movingForward ? phase : (cycle - phase);
            float t = travelled / dist;
            Vector2 targetPos = Vector2.Lerp(start, end, t);

            transform.position = new Vector3(targetPos.x, targetPos.y, transform.position.z);
            lastPos = targetPos;

#if !UNITY_SERVER
            if (spriteRenderer != null)
            {
                float dirX = movingForward ? (end.x - start.x) : (start.x - end.x);
                if (Mathf.Abs(dirX) > 0.0001f)
                    spriteRenderer.flipX = dirX < 0f;
            }

            if (animator != null)
            {
                animator.SetBool(AnimGrounded, true);
                animator.SetFloat(AnimVelocityX, Mathf.Clamp01(speed / 1.6f));
            }
#endif
        }

        private double GetSyncedTime()
        {
            if (IsSpawned && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                return NetworkManager.Singleton.ServerTime.Time;
            return Time.time;
        }

#if !UNITY_SERVER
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
#endif
    }
}
