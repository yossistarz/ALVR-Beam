using System;
using System.Runtime.InteropServices;
using Unity.XR.XREAL;
using UnityEngine;
using UnityEngine.XR;

namespace Avtl
{
    public sealed partial class BeamClient
    {
        const float DefaultPlane = 1.4f;
        XRDisplaySubsystem xrDisplay;
        float planeDistance = DefaultPlane;
        bool planeActive;
        IntPtr gpuMarker;
        bool measureDraw;
        readonly uint[] gpuTimes = new uint[4];
        readonly UnityEngine.FrameTiming[] timings = new UnityEngine.FrameTiming[1];
        float nextGpuReport;

        [DllImport("avtl")] static extern IntPtr avtl_gpu_marker();
        [DllImport("avtl")] static extern void avtl_gpu_metrics([Out] uint[] values);
        [DllImport("alvr_client_core")] static extern void avtl_gpu_report(uint upload, uint clear,
            uint project, uint draw, uint app);

        void UpdateDisplay(WarpMode warp)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (xrDisplay == null || !xrDisplay.running)
            {
                xrDisplay = XREALUtility.GetLoadedSubsystem<XRDisplaySubsystem>();
                if (xrDisplay == null || !xrDisplay.running) return;
                Debug.Log($"[AVTL] XR reprojection request: {xrDisplay.reprojectionMode}");
            }
            if (warp == WarpMode.XrealPlane)
            {
                // XREAL's FocusPlane sample passes camera-local coordinates every frame.
                float target = alvr.FocusMetres > 0 ? alvr.FocusMetres : DefaultPlane;
                planeDistance = Mathf.Lerp(planeDistance,target,1-Mathf.Exp(-12*Time.unscaledDeltaTime));
                xrDisplay.SetFocusPlane(Vector3.forward*planeDistance,Vector3.back,Vector3.zero);
                if (!planeActive) Debug.Log("[AVTL] XREAL focus plane requested");
                planeActive = true;
            }
            else ResetPlane();

            if (gpuMarker == IntPtr.Zero) gpuMarker = avtl_gpu_marker();
            measureDraw = Time.frameCount % 30 == 0;
            if (measureDraw && FrameTimingManager.IsFeatureEnabled()) FrameTimingManager.CaptureFrameTimings();
            if (Time.unscaledTime < nextGpuReport) return;
            nextGpuReport = Time.unscaledTime + 1;
            avtl_gpu_metrics(gpuTimes);
            uint app = xrDisplay.TryGetAppGPUTimeLastFrame(out float seconds) && seconds > 0 && seconds <= 1
                ? (uint)Mathf.RoundToInt(seconds*1e6f) : 0;
            if (app == 0 && FrameTimingManager.IsFeatureEnabled() &&
                FrameTimingManager.GetLatestTimings(1,timings) > 0 &&
                timings[0].gpuFrameTime > 0 && timings[0].gpuFrameTime <= 1000)
                app = (uint)Math.Round(timings[0].gpuFrameTime*1000);
            avtl_gpu_report(gpuTimes[0],gpuTimes[1],gpuTimes[2],gpuTimes[3],app);
#endif
        }

        void ResetPlane()
        {
            if (!planeActive) return;
            planeActive = false;
            planeDistance = DefaultPlane;
            if (xrDisplay != null && xrDisplay.running)
                xrDisplay.SetFocusPlane(Vector3.forward*DefaultPlane,Vector3.back,Vector3.zero);
        }

        void OnPreRender()
        {
            if (measureDraw && live) GL.IssuePluginEvent(gpuMarker,6);
        }

        void OnPostRender()
        {
            if (measureDraw && live) GL.IssuePluginEvent(gpuMarker,7);
            measureDraw = false;
        }
    }
}
