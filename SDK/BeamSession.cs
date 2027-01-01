// SPDX-License-Identifier: MIT
// ALVR Beam local Unity SDK. Use from Unity's main thread on Windows x64.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace AlvrBeam
{
    public struct BeamFrame
    {
        public long TimestampNs;
        public int Width, Height, RefreshRate;
        public Pose Head, LeftEye, RightEye;
        public Vector4 LeftFov, RightFov;
        public Pose? LeftController, RightController;
        public Pose[] LeftHand, RightHand;
        public float LeftTrigger, RightTrigger;
        public Vector2 Stick;
        public bool StickTouched, Menu;
        internal int TrackingFlags;
        public int TrackingMode => (TrackingFlags & 0x30) == 0x20 ? 6 : (TrackingFlags & 0x30) == 0x10 ? 3 : 0;
        public bool PositionTracked => TrackingMode == 6 && (TrackingFlags & 0x40) != 0;
    }

    public sealed class BeamSession : IDisposable
    {
        const string Name = @"Local\ALVRBeam.v1";
        const int Pixels = 4096, Capacity = Pixels + 3840 * 2160 * 4;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr OpenFileMapping(uint access, bool inherit, string name);
        [DllImport("kernel32.dll")] static extern IntPtr MapViewOfFile(IntPtr file, uint access, uint high, uint low, UIntPtr size);
        [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(IntPtr view);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr file);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr OpenEvent(uint access, bool inherit, string name);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] static extern long GetTickCount64();
        [DllImport("BeamGpu")] static extern IntPtr beam_writer(IntPtr texture, IntPtr shared, long session);
        [DllImport("BeamGpu")] static extern void beam_release(IntPtr writer);
        [DllImport("BeamGpu")] static extern IntPtr beam_callback();
        [DllImport("BeamGpu")] static extern IntPtr beam_frame(IntPtr writer, long stamp);

        IntPtr view, poseReady;
        IntPtr writer, callback;
        CommandBuffer publish;
        RenderTexture upload;
        bool gpuUnavailable;
        long retryAt, generation, lastRequested;
        int depthSlot;
        public bool DepthSupported => view != IntPtr.Zero && generation != 0 &&
            Marshal.ReadInt64(view,2096) == generation;
        bool disposed;
        int pending;
        readonly float[] data = new float[416];
        readonly Pose[] left = new Pose[26], right = new Pose[26];
        byte[] image;
        int width, height;
        public bool Streaming { get; private set; }
        public bool Direct { get; private set; }
        public bool? Worn { get; private set; }

        public bool Poll()
        {
            if (disposed) return false;
            long now = GetTickCount64();
            if (view == IntPtr.Zero && now >= retryAt)
            {
                retryAt = now + 500;
                var handle = OpenFileMapping(6,false,Name);
                if (handle != IntPtr.Zero)
                {
                    view = MapViewOfFile(handle,6,0,0,(UIntPtr)Capacity);
                    CloseHandle(handle);
                }
            }
            if (view == IntPtr.Zero) return false;
            long beat = Marshal.ReadInt64(view,0);
            if (beat <= 0 || now < beat || now - beat > 2000)
            {
                Detach();
                return false;
            }
            long current = Marshal.ReadInt64(view,16);
            if (current != generation)
            {
                ReleaseGpu();
                if (poseReady != IntPtr.Zero) CloseHandle(poseReady);
                poseReady = OpenEvent(0x00100000,false,Name + ".PoseReady");
                generation = current;
                width = height = 0;
                lastRequested = 0;
            }
            int flags = Marshal.ReadInt32(view,8);
            Streaming = (flags & 1) != 0;
            Direct = (flags & 2) != 0;
            Worn = !Streaming || (flags & 4) == 0 ? (bool?)null : (flags & 8) != 0;
            return true;
        }

        long lastTurn, turnGeneration, turnTime;

        public bool TryReadAirRay(out int sample)
        {
            sample = 0;
            if (view == IntPtr.Zero || !Streaming || !Direct || generation == 0 ||
                Marshal.ReadInt64(view,16) != generation) return false;
            long record = Marshal.ReadInt64(view,2264);
            if (record == 0 || unchecked((uint)GetTickCount64() - (uint)(record >> 32)) > 250) return false;
            sample = unchecked((int)record);
            return true;
        }

        // Opt in only while a Direct producer owns a focused pointing surface.
        // X is right and Y is down, in degrees since the previous read.
        public Vector2 ReadAirTurn(bool focused)
        {
            if (view == IntPtr.Zero || !Streaming || !Direct || generation == 0 ||
                Marshal.ReadInt64(view,16) != generation) return Vector2.zero;
            long now = GetTickCount64();
            long total = Marshal.ReadInt64(view,2256);
            long previous = lastTurn;
            lastTurn = total;
            bool continuous = focused && generation == turnGeneration && now - turnTime <= 200;
            turnGeneration = focused ? generation : 0;
            turnTime = now;
            Marshal.WriteInt64(view,2248,now);
            Marshal.WriteInt64(view,2240,turnGeneration);
            if (!continuous) return Vector2.zero;
            return new Vector2(unchecked((int)(total >> 32) - (int)(previous >> 32)),
                unchecked((int)total - (int)previous)) / 96f;
        }

        Pose PoseAt(int i) => new Pose(new Vector3(data[i+4],data[i+5],-data[i+6]),
            new Quaternion(-data[i],-data[i+1],data[i+2],data[i+3]));
        Vector4 FovAt(int i) => new Vector4(Mathf.Tan(data[i]),Mathf.Tan(data[i+1]),
            Mathf.Tan(data[i+2]),Mathf.Tan(data[i+3]));
        Pose[] Joints(Pose[] output, int offset)
        {
            for (int i = 0; i < output.Length; i++) output[i] = PoseAt(offset+7*i);
            return output;
        }

        // Only the rendering producer waits. Discovery and input observers never consume the signal.
        public bool WaitForPose(long previous, int refreshRate)
        {
            if (!Direct || !Streaming || poseReady == IntPtr.Zero || previous == 0 || refreshRate < 1)
                return false;
            // Drain a signal left over from rendering, then recheck the timestamp to avoid a lost wake.
            WaitForSingleObject(poseReady,0);
            if (Marshal.ReadInt64(view,40) != previous) return true;
            return WaitForSingleObject(poseReady,(uint)Math.Min(25,2 + (999 + refreshRate)/refreshRate)) != uint.MaxValue;
        }

        public bool ReadFrame(out BeamFrame frame)
        {
            frame = default;
            if (!Poll() || !Direct || !Streaming) return false;
            // Read a complete sample without blocking the render thread on the producer.
            int sequence = Marshal.ReadInt32(view,32);
            if ((sequence & 1) != 0) return false;
            Thread.MemoryBarrier();
            long stamp = Marshal.ReadInt64(view,40);
            long age = GetTickCount64() - Marshal.ReadInt64(view,48);
            int w = Marshal.ReadInt32(view,56), h = Marshal.ReadInt32(view,60);
            int hz = Marshal.ReadInt32(view,64), mask = Marshal.ReadInt32(view,68);
            Marshal.Copy(IntPtr.Add(view,72),data,0,data.Length);
            Thread.MemoryBarrier();
            if (sequence != Marshal.ReadInt32(view,32) || generation != Marshal.ReadInt64(view,16) ||
                age < 0 || age > 500 || stamp <= 0 || w < 32 || w > 1920 || h < 32 || h > 2160 ||
                hz < 1 || hz > 240) return false;
            width = w;
            height = h;
            frame = new BeamFrame {
                TimestampNs = stamp, Width = w, Height = h, RefreshRate = hz,
                TrackingFlags = mask,
                Head = PoseAt(0), LeftEye = PoseAt(7), RightEye = PoseAt(14),
                LeftFov = FovAt(21), RightFov = FovAt(25),
                LeftController = (mask & 1) != 0 ? PoseAt(29) : (Pose?)null,
                RightController = (mask & 2) != 0 ? PoseAt(36) : (Pose?)null,
                LeftHand = (mask & 4) != 0 ? Joints(left,43) : null,
                RightHand = (mask & 8) != 0 ? Joints(right,225) : null,
                LeftTrigger = data[407], RightTrigger = data[408],
                Stick = new Vector2(data[409],data[410]), StickTouched = data[411] != 0, Menu = data[412] != 0
            };
            return true;
        }

        bool SubmitGpu(RenderTexture stereo, long stamp)
        {
            if (gpuUnavailable || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) return false;
            if (writer == IntPtr.Zero)
            {
                long handle = Marshal.ReadInt64(view,2080);
                if (handle == 0) return false;
                try
                {
                    callback = beam_callback();
                    upload = new RenderTexture(stereo.width, stereo.height, 0,
                        UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm);
                    upload.Create();
                    writer = beam_writer(upload.GetNativeTexturePtr(),new IntPtr(handle),generation);
                }
                catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException ||
                    ex is BadImageFormatException) { }
                if (writer == IntPtr.Zero)
                {
                    ReleaseGpu();
                    gpuUnavailable = true;
                    return false;
                }
            }
            // Match the vertical inversion used when uploading bottom-up CPU readback.
            Graphics.Blit(stereo,upload,new Vector2(1,-1),new Vector2(0,1));
            var frame = beam_frame(writer,stamp);
            if (frame != IntPtr.Zero)
            {
                if (publish == null) publish = new CommandBuffer { name = "Beam Direct publish" };
                publish.Clear();
                publish.IssuePluginEventAndData(callback,0,frame);
                Graphics.ExecuteCommandBuffer(publish);
            }
            return true;
        }

        void ReleaseGpu()
        {
            if (writer != IntPtr.Zero) beam_release(writer);
            writer = IntPtr.Zero;
            publish?.Release();
            publish = null;
            if (upload != null) UnityEngine.Object.Destroy(upload);
            upload = null;
            gpuUnavailable = false;
        }

        public void Submit(RenderTexture stereo, long timestampNs, bool inverseDepthAlpha = false)
        {
            if (disposed || !Direct || !Streaming || width == 0 || stereo == null ||
                stereo.width != width*2 || stereo.height != height || timestampNs <= lastRequested ||
                pending >= 2) return;
            long session = generation;
            lastRequested = timestampNs;
            // The encoder only interprets alpha on explicitly tagged frames.
            // Allow for deferred render-thread publication and asynchronous readback.
            if (inverseDepthAlpha && DepthSupported)
            {
                Marshal.WriteInt64(view,2104 + (depthSlot++ & 15)*8,timestampNs);
                Thread.MemoryBarrier();
            }
            if (SubmitGpu(stereo,timestampNs) || !SystemInfo.supportsAsyncGPUReadback) return;
            pending++;
            AsyncGPUReadback.Request(stereo,0,TextureFormat.RGBA32,request => {
                pending--;
                if (request.hasError || disposed || view == IntPtr.Zero || session != generation ||
                    Marshal.ReadInt64(view,16) != session || (Marshal.ReadInt32(view,8) & 3) != 3 ||
                    timestampNs <= Marshal.ReadInt64(view,2056)) return;
                var pixels = request.GetData<byte>();
                if (pixels.Length != width*height*8 || pixels.Length > Capacity-Pixels) return;
                if (image == null || image.Length != pixels.Length) image = new byte[pixels.Length];
                pixels.CopyTo(image);
                int odd = Marshal.ReadInt32(view,2048) | 1;
                Marshal.WriteInt32(view,2048,odd);
                Thread.MemoryBarrier();
                Marshal.Copy(image,0,IntPtr.Add(view,Pixels),image.Length);
                Marshal.WriteInt64(view,2056,timestampNs);
                Marshal.WriteInt64(view,2064,session);
                Marshal.WriteInt32(view,2072,image.Length);
                Thread.MemoryBarrier();
                Marshal.WriteInt32(view,2048,unchecked(odd+1));
            });
        }

        void Detach()
        {
            ReleaseGpu();
            if (poseReady != IntPtr.Zero) CloseHandle(poseReady);
            poseReady = IntPtr.Zero;
            if (view != IntPtr.Zero) UnmapViewOfFile(view);
            view = IntPtr.Zero;
            Streaming = Direct = false;
            Worn = null;
            generation = lastRequested = 0;
            width = height = 0;
        }

        public void Dispose()
        {
            disposed = true;
            Detach();
        }
    }
}
