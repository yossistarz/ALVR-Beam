#if AVTL_MOTION && AVTL_REPLAY
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

namespace Avtl
{
    public sealed partial class BeamClient
    {
        const int Cycle = 360, Band = 16;
        int motionTick = -1, pendingReads, saved, errors;
        WarpMode motionWarp;
        XRDisplaySubsystem xr;
        CommandBuffer capture;
        RenderTexture bands, pair, preview;
        BinaryWriter dump;
        float yaw, lateral;
        bool finished;
        Pose[] trace;
        float[] sampleTimes;
        float cycleStart;
        byte[] buffer;

        void ReadPath()
        {
            var path = Path.Combine(Application.persistentDataPath,"motion-path.bin");
            if (!File.Exists(path)) return;
            using var data = new BinaryReader(File.OpenRead(path));
            if (data.BaseStream.Length % 32 != 0 || data.BaseStream.Length < 64 || data.BaseStream.Length > 32*4096)
                throw new InvalidDataException("Invalid replay path size");
            int count = (int)data.BaseStream.Length / 32;
            var times = new float[count];
            var poses = new Pose[count];
            for (int i = 0; i < count; i++)
            {
                float t = data.ReadSingle();
                var p = new Vector3(data.ReadSingle(),data.ReadSingle(),data.ReadSingle());
                var q = new Quaternion(data.ReadSingle(),data.ReadSingle(),data.ReadSingle(),data.ReadSingle());
                if (!(i == 0 ? t == 0 : t > times[i-1] && t <= 6) ||
                    !(p.sqrMagnitude <= 1 && Mathf.Abs(Quaternion.Dot(q,q)-1) < .001f))
                    throw new InvalidDataException("Invalid replay pose");
                times[i] = t;
                poses[i] = new Pose(p,q.normalized);
            }
            sampleTimes = times;
            trace = poses;
        }

        void ReplayPose(ref Vector3 point, ref Quaternion rotation)
        {
            if (motionTick < 0 && !alvr.HasDepth) return;
            if (motionTick >= 3*Cycle-1)
            {
                ++motionTick;
                rotation = Quaternion.identity;
                point = Quaternion.Inverse(origin) * translation.Anchor;
                return;
            }
            ++motionTick;
            int phase = motionTick % Cycle;
            if (motionTick == 0) ReadPath();
            motionWarp = motionTick < Cycle ? WarpMode.Rotation :
                motionTick < 2 * Cycle ? WarpMode.Depth : WarpMode.Focus;
            if (trace != null)
            {
                float now = Time.realtimeSinceStartup;
                if (phase == 0) cycleStart = now;
                float t = Mathf.PingPong(now-cycleStart,sampleTimes[sampleTimes.Length-1]);
                int i = 1;
                while (i < trace.Length-1 && sampleTimes[i] < t) ++i;
                float f = Mathf.InverseLerp(sampleTimes[i-1],sampleTimes[i],t);
                rotation = Quaternion.Slerp(trace[i-1].rotation,trace[i].rotation,f);
                var position = Vector3.Lerp(trace[i-1].position,trace[i].position,f);
                point = Quaternion.Inverse(origin) * (translation.Anchor + position);
                return;
            }
            float wave = Mathf.Sin(phase * (2 * Mathf.PI / 90));
            yaw = phase < 180 ? 13 * wave : 0;
            lateral = (phase < 90 ? 0 : phase < 180 ? .025f : .065f) * wave;
            rotation = Quaternion.Euler(0,yaw,0);
            point = Quaternion.Inverse(origin) * (translation.Anchor + Vector3.right * lateral);
        }

