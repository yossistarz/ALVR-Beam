using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.XR.XREAL;
using UnityEngine;

namespace Avtl
{
    public sealed partial class BeamClient
    {
        readonly GlassesLevel brightness = GlassesDisplay.Brightness();
        readonly GlassesLevel dimming = GlassesDisplay.Dimming();
        bool quickOpen, quickDirty;
        int neckStrength;
        XREALWearingStatus wearing;
        float nextWearCheck;

#if UNITY_ANDROID && !UNITY_EDITOR
        [DllImport("XREALXRPlugin")] static extern bool GetProximityWearingState(ref XREALWearingStatus state);
#endif

        void WearingChanged(XREALWearingStatus state)
        {
            if (wearing != state) prediction.Reset();
            wearing = state;
            if (state == XREALWearingStatus.TAKE_OFF) alvr?.SetMicrophone(0);
            if (live) phone.SetWearing((int)state);
        }

        void GlassesKey(XREALClickType click, XREALKeyType key)
        {
            if (menuOpen && !GlassesOnly && click == XREALClickType.CLICK)
            {
                if (key == XREALKeyType.MULTI_KEY) ChooseHighlightedMode();
                else if (key == XREALKeyType.INCREASE_KEY || key == XREALKeyType.DECREASE_KEY)
                    CycleMenu();
                return;
            }
            if (!live || GlassesOnly) return;
            Debug.Log($"[AVTL] Glasses button: {key} {click}");
            switch (key)
            {
                case XREALKeyType.MULTI_KEY:
                    if (click == XREALClickType.LONG_PRESS) Recenter();
                    else if (click == XREALClickType.CLICK && !switching)
                    {
                        if (!quickOpen && dimming.Requested >= 0 && Time.unscaledTime >= readLevelsAt)
                            dimming.Refresh();
                        if (dimming.Cycle()) readLevelsAt = Time.unscaledTime + .35f;
                        quickDirty = true;
                    }
                    break;
                case XREALKeyType.INCREASE_KEY:
                case XREALKeyType.DECREASE_KEY:
                    if (click == XREALClickType.CLICK)
                        phone.AdjustVolume(key == XREALKeyType.INCREASE_KEY ? 1 : -1);
                    break;
            }
        }

        void ReportWear()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (Time.unscaledTime < nextWearCheck) return;
            nextWearCheck = Time.unscaledTime + 1;
            if (wearing == XREALWearingStatus.UNKNOWN &&
                XREALPlugin.IsHMDFeatureSupported(XREALSupportedFeature.XREAL_FEATURE_WEARING_STATUS_OF_GLASSES))
            {
                var initial = XREALWearingStatus.UNKNOWN;
                if (GetProximityWearingState(ref initial) && (initial == XREALWearingStatus.PUT_ON ||
                    initial == XREALWearingStatus.TAKE_OFF)) wearing = initial;
                else nextWearCheck = float.PositiveInfinity;
            }
            phone.SetWearing((int)wearing);
#endif
        }
        float readLevelsAt = float.PositiveInfinity;
        float nextTrackingCheck, nextLeadUpdate;
        string quickMessage = "", trackingHint = "";
        string TrackingKey => "trackingDof." + (int)XREALPlugin.GetDeviceType();

        static bool SupportsPosition() => XREALPlugin.IsHMDFeatureSupported(
            XREALSupportedFeature.XREAL_FEATURE_PERCEPTION_HEAD_TRACKING_POSITION);

#if UNITY_ANDROID && !UNITY_EDITOR
        [DllImport("XREALXRPlugin")] static extern NotTrackingReason GetTrackingReason();
#endif

