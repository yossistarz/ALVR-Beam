#if UNITY_ANDROID
using System.IO;
using Unity.XR.XREAL;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;

namespace Avtl
{
    public static class AndroidBuild
    {
        const BuildTargetGroup Group = BuildTargetGroup.Android;

        static T Settings<T>(string key, string path) where T : ScriptableObject
        {
            if (EditorBuildSettings.TryGetConfigObject(key, out T value)) return value;
            value = ScriptableObject.CreateInstance<T>();
            AssetDatabase.CreateAsset(value, path);
            EditorBuildSettings.AddConfigObject(key, value, true);
            return value;
        }

        [MenuItem("ALVR Beam/Build Beam Pro APK")]
        public static void Build()
        {
            VerifyProjections();
            foreach (string name in new[] { "libalvr_client_core", "libavtl", "libbeam_link" })
            {
                var path = $"Assets/Plugins/Android/arm64-v8a/{name}.so";
                if (name == "libbeam_link" && !File.Exists(path)) continue;
                if (!(AssetImporter.GetAtPath(path) is PluginImporter plugin))
                    throw new BuildFailedException($"Missing {path}. Run Native\\Build.ps1.");
                plugin.SetCompatibleWithAnyPlatform(false);
                plugin.SetCompatibleWithEditor(false);
                plugin.SetCompatibleWithPlatform(BuildTarget.Android, true);
                plugin.SetPlatformData(BuildTarget.Android, "CPU", "ARM64");
                plugin.SaveAndReimport();
            }

            PlayerSettings.companyName = "AVTL";
            PlayerSettings.productName = "ALVR Beam";
            PlayerSettings.bundleVersion = "0.16.3";
            PlayerSettings.Android.bundleVersionCode = 47;
            SetLauncherIcons();
            PlayerSettings.Android.optimizedFramePacing = false;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.avtl.beam");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            PlayerSettings.colorSpace = ColorSpace.Gamma;
            var xr = Settings<XRGeneralSettingsPerBuildTarget>(XRGeneralSettings.k_SettingsKey, "Assets/XRGeneral.asset");
            if (!xr.HasSettingsForBuildTarget(Group)) xr.CreateDefaultSettingsForBuildTarget(Group);
            if (!xr.HasManagerSettingsForBuildTarget(Group)) xr.CreateDefaultManagerSettingsForBuildTarget(Group);
            var manager = xr.ManagerSettingsForBuildTarget(Group);
            if (manager.activeLoaders.Count != 1 || !(manager.activeLoaders[0] is XREALXRLoader))
            {
                if (!XRPackageMetadataStore.AssignLoader(manager, typeof(XREALXRLoader).FullName, Group))
                    throw new BuildFailedException("Unable to register XREAL loader");
            }
            var settings = Settings<XREALSettings>(XREALSettings.k_SettingsKey, "Assets/BeamXR.asset");
            settings.StereoRendering = StereoRenderingMode.SinglePassInstanced;
            settings.InitialTrackingType = TrackingType.MODE_6DOF;
            settings.InitialInputSource = InputSource.Controller;
            settings.SupportMultiResume = true;
            settings.VirtualController = null;
            EditorUtility.SetDirty(settings);
            EditorUtility.SetDirty(xr);
            AssetDatabase.SaveAssets();
            const string scene = "Assets/Beam.unity";
            if (!File.Exists(scene))
            {
                var empty = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(empty, scene);
            }
            EditorBuildSettings.scenes = new[] {new EditorBuildSettingsScene(scene, true)};
            bool replay = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-avtlReplay") >= 0;
            bool motion = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-avtlMotionReplay") >= 0;
            bool depthHD = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-avtlDepthHD") >= 0;
            bool forward = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-avtlForwardDepth") >= 0;
            bool preferDepth = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-avtlPreferDepth") >= 0;
            string output = forward ? "../Build/DeviceTests/AVTL-Forward.apk" :
                depthHD ? "../Build/DeviceTests/AVTL-DepthHD.apk" :
                motion ? "../Build/DeviceTests/AVTL-Motion.apk" :
                replay ? "../Build/DeviceTests/AVTL-Replay.apk" : "../Build/ALVR-Beam.apk";
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            bool previousTiming = PlayerSettings.enableFrameTimingStats;
            try
            {
                if (!depthHD && !replay) PlayerSettings.enableFrameTimingStats = true;
                var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                    scenes = new[] {scene}, locationPathName = output, target = BuildTarget.Android,
                    extraScriptingDefines = depthHD ? new[] {"AVTL_DEPTH_HD"} :
                        motion ? new[] {"AVTL_REPLAY","AVTL_MOTION","AVTL_FORWARD"} :
                        replay ? new[] {"AVTL_REPLAY"} : preferDepth ? new[] {"AVTL_FORWARD","AVTL_PREFER_DEPTH"} : new[] {"AVTL_FORWARD"}
                });
                if (result.summary.result != BuildResult.Succeeded)
                    throw new BuildFailedException(result.summary.result.ToString());
            }
            finally
            {
                if (PlayerSettings.enableFrameTimingStats != previousTiming)
                {
                    PlayerSettings.enableFrameTimingStats = previousTiming;
                    AssetDatabase.SaveAssets();
                }
            }
        }

        static void SetLauncherIcons()
        {
            Texture2D Icon(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Editor/Beam-{name}.png")
                ?? throw new BuildFailedException("Missing Beam launcher icon: " + name);
            void Apply(PlatformIconKind kind, params Texture2D[] layers)
            {
                var slots = PlayerSettings.GetPlatformIcons(NamedBuildTarget.Android,kind);
                foreach (var slot in slots) slot.SetTextures(layers);
                PlayerSettings.SetPlatformIcons(NamedBuildTarget.Android,kind,slots);
            }
            Apply(AndroidPlatformIconKind.Adaptive,Icon("bg"),Icon("fg"));
            Apply(AndroidPlatformIconKind.Round,Icon("round"));
            Apply(AndroidPlatformIconKind.Legacy,Icon("tile"));
        }

        static void VerifyProjections()
        {
            var asymmetric = Matrix4x4.Frustum(-.04f, .06f, -.03f, .05f, .1f, 100);
            if (Vector4.Distance(Eye.Projection(asymmetric), new Vector4(-.4f, .6f, .5f, -.3f)) > .0001f)
                throw new BuildFailedException("Asymmetric eye projection mismatch");
            var pose = Quaternion.Euler(15, -31, 42);
            var ray = new Vector3(.35f, .12f, 1f);
            if (Vector3.Distance(Eye.Mirror(pose * ray), Eye.Mirror(pose) * Eye.Mirror(ray)) > .0001f)
                throw new BuildFailedException("Unity / ALVR coordinate conversion mismatch");
            var lean = new Vector3(.05f, -.04f, .1f);
            var landmark = new Vector3(.3f, .2f, 2f);
            var direction = Quaternion.Inverse(pose) * (landmark - lean);
            var reprojected = Eye.Reprojection(pose, lean, 2).MultiplyVector(direction);
            if (Vector3.Distance(reprojected.normalized, landmark.normalized) > .0001f)
                throw new BuildFailedException("Leaning and turning must leave the focused landmark stationary");
            foreach (bool right in new[] {false, true})
            {
                var grip = DevicePose.FromAim(pose, lean, right);
                // Apply the measured OpenVR tip in right-handed coordinates.
                var tip = grip.position + grip.rotation * new Vector3(right ? -.016694f : .016694f, -.02522f, -.085313f);
                var forward = grip.rotation * new Vector3(0, -.6073758f, -.7944147f);
                if (Vector3.Distance(Eye.Mirror(tip), lean) > .0001f ||
                    Vector3.Distance(Eye.Mirror(forward), pose * Vector3.forward) > .0001f)
                    throw new BuildFailedException("SteamVR controller tip does not match the XREAL ray");
            }
        }
    }
}
#endif
