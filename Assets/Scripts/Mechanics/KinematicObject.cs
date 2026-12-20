using Unity.Netcode;
using UnityEngine;

namespace Platformer.Mechanics
{
    /// <summary>
    /// Implements kinematic 2D physics for in-game entities (such as enemies driven by
    /// <see cref="AnimationController"/>). Fixed for zero wall-snagging, clamped skin-width
    /// depenetration, airborne ground-normal resets, and explicit fixedDeltaTime stepping.
    /// </summary>
    public class KinematicObject : NetworkBehaviour
    {
        /// <summary>
        /// The minimum normal (dot product) considered suitable for the entity to stand on.
        /// </summary>
        public float minGroundNormalY = .65f;

        /// <summary>
        /// A custom gravity coefficient applied to this entity when falling.
        /// </summary>
        public float gravityModifier = 1f;

        /// <summary>
        /// The current velocity of the entity.
        /// </summary>
        public Vector2 velocity;

        /// <summary>
        /// Is the entity currently sitting on a walkable surface?
        /// </summary>
        public bool IsGrounded { get; protected set; }

        protected Vector2 targetVelocity;
        protected Vector2 groundNormal = Vector2.up;
        protected Rigidbody2D body;
        protected ContactFilter2D contactFilter;
        protected RaycastHit2D[] hitBuffer = new RaycastHit2D[16];

        protected const float minMoveDistance = 0.001f;
        protected const float shellRadius = 0.01f;

        /// <summary>
        /// Bounce the object's vertical velocity.
        /// </summary>
        public virtual void Bounce(float value)
        {
            velocity.y = value;
        }

        /// <summary>
        /// Bounce the object's velocity in a direction.
        /// </summary>
        public virtual void Bounce(Vector2 dir)
        {
            velocity.y = dir.y;
            velocity.x = dir.x;
        }

        /// <summary>
        /// Teleport immediately to a world position and clear velocity.
        /// </summary>
        public virtual void Teleport(Vector3 position)
        {
            if (body != null)
            {
                body.position = position;
                body.linearVelocity = Vector2.zero;
            }
            else
            {
                transform.position = position;
            }
            velocity = Vector2.zero;
            groundNormal = Vector2.up;
        }

        protected virtual void OnEnable()
        {
            body = GetComponent<Rigidbody2D>();
            if (body != null)
                body.bodyType = RigidbodyType2D.Kinematic;
        }

        protected virtual void OnDisable()
        {
            if (body != null)
                body.bodyType = RigidbodyType2D.Static;
        }

        protected virtual void Start()
        {
            contactFilter.useTriggers = false;
            contactFilter.SetLayerMask(Physics2D.GetLayerCollisionMask(gameObject.layer));
            contactFilter.useLayerMask = true;
        }

        protected virtual void Update()
        {
            targetVelocity = Vector2.zero;
            ComputeVelocity();
        }

        protected virtual void ComputeVelocity()
        {
        }

        protected virtual void FixedUpdate()
        {
            float fixedDt = Time.fixedDeltaTime;

            if (velocity.y < 0f)
                velocity += gravityModifier * Physics2D.gravity * fixedDt;
            else
                velocity += Physics2D.gravity * fixedDt;

            velocity.x = targetVelocity.x;

            bool wasGrounded = IsGrounded;
            IsGrounded = false;

            Vector2 deltaPosition = velocity * fixedDt;
            Vector2 moveAlongGround = wasGrounded && groundNormal.y > minGroundNormalY
                ? new Vector2(groundNormal.y, -groundNormal.x).normalized
                : Vector2.right;

            PerformMovement(moveAlongGround * deltaPosition.x, false);
            PerformMovement(Vector2.up * deltaPosition.y, true);

            if (!IsGrounded)
                groundNormal = Vector2.up;
        }

        void PerformMovement(Vector2 move, bool yMovement)
        {
            float distance = move.magnitude;

            if (distance > minMoveDistance)
            {
                Vector2 dir = move / distance;
                int count = body.Cast(dir, contactFilter, hitBuffer, distance + shellRadius);
                for (int i = 0; i < count; i++)
                {
                    Vector2 currentNormal = hitBuffer[i].normal;

                    if (currentNormal.y > minGroundNormalY)
                    {
                        IsGrounded = true;
                        if (yMovement)
                        {
                            groundNormal = currentNormal;
                            currentNormal.x = 0f;
                        }
                    }

                    if (IsGrounded)
                    {
                        float projection = Vector2.Dot(velocity, currentNormal);
                        if (projection < 0f)
                        {
                            velocity -= projection * currentNormal;
                        }
                    }
                    else
                    {
                        // Anti-snag fix: only cancel the velocity component moving INTO the surface normal.
                        // Vertical wall contacts must never kill upward jump velocity.
                        if (Mathf.Abs(currentNormal.x) > 0.5f && currentNormal.y > -minGroundNormalY)
                        {
                            if (velocity.x * currentNormal.x < 0f)
                                velocity.x = 0f;
                        }
                        else if (currentNormal.y < -minGroundNormalY && velocity.y > 0f)
                        {
                            velocity.y = 0f;
                        }
                    }

                    // Clamp >= 0 so small skin overlaps never push the entity backward.
                    float modifiedDistance = Mathf.Max(0f, hitBuffer[i].distance - shellRadius);
                    distance = modifiedDistance < distance ? modifiedDistance : distance;
                }

                if (distance > 0f)
                    body.position += dir * distance;
            }
        }
    }
}