        string TrackingHint()
        {
            if (switching) return "Switching tracking…";
            if (XREALPlugin.GetTrackingType() != TrackingType.MODE_6DOF)
                return SupportsPosition() ? "3DoF tracks rotation. 6DoF also tracks position." :
                    "6DoF is unavailable with this glasses setup.";
#if UNITY_ANDROID && !UNITY_EDITOR
            switch (GetTrackingReason())
            {
                case NotTrackingReason.Initializing: return "Initializing position tracking…";
                case NotTrackingReason.Relocalizing: return "Relocalizing. Look slowly around familiar objects.";
                case NotTrackingReason.Scanning: return "Scanning. Slowly look around the room.";
                case NotTrackingReason.InsufficientLight: return "Tracking needs more light.";
                case NotTrackingReason.InsufficientFeatures: return "Look toward objects with more detail.";
                case NotTrackingReason.ExcessiveMotion: return "Slow down to help tracking recover.";
                case NotTrackingReason.CameraUnavailable: return "Tracking camera unavailable.";
            }
#endif
#if AVTL_DEPTH_HD
            if (mode == Tracking.Position && phone.Warp == WarpMode.Focus)
                return alvr?.HasDepth == true ? $"2 m warp; depth feed: {alvr.Depth.width/2} x {alvr.Depth.height} per eye." :
                    "2 m warp; no depth map received.";
#endif
            if (mode == Tracking.Position && phone.Warp == WarpMode.XrealPlane)
                return planeActive ? $"XREAL plane requested: {planeDistance:F2} m" +
                    (alvr.FocusMetres > 0 ? "." : " (default).") : "Waiting for XREAL display.";
            if (mode == Tracking.Position && phone.Warp == WarpMode.Depth)
                return alvr?.HasDepth == true ? $"Depth: {alvr.Depth.width/2} x {alvr.Depth.height} per eye." :
                    "No depth map. Using 2 m stabilization.";
            return mode == Tracking.Position ? "Position and rotation tracked." :
                "6DoF selected. Waiting for position tracking…";
        }

        void CameraChanged(XREALRGBCameraPlugState state)
        {
            configured = false;
            retryMode = 0;
            quickDirty = true;
        }

        void OnLevelChanged(uint level)
        {
            if (quickOpen && float.IsPositiveInfinity(readLevelsAt)) readLevelsAt = Time.unscaledTime + .15f;
        }

        async Task SetTracking(bool positionTracking, bool manual)
        {
            if (switching) return;
            prediction.Reset();
            if (positionTracking && !SupportsPosition())
            {
                quickMessage = "6DoF is unavailable with the connected glasses.";
                quickDirty = true;
                return;
            }
            var target = positionTracking ? TrackingType.MODE_6DOF : TrackingType.MODE_3DOF;
            string key = TrackingKey;
            switching = true;
            quickDirty = true;
            quickMessage = "";
            try
            {
                bool ok = XREALPlugin.GetTrackingType() == target || await XREALPlugin.SwitchTrackingTypeAsync(target);
                if (!this) return;
                ok = ok && XREALPlugin.GetTrackingType() == target && key == TrackingKey;
                if (ok && manual)
                {
                    PlayerPrefs.SetInt(key,positionTracking ? 6 : 3);
                    PlayerPrefs.Save();
                }
                if (!ok)
                {
                    quickMessage = "XREAL could not switch tracking. Current mode retained.";
                    Debug.LogWarning($"[AVTL] Unable to enter {target}.");
                }
                configured = ok || manual;
            }
            catch (Exception e) when (e is InvalidOperationException || e is EntryPointNotFoundException)
            {
                quickMessage = "Tracking switch failed. Check the glasses.";
                Debug.LogException(e);
                configured = manual;
            }
            finally
            {
                switching = false;
                quickDirty = true;
                if (this) retryMode = Time.unscaledTime + 10;
            }
        }

