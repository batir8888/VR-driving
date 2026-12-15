using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace DrivingSimulator.Vehicles
{
    [DefaultExecutionOrder(150)]
    [DisallowMultipleComponent]
    public sealed class DusterMirrors : MonoBehaviour
    {
        [Serializable]
        public struct Mirror
        {
            public Renderer surface;
            public Vector3 viewDirection;
            public Vector2Int resolution;
            public float verticalFieldOfView;
        }

        [SerializeField] Mirror[] mirrors;
        static readonly int View = Shader.PropertyToID("_RearView");
        static readonly int Live = Shader.PropertyToID("_Live");
        readonly UniversalRenderPipeline.SingleCameraRequest capture = new UniversalRenderPipeline.SingleCameraRequest();
        Camera rearCamera;
        RenderTexture[] targets;
        MaterialPropertyBlock properties;
        float nextCapture;
        int nextMirror;

        void OnEnable()
        {
            properties = new MaterialPropertyBlock();
            var cameraObject = new GameObject("Mirror capture");
            cameraObject.transform.SetParent(transform, false);
            rearCamera = cameraObject.AddComponent<Camera>();
            rearCamera.enabled = false;
            rearCamera.nearClipPlane = .045f;
            rearCamera.farClipPlane = 160f;
            rearCamera.allowMSAA = false;
            rearCamera.allowHDR = false;
            var cameraData = rearCamera.GetUniversalAdditionalCameraData();
            cameraData.allowXRRendering = false;
            cameraData.renderShadows = false;
            targets = new RenderTexture[mirrors.Length];
            for (int i = 0; i < mirrors.Length; i++)
            {
                var size = mirrors[i].resolution;
                targets[i] = new RenderTexture(size.x, size.y, 16, RenderTextureFormat.ARGB32)
                {
                    name = mirrors[i].surface.name + " view", filterMode = FilterMode.Bilinear
                };
                targets[i].Create();
            }
            nextMirror = 0;
            nextCapture = 0f;
        }

        void LateUpdate()
        {
            if (Time.unscaledTime < nextCapture || mirrors.Length == 0) return;
            int index = nextMirror;
            nextMirror = (index + 1) % mirrors.Length;
            nextCapture = Time.unscaledTime + 1f / (15f * mirrors.Length);
            Mirror mirror = mirrors[index];
            Vector3 direction = transform.TransformDirection(mirror.viewDirection).normalized;
            rearCamera.transform.SetPositionAndRotation(mirror.surface.bounds.center + direction * .055f,
                Quaternion.LookRotation(direction, transform.up));
            rearCamera.fieldOfView = mirror.verticalFieldOfView;
            rearCamera.aspect = (float)targets[index].width / targets[index].height;
            capture.destination = targets[index];
            // Don't sample a texture while it is also the camera's render target.
            mirror.surface.forceRenderingOff = true;
            try { RenderPipeline.SubmitRenderRequest(rearCamera, capture); }
            finally { mirror.surface.forceRenderingOff = false; capture.destination = null; }

            mirror.surface.GetPropertyBlock(properties);
            properties.SetTexture(View, targets[index]);
            properties.SetFloat(Live, 1f);
            mirror.surface.SetPropertyBlock(properties);
        }

        void OnDisable()
        {
            if (targets == null) return;
            foreach (var mirror in mirrors)
            {
                if (!mirror.surface) continue;
                mirror.surface.GetPropertyBlock(properties);
                properties.SetFloat(Live, 0f);
                properties.SetTexture(View, Texture2D.grayTexture);
                mirror.surface.SetPropertyBlock(properties);
            }
            foreach (var rt in targets) { rt.Release(); Destroy(rt); }
            targets = null;
            if (rearCamera) Destroy(rearCamera.gameObject);
        }
    }
}
