using UnityEngine;
using UnityEngine.Rendering;

namespace PottersField.Gameplay
{
    /// <summary>
    /// Local presentation of <see cref="DayNightCycle.NightBlend"/>: the sun, ambient, reflections, sky and fog
    /// all follow that one value. Day is whatever the scene is set up with (read at start); night is set here.
    /// Everything is realtime, so nothing baked goes stale. Updates only when the blend moves.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DayNightLighting : MonoBehaviour
    {
        [SerializeField] private DayNightCycle m_Cycle;
        [Tooltip("The sun by day, the moon by night.")]
        [SerializeField] private Light m_Sun;

        [Header("Night")]
        [SerializeField, Min(0f)] private float m_MoonIntensity = 0.3f;
        [SerializeField] private Color m_MoonColor = new(0.62f, 0.72f, 1f);
        [SerializeField, Range(1500f, 20000f)] private float m_MoonTemperature = 11000f;
        [SerializeField] private Vector3 m_MoonRotation = new(38f, 300f, 0f);
        [SerializeField, Range(0f, 8f)] private float m_NightAmbientIntensity = 0.12f;
        [SerializeField, Range(0f, 1f)] private float m_NightReflectionIntensity = 0.15f;
        [SerializeField, Min(0f)] private float m_NightSkyExposure = 0.04f;
        [SerializeField] private Color m_NightSkyTint = new(0.2f, 0.25f, 0.4f);
        [SerializeField] private Color m_NightFogColor = new(0.025f, 0.03f, 0.045f);
        [Tooltip("Exponential-squared fog density at night: thick enough that the field fades out past ~25 m.")]
        [SerializeField, Range(0f, 0.2f)] private float m_NightFogDensity = 0.055f;

        [Tooltip("The blend has to move at least this much before the lighting is updated again.")]
        [SerializeField, Range(0.001f, 0.1f)] private float m_UpdateStep = 0.01f;

        private struct State
        {
            public float SunIntensity;
            public Color SunColor;
            public float SunTemperature;
            public Quaternion SunRotation;
            public float AmbientIntensity;
            public float ReflectionIntensity;
            public float SkyExposure;
            public Color SkyTint;
            public bool Fog;
            public FogMode FogMode;
            public Color FogColor;
            public float FogDensity;
        }

        private State m_Day;
        private Material m_SceneSky;
        private Material m_Sky;
        private float m_Applied = -1f;

        private static readonly int s_Exposure = Shader.PropertyToID("_Exposure");
        private static readonly int s_SkyTint = Shader.PropertyToID("_SkyTint");

        private void Start()
        {
            m_Day = new State
            {
                SunIntensity = m_Sun != null ? m_Sun.intensity : 1f,
                SunColor = m_Sun != null ? m_Sun.color : Color.white,
                SunTemperature = m_Sun != null ? m_Sun.colorTemperature : 6500f,
                SunRotation = m_Sun != null ? m_Sun.transform.rotation : Quaternion.identity,
                AmbientIntensity = RenderSettings.ambientIntensity,
                ReflectionIntensity = RenderSettings.reflectionIntensity,
                Fog = RenderSettings.fog,
                FogMode = RenderSettings.fogMode,
                FogColor = RenderSettings.fogColor,
                FogDensity = RenderSettings.fog ? RenderSettings.fogDensity : 0f,
            };

            // A copy, so darkening the sky never touches the shared skybox material.
            m_SceneSky = RenderSettings.skybox;
            if (m_SceneSky != null)
            {
                m_Sky = new Material(m_SceneSky) { name = m_SceneSky.name + " (day/night)" };
                RenderSettings.skybox = m_Sky;
                m_Day.SkyExposure = m_Sky.HasProperty(s_Exposure) ? m_Sky.GetFloat(s_Exposure) : 1f;
                m_Day.SkyTint = m_Sky.HasProperty(s_SkyTint) ? m_Sky.GetColor(s_SkyTint) : Color.white;
            }
            Apply(0f);
        }

        private void Update()
        {
            var blend = m_Cycle != null ? m_Cycle.NightBlend : 0f;
            var settled = blend <= 0f || blend >= 1f;
            if (Mathf.Abs(blend - m_Applied) >= m_UpdateStep || (settled && blend != m_Applied))
            {
                Apply(blend);
            }
        }

        private void Apply(float night)
        {
            m_Applied = night;
            var t = Mathf.SmoothStep(0f, 1f, night);

            if (m_Sun != null)
            {
                m_Sun.intensity = Mathf.Lerp(m_Day.SunIntensity, m_MoonIntensity, t);
                m_Sun.color = Color.Lerp(m_Day.SunColor, m_MoonColor, t);
                m_Sun.colorTemperature = Mathf.Lerp(m_Day.SunTemperature, m_MoonTemperature, t);
                m_Sun.transform.rotation = Quaternion.Slerp(m_Day.SunRotation, Quaternion.Euler(m_MoonRotation), t);
            }

            RenderSettings.ambientIntensity = Mathf.Lerp(m_Day.AmbientIntensity, m_NightAmbientIntensity, t);
            RenderSettings.reflectionIntensity = Mathf.Lerp(m_Day.ReflectionIntensity, m_NightReflectionIntensity, t);

            if (m_Sky != null)
            {
                if (m_Sky.HasProperty(s_Exposure))
                {
                    m_Sky.SetFloat(s_Exposure, Mathf.Lerp(m_Day.SkyExposure, m_NightSkyExposure, t));
                }
                if (m_Sky.HasProperty(s_SkyTint))
                {
                    m_Sky.SetColor(s_SkyTint, Color.Lerp(m_Day.SkyTint, m_NightSkyTint, t));
                }
            }

            // Fog fades in from nothing, so a fog-free day stays exactly as the scene has it.
            RenderSettings.fog = m_Day.Fog || t > 0f;
            RenderSettings.fogMode = t > 0f ? FogMode.ExponentialSquared : m_Day.FogMode;
            RenderSettings.fogColor = Color.Lerp(m_Day.FogColor, m_NightFogColor, t);
            RenderSettings.fogDensity = Mathf.Lerp(m_Day.FogDensity, m_NightFogDensity, t);
        }

        private void OnDestroy()
        {
            if (m_Sky == null)
            {
                return;
            }
            Apply(0f);
            RenderSettings.fog = m_Day.Fog;
            RenderSettings.fogMode = m_Day.FogMode;
            RenderSettings.skybox = m_SceneSky;
            Destroy(m_Sky);
        }
    }
}