        void GlassesAction(string action)
        {
            if (action == "quickBackground")
            {
                if (!live || !phone.CanBackground || GlassesOnly) return;
                alvr.SetMicrophone(0);
                input.Release();
                try { XREALMultiResumeMediator.Singleton?.MoveToBackOnNR(); }
                catch (AndroidJavaException) { Debug.LogWarning("[AVTL] Background display request unavailable."); }
                return;
            }
            if (action == "quickClose") { quickOpen = false; return; }
            if (action == "quickOpen")
            {
                quickOpen = quickDirty = true;
                quickMessage = "";
                readLevelsAt = Time.unscaledTime;
                return;
            }
            if (!quickOpen || switching || brightness.Requested >= 0 || dimming.Requested >= 0) return;
            if (action == "quickPacing0" || action == "quickPacing1")
            {
                phone.SetPacing(action == "quickPacing1");
                quickDirty = true;
                return;
            }
            if (action == "quickLead0" || action == "quickLead15" || action == "quickLead30" || action == "quickLead45")
            {
                prediction.SetLimit(int.Parse(action.Substring("quickLead".Length)));
                PlayerPrefs.SetInt("headLeadMs",prediction.LimitMs);
                PlayerPrefs.Save();
                quickDirty = true;
                return;
            }
            const string predictionKey = "quickPrediction";
            if (action.Length == predictionKey.Length + 1 && action.StartsWith(predictionKey,StringComparison.Ordinal) &&
                action[predictionKey.Length] >= '0' && action[predictionKey.Length] <= '4')
            {
                int selection = action[predictionKey.Length] - '0';
                prediction.Select((HeadPredictionMode)selection);
                PlayerPrefs.SetInt("headPrediction",selection);
                PlayerPrefs.Save();
                quickDirty = true;
                return;
            }
            if (action.Length == 10 && action.StartsWith("quickNeck",StringComparison.Ordinal) &&
                action[9] >= '0' && action[9] <= '4' && XREALPlugin.GetTrackingType() == TrackingType.MODE_3DOF)
            {
                neckStrength = action[9]-'0';
                PlayerPrefs.SetInt("neckStrength",neckStrength);
                PlayerPrefs.Save();
                quickDirty = true;
                return;
            }
            if (action == "quick3" || action == "quick6")
            {
                _ = SetTracking(action == "quick6",true);
                return;
            }
            bool light = action.StartsWith("quickLight:",StringComparison.Ordinal);
            if (!light && !action.StartsWith("quickTint:",StringComparison.Ordinal)) return;
            var control = light ? brightness : dimming;
            quickDirty = true;
            quickMessage = "";
            if (!int.TryParse(action.Substring(action.IndexOf(':')+1),out int value) || !control.Request(value))
            {
                quickMessage = light ? "Glasses rejected the brightness change." : "Glasses rejected the dimming change.";
                Debug.LogWarning("[AVTL] " + quickMessage);
            }
            // Allow firmware time to apply the level before confirming it to the phone.
            readLevelsAt = Time.unscaledTime + .35f;
        }

        void UpdateGlasses()
        {
            if (!switching && Time.unscaledTime >= readLevelsAt)
            {
                readLevelsAt = float.PositiveInfinity;
                bool settingLight = brightness.Requested >= 0;
                bool settingTint = dimming.Requested >= 0;
                bool light = brightness.Refresh();
                bool tint = dimming.Refresh();
                if ((settingLight && !light) || (settingTint && !tint))
                {
                    quickMessage = "XREAL did not confirm the change. Showing reported levels.";
                    Debug.LogWarning("[AVTL] " + quickMessage);
                }
                Debug.Log($"[AVTL] Glasses controls: brightness levels={brightness.Count}, dimming levels={dimming.Count}");
                quickDirty = true;
            }
            if (quickDirty || Time.unscaledTime >= nextTrackingCheck)
            {
                nextTrackingCheck = Time.unscaledTime + .5f;
                string hint = TrackingHint();
                if (hint != trackingHint) quickDirty = true;
                trackingHint = hint;
            }
            if (quickDirty || Time.unscaledTime >= nextLeadUpdate)
            {
                nextLeadUpdate = Time.unscaledTime + .1f;
                phone.UpdateHeadPrediction(prediction,mode == Tracking.Position);
            }
            if (!quickDirty) return;
            quickDirty = false;
            var active = XREALPlugin.GetTrackingType();
            int dof = active == TrackingType.MODE_6DOF ? 6 : active == TrackingType.MODE_3DOF ? 3 : 0;
            phone.UpdateGlasses(dof,SupportsPosition(),switching,neckStrength,brightness,dimming,trackingHint,quickMessage);
        }
    }
}
