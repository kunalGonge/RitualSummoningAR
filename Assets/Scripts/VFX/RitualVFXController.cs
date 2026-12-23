using System;
using UnityEngine;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.VFX
{
    /// <summary>
    /// Coordinates URP floor ritual ring pulses during tier escalation (White -&gt; Blue -&gt; Purple -&gt; Gold),
    /// vertical light pillar reveals, GPU-instanced ember bursts, and procedural audio chimes.
    /// Uses <see cref="MaterialPropertyBlock"/> and reused ParticleSystems for zero runtime GC allocation.
    /// </summary>
    public sealed class RitualVFXController : MonoBehaviour
    {
        private static readonly int BaseColorShaderId = Shader.PropertyToID("_BaseColor");
        private static readonly int LegacyColorShaderId = Shader.PropertyToID("_Color");
        private static readonly int GlowColorShaderId = Shader.PropertyToID("_GlowColor");
        private static readonly int EmissionColorShaderId = Shader.PropertyToID("_EmissionColor");
        private static readonly int GlowIntensityShaderId = Shader.PropertyToID("_GlowIntensity");
        private static readonly int AlphaShaderId = Shader.PropertyToID("_Alpha");

        [Header("Event Channels")]
        [SerializeField] private RitualStateEventChannelSO stateChangedChannel = null;
        [SerializeField] private TierEscalationEventChannelSO tierEscalationChannel = null;
        [SerializeField] private SummonOutcomeEventChannelSO summonOutcomeChannel = null;

        [Header("Scene Visuals")]
        [SerializeField] private Renderer floorCircleRenderer = null;
        [SerializeField] private Renderer lightPillarRenderer = null;
        [SerializeField] private Transform lightPillarTransform = null;
        [SerializeField] private ParticleSystem emberBurstParticles = null;
        [SerializeField] private ParticleSystem ambientCircleParticles = null;

        [Header("Colors & Dynamics")]
        [SerializeField, ColorUsage(true, true)] private Color idleCircleColor = new Color(0.18f, 0.42f, 0.65f, 0.55f);
        [SerializeField, ColorUsage(true, true)] private Color drawingCircleColor = new Color(0.32f, 0.88f, 1.00f, 0.90f);
        [SerializeField, Range(1f, 16f)] private float colorSmoothingSpeed = 9f;
        [SerializeField, Min(1f)] private float lightPillarMaxHeight = 2.6f;

        [Header("Audio Feedback")]
        [SerializeField] private AudioSource sfxAudioSource = null;
        [SerializeField] private AudioSource ambientBedSource = null;
        [SerializeField] private bool synthesizeFallbackAudio = true;

        private MaterialPropertyBlock _circlePropertyBlock;
        private MaterialPropertyBlock _pillarPropertyBlock;
        private AudioClip _tierToneClip;
        private AudioClip _revealChordClip;
        private AudioClip _ambientBedClip;

        private Color _currentCircleColor;
        private Color _targetCircleColor;
        private float _circlePulseBoost;
        private float _targetPillarIntensity;
        private float _currentPillarIntensity;
        private Color _activePillarColor = Color.cyan;
        private Vector3 _pillarBaseScale = Vector3.one;

        private void Awake()
        {
            _circlePropertyBlock = new MaterialPropertyBlock();
            _pillarPropertyBlock = new MaterialPropertyBlock();
            _currentCircleColor = idleCircleColor;
            _targetCircleColor = idleCircleColor;

            if (lightPillarTransform != null)
            {
                _pillarBaseScale = lightPillarTransform.localScale;
                lightPillarTransform.gameObject.SetActive(false);
            }

            ConfigureParticleSystemInstancing(emberBurstParticles);
            ConfigureParticleSystemInstancing(ambientCircleParticles);

            if (synthesizeFallbackAudio)
            {
                CreateProceduralAudioPlaceholders();
            }
        }

        private void OnEnable()
        {
            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised += HandleStateChanged;
            }

            if (tierEscalationChannel != null)
            {
                tierEscalationChannel.OnEventRaised += HandleTierEscalated;
            }

            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised += HandleSummonOutcome;
            }

            if (ambientBedSource != null && _ambientBedClip != null && !ambientBedSource.isPlaying)
            {
                ambientBedSource.clip = _ambientBedClip;
                ambientBedSource.loop = true;
                ambientBedSource.Play();
            }
        }

        private void OnDisable()
        {
            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised -= HandleStateChanged;
            }

            if (tierEscalationChannel != null)
            {
                tierEscalationChannel.OnEventRaised -= HandleTierEscalated;
            }

            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised -= HandleSummonOutcome;
            }
        }

        private void OnDestroy()
        {
            if (_tierToneClip != null) Destroy(_tierToneClip);
            if (_revealChordClip != null) Destroy(_revealChordClip);
            if (_ambientBedClip != null) Destroy(_ambientBedClip);
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            float lerpFactor = 1f - Mathf.Exp(-colorSmoothingSpeed * dt);

            _currentCircleColor = Color.Lerp(_currentCircleColor, _targetCircleColor, lerpFactor);
            _circlePulseBoost = Mathf.Max(0f, _circlePulseBoost - (dt * 2.4f));
            ApplyCircleProperties();

            _currentPillarIntensity = Mathf.Lerp(_currentPillarIntensity, _targetPillarIntensity, lerpFactor);
            ApplyPillarProperties();
        }

        private void HandleStateChanged(RitualStateTransition transition)
        {
            switch (transition.currentState)
            {
                case RitualState.Idle:
                    _targetCircleColor = idleCircleColor;
                    _targetPillarIntensity = 0f;
                    SetParticlesPlaying(ambientCircleParticles, true);
                    break;

                case RitualState.Drawing:
                    _targetCircleColor = drawingCircleColor;
                    _circlePulseBoost = 0.6f;
                    _targetPillarIntensity = 0f;
                    SetParticlesPlaying(ambientCircleParticles, true);
                    break;

                case RitualState.Evaluating:
                    _circlePulseBoost = 1.1f;
                    break;

                case RitualState.Channeling:
                    _circlePulseBoost = 1.25f;
                    break;

                case RitualState.CardRevealed:
                    _targetPillarIntensity = 1f;
                    break;
            }
        }

        private void HandleTierEscalated(CascadeRollStep step)
        {
            _targetCircleColor = step.tierColor;
            _currentCircleColor = step.tierColor;
            _circlePulseBoost = 2.0f + (step.tierIndex * 0.45f);
            _activePillarColor = step.tierColor;

            if (sfxAudioSource != null && _tierToneClip != null)
            {
                sfxAudioSource.pitch = 1f + (step.tierIndex * 0.18f);
                sfxAudioSource.PlayOneShot(_tierToneClip, 0.42f);
            }
        }

        private void HandleSummonOutcome(SummonOutcomeData outcome)
        {
            _activePillarColor = outcome.auraColor;
            _targetCircleColor = outcome.auraColor;
            _circlePulseBoost = 2.6f;
            _targetPillarIntensity = 1.0f;

            if (emberBurstParticles != null)
            {
                ParticleSystem.MainModule main = emberBurstParticles.main;
                main.startColor = new ParticleSystem.MinMaxGradient(outcome.auraColor, Color.white);
                emberBurstParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                emberBurstParticles.Play(true);
            }

            if (sfxAudioSource != null && _revealChordClip != null)
            {
                sfxAudioSource.pitch = 1f;
                sfxAudioSource.PlayOneShot(_revealChordClip, 0.55f);
            }
        }

        private void ApplyCircleProperties()
        {
            if (floorCircleRenderer == null)
            {
                return;
            }

            float intensity = 1.15f + _circlePulseBoost;
            Color hdrColor = _currentCircleColor * intensity;

            _circlePropertyBlock.Clear();
            _circlePropertyBlock.SetColor(BaseColorShaderId, _currentCircleColor);
            _circlePropertyBlock.SetColor(LegacyColorShaderId, new Color(
                Mathf.Clamp01(_currentCircleColor.r * intensity),
                Mathf.Clamp01(_currentCircleColor.g * intensity),
                Mathf.Clamp01(_currentCircleColor.b * intensity),
                Mathf.Clamp01(0.75f + _circlePulseBoost * 0.2f)));
            _circlePropertyBlock.SetColor(GlowColorShaderId, hdrColor);
            _circlePropertyBlock.SetColor(EmissionColorShaderId, hdrColor);
            _circlePropertyBlock.SetFloat(GlowIntensityShaderId, intensity * 1.4f);
            _circlePropertyBlock.SetFloat(AlphaShaderId, Mathf.Clamp01(_currentCircleColor.a + (_circlePulseBoost * 0.25f)));
            floorCircleRenderer.SetPropertyBlock(_circlePropertyBlock);
        }

        private void ApplyPillarProperties()
        {
            if (lightPillarTransform == null || lightPillarRenderer == null)
            {
                return;
            }

            bool shouldBeActive = _currentPillarIntensity > 0.02f;
            if (lightPillarTransform.gameObject.activeSelf != shouldBeActive)
            {
                lightPillarTransform.gameObject.SetActive(shouldBeActive);
            }

            if (!shouldBeActive)
            {
                return;
            }

            lightPillarTransform.localScale = new Vector3(
                _pillarBaseScale.x * Mathf.Lerp(0.25f, 1.0f, _currentPillarIntensity),
                _pillarBaseScale.y * Mathf.Lerp(0.05f, lightPillarMaxHeight, _currentPillarIntensity),
                _pillarBaseScale.z * Mathf.Lerp(0.25f, 1.0f, _currentPillarIntensity));

            _pillarPropertyBlock.Clear();
            Color col = _activePillarColor;
            col.a = Mathf.Clamp01(_currentPillarIntensity * 0.28f);
            _pillarPropertyBlock.SetColor(BaseColorShaderId, col);
            _pillarPropertyBlock.SetColor(LegacyColorShaderId, col);
            _pillarPropertyBlock.SetColor(GlowColorShaderId, _activePillarColor * (1.55f * _currentPillarIntensity));
            _pillarPropertyBlock.SetColor(EmissionColorShaderId, _activePillarColor * (1.55f * _currentPillarIntensity));
            _pillarPropertyBlock.SetFloat(AlphaShaderId, col.a);
            lightPillarRenderer.SetPropertyBlock(_pillarPropertyBlock);
        }

        private static void ConfigureParticleSystemInstancing(ParticleSystem ps)
        {
            if (ps == null)
            {
                return;
            }

            var renderer = ps.GetComponent<ParticleSystemRenderer>();
            if (renderer != null && renderer.renderMode == ParticleSystemRenderMode.Mesh)
            {
                renderer.enableGPUInstancing = true;
            }
        }

        private static void SetParticlesPlaying(ParticleSystem ps, bool play)
        {
            if (ps == null)
            {
                return;
            }

            if (play && !ps.isPlaying)
            {
                ps.Play();
            }
            else if (!play && ps.isPlaying)
            {
                ps.Stop();
            }
        }

        private void CreateProceduralAudioPlaceholders()
        {
            _tierToneClip = BuildSineSweepClip("Procedural_TierPulse", 0.14f, 440f, 660f);
            _revealChordClip = BuildTriadClip("Procedural_RevealChord", 0.55f, 523.25f, 659.25f, 783.99f);
            _ambientBedClip = BuildAmbientDroneClip("Procedural_RitualBed", 4.0f, 110f);
        }

        private static AudioClip BuildSineSweepClip(string clipName, float duration, float startHz, float endHz)
        {
            const int sampleRate = 22050;
            int samples = Mathf.Max(256, Mathf.RoundToInt(sampleRate * duration));
            float[] data = new float[samples];
            float fadeSamples = sampleRate * 0.006f;
            double phase = 0.0;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float freq = Mathf.Lerp(startHz, endHz, t);
                phase += (2.0 * Math.PI * freq) / sampleRate;

                float env = 1f - t;
                if (i < fadeSamples) env *= i / fadeSamples;
                data[i] = Mathf.Sin((float)phase) * env * 0.4f;
            }

            var clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip BuildTriadClip(string clipName, float duration, float f1, float f2, float f3)
        {
            const int sampleRate = 22050;
            int samples = Mathf.Max(512, Mathf.RoundToInt(sampleRate * duration));
            float[] data = new float[samples];
            float fadeSamples = sampleRate * 0.01f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float sec = (float)i / sampleRate;
                float sum = Mathf.Sin(2f * Mathf.PI * f1 * sec);
                if (t > 0.14f) sum += Mathf.Sin(2f * Mathf.PI * f2 * sec);
                if (t > 0.28f) sum += Mathf.Sin(2f * Mathf.PI * f3 * sec);

                float env = Mathf.Pow(1f - t, 1.3f);
                if (i < fadeSamples) env *= i / fadeSamples;
                data[i] = (sum / 3f) * env * 0.45f;
            }

            var clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip BuildAmbientDroneClip(string clipName, float duration, float rootHz)
        {
            const int sampleRate = 22050;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            float cyclesPerLoop = Mathf.Round(rootHz * duration);
            float baseFreq = cyclesPerLoop / duration;

            for (int i = 0; i < samples; i++)
            {
                float sec = (float)i / sampleRate;
                float slowMod = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (1f / duration) * sec);
                float sig = Mathf.Sin(2f * Mathf.PI * baseFreq * sec) * 0.6f +
                            Mathf.Sin(2f * Mathf.PI * (baseFreq * 1.5f) * sec) * 0.3f * slowMod;
                data[i] = sig * 0.08f;
            }

            var clip = AudioClip.Create(clipName, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
