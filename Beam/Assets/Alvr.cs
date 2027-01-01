using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Avtl
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Eye
    {
        public Quaternion rotation;
        public Vector3 position;
        public Vector4 angles;

        public static Quaternion Mirror(Quaternion q) => new Quaternion(-q.x, -q.y, q.z, q.w);
        public static Vector3 Mirror(Vector3 v) => new Vector3(v.x, v.y, -v.z);

        // Map a current-eye ray to where it intersected the old camera's Z=depth plane.
        // With no depth buffer this corrects translation at one distance, not at every object.
        public static Matrix4x4 Reprojection(Quaternion rotation, Vector3 offset, float depth)
        {
            var warp = Matrix4x4.Rotate(rotation);
            var z = warp.GetRow(2);
            warp.SetRow(0, (depth - offset.z) * warp.GetRow(0) + offset.x * z);
            warp.SetRow(1, (depth - offset.z) * warp.GetRow(1) + offset.y * z);
            warp.SetRow(2, depth * z);
            return warp;
        }

        public static Vector4 Projection(Matrix4x4 m)
        {
            return new Vector4((m.m02 - 1) / m.m00, (m.m02 + 1) / m.m00,
                (m.m12 + 1) / m.m11, (m.m12 - 1) / m.m11);
        }

        public Vector4 Tangents()
        {
            var fov = angles;
            for (int n = 0; n < 4; n++) fov[n] = Mathf.Tan(fov[n]);
            return fov;
        }

        public void Bind(Material material, int eye, Eye calibration, Vector4 projection, Quaternion head,
            Vector3 center, WarpMode warp)
        {
            var inverse = Quaternion.Inverse(Mirror(rotation));
            var delta = warp == WarpMode.Off ? Mirror(calibration.rotation) :
                inverse * head * Mirror(calibration.rotation);
            var currentEye = center + head * Mirror(calibration.position);
            var shift = inverse * (currentEye - Mirror(position));
            // Do not warp between unrelated tracking origins during recentering.
            bool validShift = shift.sqrMagnitude <= .25f * .25f;
            if (!validShift || (warp != WarpMode.Focus && warp != WarpMode.Depth)) shift = Vector3.zero;
            Vector4 fov = Tangents();
            material.SetVector(eye == 0 ? "_EncodedLeft" : "_EncodedRight", fov);
            material.SetVector(eye == 0 ? "_DisplayLeft" : "_DisplayRight", projection);
            bool depth = warp == WarpMode.Depth && validShift;
            // For a source point at Z, translate the rotated UV by (bias - uv * dz) / Z.
            var bias = depth ? new Vector4((shift.x - fov.x * shift.z) / (fov.y - fov.x),
                (shift.y - fov.w * shift.z) / (fov.z - fov.w),shift.z,1) : Vector4.zero;
            material.SetVector(eye == 0 ? "_DepthLeft" : "_DepthRight",bias);
            material.SetMatrix(eye == 0 ? "_DeltaLeft" : "_DeltaRight",
                Reprojection(delta,depth ? Vector3.zero : shift,2f));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StereoFrame
    {
        public Eye left, right;

        public delegate int Read(IntPtr target, out StereoFrame next);

        public int Acquire(IntPtr target, Read read)
        {
            // IL2CPP clears out parameters even when the decoder has no new image.
            // Keep the previous texture's two eye poses and projections as one unit.
            int ticket = read(target, out var next);
            if (ticket > 0) this = next;
            return ticket;
        }
    }

    public enum FrameTiming { Normal, Retry, Latest, Paced }

    // Keep scheduling state separate from the fixed native StereoFrame ABI.
    public sealed class FramePoll
    {
        int scheduledAt = -1;
        StereoFrame.Read pacedRead;
        public int LateChecks { get; private set; }
        public int LateFrames { get; private set; }
        public StereoFrame Current;

        public int Begin(int tick, FrameTiming timing, IntPtr texture, StereoFrame.Read read)
        {
            // Use the XR render callback as the clock. Keep a fresh second image
            // for the next refresh, except when Fast response requests the newest.
            pacedRead = timing == FrameTiming.Paced ? read : null;
            if (timing == FrameTiming.Latest || timing == FrameTiming.Paced)
            {
                scheduledAt = tick;
                return 0;
            }
            int ticket = Current.Acquire(texture, read);
            scheduledAt = ticket == 0 ? tick : -1;
            return ticket;
        }

        public int BeforeRender(int tick, IntPtr texture, StereoFrame.Read read)
        {
            if (scheduledAt != tick) return 0;
            scheduledAt = -1;
            LateChecks++;
            int ticket = Current.Acquire(texture, pacedRead ?? read);
            if (ticket > 0) LateFrames++;
            return ticket;
        }
    }

    public sealed class Alvr : IDisposable
    {
        const string Core = "alvr_client_core", Bridge = "avtl";
        [DllImport(Bridge)] static extern void avtl_init(IntPtr vm, IntPtr context, int w, int h, float hz);
        [DllImport(Bridge)] static extern int avtl_poll(out int w, out int h);
        [DllImport(Bridge)] static extern int avtl_acquire(IntPtr target, out StereoFrame frame);
        [DllImport(Bridge)] static extern int avtl_try_acquire(IntPtr target, out StereoFrame frame);
        [DllImport(Bridge)] static extern int avtl_waiting(int ticket);
#if AVTL_FORWARD
        [DllImport(Bridge)] static extern int avtl_prepare_forward_depth(int ticket, out int eyeWidth, out int rows);
#else
        [DllImport(Bridge)] static extern int avtl_prepare_depth(int ticket, out int eyeWidth, out int rows, out int limits);
#endif
        [DllImport(Bridge)] static extern int avtl_set_depth_target(int ticket, IntPtr texture);
        [DllImport(Bridge)] static extern float avtl_focus_distance(int ticket);
        [DllImport(Bridge)] static extern IntPtr avtl_renderer();
        [DllImport(Bridge)] static extern void avtl_stop_decoder();
        [DllImport(Bridge)] static extern void avtl_track(ref DevicePose pose, ref Vector3 velocity, ref Vector3 angular,
            [In] DevicePose[] leftAim, [In] DevicePose[] rightAim, [In] DevicePose[] left, [In] DevicePose[] right,
            int trackingFlags);
        [DllImport(Core)] static extern void alvr_send_view_params([In] Eye[] views);
        [DllImport(Core)] static extern void avtl_select_host(uint address);
        [DllImport(Core)] static extern float avtl_head_prediction_seconds();
        [DllImport(Core)] [return: MarshalAs(UnmanagedType.I1)]
        static extern bool avtl_request_depth([MarshalAs(UnmanagedType.I1)] bool enabled);
        [DllImport(Core)] static extern void avtl_mute([MarshalAs(UnmanagedType.I1)] bool muted);
        [DllImport(Core)] static extern int avtl_microphone_state();
        [DllImport(Core)] static extern void avtl_microphone(int device);
        [DllImport(Core)] static extern void alvr_resume();
        [DllImport(Core)] static extern void alvr_pause();
        [DllImport(Core)] static extern void alvr_destroy();
        [DllImport(Core)] static extern ulong alvr_hostname([Out] byte[] bytes);
        [DllImport(Core)] static extern ulong alvr_hud_message([Out] byte[] bytes);

        readonly IntPtr activity, renderer;
        readonly Eye[] views;
        readonly byte[] text = new byte[4096];
        static readonly StereoFrame.Read ReadFrame = avtl_acquire;
        static readonly StereoFrame.Read ReadLate = avtl_try_acquire;
        readonly FramePoll frames = new FramePoll();
        public StereoFrame Frame => frames.Current;
        public int LateChecks => frames.LateChecks;
        public int LateFrames => frames.LateFrames;
        public readonly string Hostname;
        public RenderTexture Video { get; private set; }
        Texture2D depth;
        IntPtr depthTarget;
        public bool HasDepth { get; private set; }
        public bool WaitingCard { get; private set; }
        public Texture2D Depth => HasDepth ? depth : null;
        public Vector4 DepthLimits { get; private set; }
        bool requestedDepth, planeOnly;
        public float FocusMetres { get; private set; }
        public void RequestDepth(bool enabled, bool plane = false)
        {
            if (planeOnly != plane) FocusMetres = 0;
            planeOnly = plane;
            if (requestedDepth != enabled && avtl_request_depth(enabled)) requestedDepth = enabled;
        }
        public string Message { get; private set; }
        public bool Running { get; private set; }
        public float HeadPredictionSeconds => Running ? avtl_head_prediction_seconds() : 0;
        public bool RestartRequested { get; private set; }
        bool checkedVideo;
        public bool Muted { get; private set; }
        public int MicrophoneState => Running ? avtl_microphone_state() : 0;
        public void SetMicrophone(int device)
        {
            if (Running) avtl_microphone(device);
        }
        public float LastFrame { get; private set; }
#if AVTL_MOTION
        public int VideoTicket { get; private set; }
#endif
        IntPtr texture;

        public Alvr(Eye[] eyes, int width, int height, float hz)
        {
            views = eyes;
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var current = player.GetStatic<AndroidJavaObject>("currentActivity"))
                activity = AndroidJNI.NewGlobalRef(current.GetRawObject());
            avtl_init(AndroidJNI.GetJavaVM(), activity, width, height, hz);
            renderer = avtl_renderer();
            Hostname = Encoding.UTF8.GetString(text, 0, (int)alvr_hostname(text) - 1);
        }

        public void Connect(IPAddress target, bool videoVerified)
        {
            checkedVideo = videoVerified;
            avtl_select_host(Discovery.HostNumber(target));
            Message = "";
            Running = true;
            alvr_resume();
        }

        public void Track(Quaternion rotation, Vector3 position, Vector3 velocity, Vector3 angular, BeamInput input,
            bool sixDof, bool positionTracked)
        {
            var head = new DevicePose(rotation, position);
            velocity = Eye.Mirror(velocity);
            angular = -Eye.Mirror(angular);
            int trackingFlags = sixDof ? (positionTracked ? 0x60 : 0x20) : 0x10;
            avtl_track(ref head, ref velocity, ref angular, input.LeftAim, input.RightAim, input.Left, input.Right,
                trackingFlags);
        }

        public void ToggleMute()
        {
            Muted = !Muted;
            avtl_mute(Muted);
        }

        public string Pump(bool acceptFrame, FrameTiming timing)
        {
            while (true)
            {
                int status = avtl_poll(out int width, out int height);
                if (status == 0) break;
                switch (status)
                {
                    case 1:
                        // ALVR's C API does not accept a destination capacity.
                        ulong size = alvr_hud_message(null);
                        if (size > (ulong)text.Length) return "ALVR returned an oversized status message.";
                        Message = Encoding.UTF8.GetString(text, 0, (int)alvr_hud_message(text) - 1);
                        Debug.Log($"[AVTL] {Message}");
                        // ALVR 20.14.1 exposes ServerControlPacket::Restarting only as a HUD event.
                        if (Message.Contains("The streamer is restarting"))
                        {
                            RestartRequested = true;
                            return null;
                        }
                        break;
                    case 2:
                        if (width > 4096)
                            return $"Video width {width} exceeds the Beam Pro decoder limit. In ALVR set Transcoding view resolution to 1920 per eye.";
                        if (checkedVideo && width > VideoProbe.MaxEyeWidth * 2)
                            return "ALVR video width changed after the compatibility check. Check the PC and retry.";
                        if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                            return "Unsupported video resolution. Lower the resolution on the PC.";
                        Video = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                        if (!Video.Create()) return "Unable to allocate the stereo video texture.";
                        texture = Video.GetNativeTexturePtr();
                        alvr_send_view_params(views);
                        Debug.Log($"[AVTL] Stream started: {width}x{height}");
                        break;
                    case 3:
                        if (Video != null && LastFrame == 0)
                            return $"Connected to the PC but no video decoded at {Video.width}x{Video.height}. Check ALVR video settings.";
                        return "Stream stopped. Check ALVR Beam Streamer and the PC connection.";
                    case -1: return "Disable foveated encoding and HDR in ALVR, then reconnect.";
                    default: return "ALVR decoder configuration failed.";
                }
            }
            if (Video != null && acceptFrame)
            {
                int ticket = Submit(frames.Begin(Time.frameCount, timing, texture, ReadFrame));
                if (ticket < 0) return "GPU video import failed. Check the AVTL device log.";
            }
            return null;
        }

        int Submit(int ticket)
        {
            if (ticket > 0)
            {
                WaitingCard = avtl_waiting(ticket) != 0;
                int eyeWidth = 0, rows = 0;
                FocusMetres = requestedDepth && planeOnly ? avtl_focus_distance(ticket) : 0;
#if AVTL_FORWARD
                HasDepth = requestedDepth && !planeOnly && avtl_prepare_forward_depth(ticket,out eyeWidth,out rows) != 0;
#else
                int limits = 0;
                HasDepth = requestedDepth && !planeOnly && avtl_prepare_depth(ticket,out eyeWidth,out rows,out limits) != 0;
                if (HasDepth) DepthLimits = new Vector4((limits & 255)/64f,(limits >> 8)/64f,0,0);
#endif
                if (HasDepth)
                {
                    if (depth == null || depth.width != 2*eyeWidth || depth.height != rows)
                    {
                        if (depth != null) UnityEngine.Object.Destroy(depth);
                        depth = new Texture2D(2*eyeWidth,rows,TextureFormat.R8,false,true)
                            { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                        depth.Apply(false,true);
                        depthTarget = depth.GetNativeTexturePtr();
                    }
                    HasDepth = avtl_set_depth_target(ticket,depthTarget) != 0;
                }
                if (LastFrame == 0) Debug.Log("[AVTL] First decoded frame");
#if AVTL_MOTION
                VideoTicket = ticket;
#endif
                GL.IssuePluginEvent(renderer, ticket);
                LastFrame = Time.unscaledTime;
            }
            return ticket;
        }

        public bool CheckLateFrame()
        {
            return Submit(frames.BeforeRender(Time.frameCount, texture, ReadLate)) >= 0;
        }

        void Stop()
        {
            if (!Running) return;
            SetMicrophone(0);
            if (frames.LateChecks > 0) Debug.Log($"[AVTL] Pre-render: {frames.LateFrames} late frames from {frames.LateChecks} checks");
            Running = false;
            alvr_pause();
            avtl_stop_decoder();
            requestedDepth = false;
            HasDepth = false;
            WaitingCard = false;
            if (depth != null) UnityEngine.Object.Destroy(depth);
            depth = null;
            depthTarget = IntPtr.Zero;
            if (Video != null)
            {
                Video.Release();
                UnityEngine.Object.Destroy(Video);
                Video = null;
            }
            LastFrame = 0;
        }

        public void Dispose()
        {
            Stop();
            alvr_destroy();
            AndroidJNI.DeleteGlobalRef(activity);
        }
    }
}
