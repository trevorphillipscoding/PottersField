using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace PottersField.Gameplay
{
    /// <summary>
    /// First-person movement: walk, sprint, crouch. The owning player moves their own body (owner
    /// authority on its NetworkTransform); everyone else sees the result and the crouch state.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [DisallowMultipleComponent]
    [NoAutoStaticsCleanup] // Local is reset explicitly in ResetStatics.
    public sealed class PlayerController : NetworkBehaviour
    {
        public enum Gait : byte
        {
            Still,
            Walk,
            Sprint,
            Crouch,
        }

        /// <summary>This machine's player, or null before it spawns.</summary>
        public static PlayerController Local { get; private set; }

        [Header("Speed (m/s)")]
        [SerializeField] private float m_WalkSpeed = 3.2f;
        [SerializeField] private float m_SprintSpeed = 5.5f;
        [SerializeField] private float m_CrouchSpeed = 1.6f;
        [Tooltip("How quickly speed changes; higher feels snappier.")]
        [SerializeField] private float m_Responsiveness = 12f;
        [SerializeField] private float m_Gravity = -20f;

        [Header("Look")]
        [Tooltip("Degrees per pixel of mouse movement.")]
        [SerializeField] private float m_MouseSensitivity = 0.08f;
        [Tooltip("Degrees per second at full stick.")]
        [SerializeField] private float m_StickSensitivity = 150f;
        [SerializeField] private float m_MaxPitch = 85f;

        [Header("Body")]
        [SerializeField] private float m_StandHeight = 1.8f;
        [SerializeField] private float m_CrouchHeight = 1.1f;
        [SerializeField] private float m_EyeBelowTop = 0.12f;
        [Tooltip("Metres of height change per second when crouching or standing.")]
        [SerializeField] private float m_CrouchSpeedChange = 4f;
        [SerializeField] private Transform m_CameraRoot;
        [Tooltip("The visible body; scaled with the crouch height.")]
        [SerializeField] private Transform m_Body;
        [Tooltip("Hidden from the owner's camera (it still casts shadows).")]
        [SerializeField] private Renderer[] m_HideFromOwner;

        private readonly NetworkVariable<bool> m_Crouching = new(false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
        private readonly NetworkVariable<Gait> m_Gait = new(Gait.Still, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        /// <summary>How this player is moving, as everyone sees it. The noise meter listens to this.</summary>
        public Gait CurrentGait => m_Gait.Value;

        /// <summary>Whether this player is crouching, as synced (the Groundskeeper sees crouching players less far).</summary>
        public bool IsCrouching => m_Crouching.Value;

        /// <summary>The eyes: the camera sits here for the owner, and it pitches with the view.</summary>
        public Transform CameraRoot => m_CameraRoot;

        /// <summary>Off while a menu is open: the player stops and the cursor is freed.</summary>
        public bool InputEnabled { get; set; } = true;

        /// <summary>
        /// Owner only: a seat this player rides on (the coachman's hearse). While set, the player sits there and can
        /// only look around; clear it to walk again.
        /// </summary>
        public Transform Seat { get; set; }

        /// <summary>Scales every gait's speed; the carried load sets it (<see cref="PlayerLoot"/>).</summary>
        public float LoadSpeed { get; set; } = 1f;

        private CharacterController m_Controller;
        private InputAction m_Move;
        private InputAction m_Look;
        private InputAction m_Sprint;
        private InputAction m_Crouch;
        private Transform m_Camera;
        private Vector3 m_PlanarVelocity;
        private float m_VerticalVelocity;
        private float m_Pitch;
        private bool m_SeatedOff;
        private float m_Height;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Local = null;
        }

        private void Awake()
        {
            m_Controller = GetComponent<CharacterController>();
            m_Height = m_StandHeight;
            ApplyHeight(m_Height);
        }

        public override void OnNetworkSpawn()
        {
            if (!IsOwner)
            {
                return;
            }

            Local = this;

            // NGO places the object after it's created; a CharacterController keeps its old position until
            // it's re-enabled, and its first Move would snap the player back to where it was instantiated.
            m_Controller.enabled = false;
            m_Controller.enabled = true;

            m_Move = InputSystem.actions.FindAction("Player/Move", true);
            m_Look = InputSystem.actions.FindAction("Player/Look", true);
            m_Sprint = InputSystem.actions.FindAction("Player/Sprint", true);
            m_Crouch = InputSystem.actions.FindAction("Player/Crouch", true);

            var camera = Camera.main;
            if (camera != null)
            {
                m_Camera = camera.transform;
                m_Camera.SetParent(m_CameraRoot, false);
                m_Camera.localPosition = Vector3.zero;
                m_Camera.localRotation = Quaternion.identity;
            }

            foreach (var hidden in m_HideFromOwner)
            {
                hidden.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
        }

        public override void OnNetworkDespawn()
        {
            if (Local != this)
            {
                return;
            }

            Local = null;
            if (m_Camera != null)
            {
                // Leave the camera in the scene, where it was, rather than destroying it with the player.
                m_Camera.SetParent(null, true);
                m_Camera = null;
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void Update()
        {
            if (IsOwner)
            {
                UpdateOwner();
            }

            var target = m_Crouching.Value ? m_CrouchHeight : m_StandHeight;
            if (!Mathf.Approximately(m_Height, target))
            {
                m_Height = Mathf.MoveTowards(m_Height, target, m_CrouchSpeedChange * Time.deltaTime);
                ApplyHeight(m_Height);
            }
        }

        private void UpdateOwner()
        {
            var active = InputEnabled && Application.isFocused;
            Cursor.lockState = active ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !active;

            if (Seat != null)
            {
                Ride(active);
                return;
            }
            if (m_SeatedOff)
            {
                m_SeatedOff = false;
                m_Controller.enabled = true;
            }

            var move = active ? Vector2.ClampMagnitude(m_Move.ReadValue<Vector2>(), 1f) : Vector2.zero;
            var wantsCrouch = active && m_Crouch.IsPressed();
            var crouching = wantsCrouch || (m_Crouching.Value && !HasHeadroom());
            var sprinting = active && !crouching && move.y > 0.1f && m_Sprint.IsPressed();

            if (active)
            {
                Look();
            }

            var speed = (crouching ? m_CrouchSpeed : sprinting ? m_SprintSpeed : m_WalkSpeed) * LoadSpeed;
            var wish = (transform.right * move.x + transform.forward * move.y) * speed;
            m_PlanarVelocity = Vector3.Lerp(m_PlanarVelocity, wish, 1f - Mathf.Exp(-m_Responsiveness * Time.deltaTime));

            if (m_Controller.isGrounded && m_VerticalVelocity < 0f)
            {
                m_VerticalVelocity = -2f; // Keeps the controller pressed onto slopes and steps.
            }
            m_VerticalVelocity += m_Gravity * Time.deltaTime;
            m_Controller.Move((m_PlanarVelocity + Vector3.up * m_VerticalVelocity) * Time.deltaTime);

            if (m_Crouching.Value != crouching)
            {
                m_Crouching.Value = crouching;
            }

            var gait = move.sqrMagnitude < 0.01f ? Gait.Still : crouching ? Gait.Crouch : sprinting ? Gait.Sprint : Gait.Walk;
            if (m_Gait.Value != gait)
            {
                m_Gait.Value = gait;
            }
        }

        // Sitting: no walking, no collisions (the hearse carries us), just looking around.
        private void Ride(bool active)
        {
            if (m_Controller.enabled)
            {
                m_Controller.enabled = false;
                m_SeatedOff = true;
            }
            if (active)
            {
                Look();
            }
            m_PlanarVelocity = Vector3.zero;
            m_VerticalVelocity = 0f;
            transform.position = Seat.position;
            if (m_Crouching.Value)
            {
                m_Crouching.Value = false;
            }
            if (m_Gait.Value != Gait.Still)
            {
                m_Gait.Value = Gait.Still;
            }
        }

        private void LateUpdate()
        {
            // Follow the seat after it moved this frame, so the view doesn't lag behind the hearse.
            if (IsOwner && Seat != null)
            {
                transform.position = Seat.position;
            }
        }

        private void Look()
        {
            var delta = m_Look.ReadValue<Vector2>();
            var degrees = m_Look.activeControl?.device is Mouse
                ? delta * m_MouseSensitivity
                : delta * (m_StickSensitivity * Time.deltaTime);

            transform.Rotate(0f, degrees.x, 0f, Space.Self);
            m_Pitch = Mathf.Clamp(m_Pitch - degrees.y, -m_MaxPitch, m_MaxPitch);
            m_CameraRoot.localRotation = Quaternion.Euler(m_Pitch, 0f, 0f);
        }

        // True when there's room to stand up from a crouch.
        private bool HasHeadroom()
        {
            var radius = m_Controller.radius * 0.9f;
            var start = transform.position + Vector3.up * (m_Height - radius);
            var distance = m_StandHeight - m_Height;
            return !Physics.SphereCast(start, radius, Vector3.up, out _, distance, ~0, QueryTriggerInteraction.Ignore);
        }

        // The pivot is at the feet, so the capsule, the eyes and the body all grow upwards from it.
        private void ApplyHeight(float height)
        {
            m_Controller.height = height;
            m_Controller.center = new Vector3(0f, height * 0.5f, 0f);
            if (m_CameraRoot != null)
            {
                m_CameraRoot.localPosition = new Vector3(0f, height - m_EyeBelowTop, 0f);
            }
            if (m_Body != null)
            {
                var scale = m_Body.localScale;
                m_Body.localScale = new Vector3(scale.x, height * 0.5f, scale.z);
                m_Body.localPosition = new Vector3(0f, height * 0.5f, 0f);
            }
        }
    }
}
