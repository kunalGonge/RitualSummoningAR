using UnityEngine;
using UnityEngine.Rendering.Universal;
#if ENABLE_PICO_XR_SDK
using ByteDance.PICO.XR;
#endif

namespace RitualSummoning.VR
{
    /// <summary>
    /// Enforces PICO OS 6 URP Video See-Through (AR Passthrough) camera and SDK invariants on startup and resume:
    /// transparent RGBA(0,0,0,0) background clear, HDR/post-processing off so framebuffer alpha stays intact,
    /// and PXR_Manager.EnableVideoSeeThrough enabled.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class RitualPassthroughController : MonoBehaviour
    {
        [SerializeField] private Camera targetCamera = null;

        private void Awake()
        {
            ConfigureCameraForPassthrough();
            EnablePassthrough();
        }

        private void Start()
        {
            ConfigureCameraForPassthrough();
            EnablePassthrough();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (!pauseStatus)
            {
                ConfigureCameraForPassthrough();
                EnablePassthrough();
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus)
            {
                ConfigureCameraForPassthrough();
                EnablePassthrough();
            }
        }

        private void ConfigureCameraForPassthrough()
        {
            if (targetCamera == null)
            {
                targetCamera = Camera.main;
            }

            if (targetCamera == null)
            {
                return;
            }

            targetCamera.allowHDR = false;
            targetCamera.clearFlags = CameraClearFlags.SolidColor;
            targetCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);

            var urpData = targetCamera.GetComponent<UniversalAdditionalCameraData>();
            if (urpData != null)
            {
                urpData.renderPostProcessing = false;
            }

            RenderSettings.skybox = null;
            RenderSettings.fog = false;
        }

        private static void EnablePassthrough()
        {
#if ENABLE_PICO_XR_SDK
            PXR_Manager.EnableVideoSeeThrough = true;
#endif
        }
    }
}