        void CaptureEyes(WarpMode mode)
        {
            if (finished || motionTick < 0) return;
            if (motionTick >= 3 * Cycle)
            {
                capture?.Clear();
                if (pendingReads == 0 || motionTick > 3 * Cycle + 120) EndCapture();
                return;
            }
            if (xr == null)
            {
                var displays = new List<XRDisplaySubsystem>();
                SubsystemManager.GetSubsystems(displays);
                xr = displays.Find(d => d.running);
            }
            if (xr == null || xr.GetRenderPassCount() == 0) return;
            xr.GetRenderPass(0,out var pass);
            var desc = pass.renderTargetDesc;
            int w = desc.width, h = desc.height;
            if (capture == null)
            {
                Debug.Log($"[Motion] XR {w}x{h} {desc.graphicsFormat} {desc.dimension} slices={desc.volumeDepth} samples={desc.msaaSamples} async={SystemInfo.supportsAsyncGPUReadback}");
                if (desc.dimension != TextureDimension.Tex2DArray || desc.volumeDepth != 2 || desc.msaaSamples != 1 ||
                    !SystemInfo.supportsAsyncGPUReadback || File.Exists(Path.Combine(Application.persistentDataPath,"motion.bin")))
                {
                    EndCapture();
                    return;
                }
                desc.dimension = TextureDimension.Tex2D;
                desc.vrUsage = VRTextureUsage.None;
                desc.volumeDepth = 1;
                desc.depthBufferBits = 0;
                desc.height = 2*h;
                pair = new RenderTexture(desc);
                pair.Create();
                if (trace != null)
                {
                    desc.width = w/4;
                    desc.height = 2*(h/4);
                    preview = new RenderTexture(desc);
                    preview.Create();
                }
                else
                {
                    desc.height = 6*Band;
                    bands = new RenderTexture(desc);
                    bands.Create();
                }
                dump = new BinaryWriter(File.Open(Path.Combine(Application.persistentDataPath,"motion.bin"),FileMode.CreateNew));
                dump.Write(w);
                dump.Write(h);
                dump.Write(trace == null ? Band : -1);
                if (trace != null)
                    for (int eye = 0; eye < 2; eye++)
                    {
                        for (int i=0;i<4;i++) dump.Write(projections[eye][i]);
                        WritePose(Eye.Mirror(eyes[eye].position),Eye.Mirror(eyes[eye].rotation));
                    }
                capture = new CommandBuffer { name = "Read actual XR eye layers" };
                display.AddCommandBuffer(CameraEvent.AfterEverything,capture);
            }
            // Copy the actual submitted layers, never a second rendering of the scene.
            capture.Clear();
            int tick = motionTick, ticket = alvr.VideoTicket;
            bool full = tick % Cycle == 140 || tick % Cycle == 250;
            var target = full || trace != null ? pair : bands;
            for (int eye = 0; eye < 2; ++eye)
            {
                if (target == pair) capture.CopyTexture(pass.renderTarget,eye,0,0,0,w,h,target,0,0,0,eye*h);
                else for (int row = 0; row < 3; ++row)
                    capture.CopyTexture(pass.renderTarget,eye,0,0,(row+1)*h/4-Band/2,w,Band,
                        target,0,0,0,(eye*3+row)*Band);
            }
            if (!full && trace != null)
            {
                capture.Blit(pair,preview);
                target = preview;
            }
            float angle = yaw, x = lateral, now = Time.realtimeSinceStartup;
            Vector3 centre = translation.Position;
            Quaternion head = orientation;
            var source = alvr.Frame.left;
            bool depth = alvr.HasDepth;
            ++pendingReads;
            capture.RequestAsyncReadback(target,0,TextureFormat.RGBA32,request =>
            {
                --pendingReads;
                if (finished) return;
                if (request.hasError) { ++errors; return; }
                var pixels = request.GetData<byte>();
                dump.Write(tick);
                dump.Write(ticket);
                dump.Write((int)mode);
                dump.Write(depth ? 1 : 0);
                dump.Write(now);
                if (trace != null)
                {
                    WritePose(centre,head);
                    WritePose(Eye.Mirror(source.position)-StandingHeight,Eye.Mirror(source.rotation));
                }
                else
                {
                    dump.Write(angle);
                    dump.Write(x);
                    dump.Write(Eye.Mirror(source.rotation).eulerAngles.y);
                    dump.Write(source.position.x);
                }
                dump.Write(pixels.Length);
                if (buffer == null || buffer.Length < pixels.Length) buffer = new byte[pixels.Length];
                Unity.Collections.NativeArray<byte>.Copy(pixels,buffer,pixels.Length);
                dump.Write(buffer,0,pixels.Length);
                if (++saved % 180 == 0) Debug.Log($"[Motion] samples={saved} errors={errors}");
            });
        }

        void WritePose(Vector3 p, Quaternion q)
        {
            dump.Write(p.x);
            dump.Write(p.y);
            dump.Write(p.z);
            dump.Write(q.x);
            dump.Write(q.y);
            dump.Write(q.z);
            dump.Write(q.w);
        }

        void EndCapture()
        {
            if (finished) return;
            finished = true;
            if (capture != null)
            {
                display.RemoveCommandBuffer(CameraEvent.AfterEverything,capture);
                capture.Release();
            }
            dump?.Dispose();
            if (pair != null) Destroy(pair);
            if (bands != null) Destroy(bands);
            if (preview != null) Destroy(preview);
            Debug.Log($"[Motion] finished samples={saved} errors={errors} pending={pendingReads}");
        }
    }
}
#endif
