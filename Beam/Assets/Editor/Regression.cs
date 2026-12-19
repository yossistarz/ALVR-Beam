using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace Avtl
{
    public static class Regression
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("AVTL regression: " + reason);
        }

        static void CheckBeam()
        {
            var edges = new List<int>();
            var controls = new BeamInput((side, value) =>
            {
                Require(side == 1, "Beam pointer emitted a left trigger");
                edges.Add(value);
            });
            var panel = new PhonePanel(null, null, null, null, null, new OverlayState());
            panel.SetInput(controls);
            panel.UpdateConnection("Test", Tracking.Position, true, true, false, "test", "test", "Streaming", null);
            var canvas = GameObject.Find("Beam Pro");
            var events = GameObject.Find("Touch");
            try
            {
                var pad = canvas.GetComponentInChildren<EventTrigger>();
                Require(pad, "No tap target on the streaming panel");
                var pointer = new PointerEventData(events.GetComponent<EventSystem>());
                var basis = Quaternion.Euler(16, 10, -3);
                controls.ReplayPointer(basis, 0);
                ExecuteEvents.Execute(pad.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(pad.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                float start = Time.realtimeSinceStartup;
                controls.ReplayPointer(basis, start + .025f);
                Require(edges.Count == 1 && edges[0] == 1, "Fast tap disappeared between two driver polls");
                controls.ReplayPointer(basis, start + .5f);
                Require(edges.Count == 2 && edges[1] == 0, "Tap did not release exactly once");
                controls.Touch(true);
                panel.SetBackground(true);
                Require(!controls.Pressed(1), "A Beam press survived phone backgrounding");
                panel.SetBackground(false);
                using var file = new StreamWriter("../Build/DeviceTests/rays.txt");
                foreach (bool low in new[] {false, true})
                foreach (var point in new[] {Vector2.zero, new Vector2(.23f, -.1f), new Vector2(-.21f, .14f),
                    new Vector2(.42f, .22f), new Vector2(-.42f, -.22f)})
                {
                    controls.LowPointer = low;
                    var direction = Quaternion.LookRotation(new Vector3(point.x, point.y, 1));
                    controls.ReplayPointer(basis * direction, start + 1);
                    var grip = controls.RightAim[0];
                    var matrix = Matrix4x4.TRS(grip.position, grip.rotation, Vector3.one);
                    file.Write(FormattableString.Invariant($"1 {(low ? 1 : 0)} {point.x:R} {point.y:R}"));
                    for (int i = 0; i < 3; i++)
                        for (int j = 0; j < 4; j++)
                            file.Write(" " + matrix[i,j].ToString("R", CultureInfo.InvariantCulture));
                    file.WriteLine();
                }
                foreach (bool right in new[] {false, true})
                {
                    var head = new Vector3(.4f, 1.6f, -.6f);
                    for (int yaw = -180; yaw <= 180; yaw += 10)
                    {
                        var aim = basis * Quaternion.Euler(0, yaw, 0);
                        var pose = DevicePose.BeamPointer(aim, basis, head, right, false);
                        var grip = Eye.Mirror(pose.position + pose.rotation * Vector3.back * .11f);
                        // The installed Touch components fit inside a 20 cm sphere about the grip.
                        Require(Vector3.Dot(grip - head, basis * Vector3.forward) < -.20f,
                            $"Controller could enter the eye frustum at {yaw} degrees");
                        pose = DevicePose.BeamPointer(aim, basis, head, right, true);
                        grip = Eye.Mirror(pose.position + pose.rotation * Vector3.back * .11f);
                        var local = Quaternion.Inverse(basis) * (grip - head);
                        Require(local.y + .20f < -.25f * Mathf.Max(0, local.z + .20f),
                            $"Low controller could enter the eye frustum at {yaw} degrees");
                    }
                }
                Debug.Log("AVTL TEST: Beam UI quick-tap press/release and grip replay passed");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
                UnityEngine.Object.DestroyImmediate(events);
            }
        }

        static void CheckHandAim(BeamInput input, int side, Vector3 head, Quaternion rotation)
        {
            var joints = side == 0 ? input.Left : input.Right;
            var ray = input.HandRay(side);
            float sign = side == 0 ? 1 : -1;
            var root = joints[0];
            // Reapply the server's XYZ hand offset in OpenVR coordinates.
            var q = root.rotation * Quaternion.AngleAxis(-45 * sign, Vector3.up) *
                Quaternion.AngleAxis(-90 * sign, Vector3.forward);
            var p = root.position + q * new Vector3(.04f * sign, -.02f, -.13f);
            Require(Vector3.Distance(ray.position, head + rotation * Vector3.forward * .56f) < .0001f &&
                Vector3.Distance(Eye.Mirror(p), ray.position) < .0001f &&
                Vector3.Dot(Eye.Mirror(q * Vector3.back), rotation * Vector3.forward) > .9999f &&
                Vector3.Dot(ray.rotation * Vector3.forward, rotation * Vector3.forward) > .9999f,
                $"Hand {side} SteamVR and local aim must follow both fingers, not the sideways palm");
        }

        static void CheckHands(Camera camera, Texture2D readback)
        {
            var edges = new List<int>();
            var input = new BeamInput((hand, state) => edges.Add(hand*2 + state));
            var overlay = new InputOverlay(camera.transform);
            camera.transform.position = Vector3.zero;
            camera.fieldOfView = 38;
            camera.nearClipPlane = .05f;
            input.ReplayPointer(Quaternion.identity, 0);
            overlay.Update(input, Vector3.zero, Quaternion.identity);
            camera.Render();
            RenderTexture.active = camera.targetTexture;
            readback.ReadPixels(new Rect(0, 0, readback.width, readback.height), 0, 0, false);
            int dot = 0;
            for (int y = 0; y < readback.height; y++)
                for (int x = 0; x < readback.width; x++)
                {
                    if (readback.GetPixel(x, y).b < .1f) continue;
                    Require(Mathf.Abs(x - readback.width/2) <= 3 && Mathf.Abs(y - readback.height/2) <= 3,
                        "Beam pointer drew a line outside its dot");
                    dot++;
                }
            Require(dot > 0, "Beam cursor is missing");
            overlay.Hide();
            Require(!camera.GetComponentInChildren<MeshRenderer>().enabled && input.RightAim != null,
                "Hiding local cues must not stop the controller");
            foreach (int side in new[] {0, 1})
            {
                edges.Clear();
                input.ReplaySide = side;
                input.ReplayTracked = true;
                input.PinchReplay = false;
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                Require(input.LeftAim == null && input.RightAim == null, "Hands created a Touch controller");
                var joints = side == 0 ? input.Left : input.Right;
                Require(joints.Length == 26 && Mathf.Abs(joints[1].position.y + .095f) < .0001f,
                    "Incorrect OpenXR wrist position");
                CheckHandAim(input, side, Vector3.zero, Quaternion.identity);
                overlay.Update(input, Vector3.zero, Quaternion.identity);
                camera.Render();
                RenderTexture.active = camera.targetTexture;
                readback.ReadPixels(new Rect(0, 0, readback.width, readback.height), 0, 0, false);
                int outline = 0, cursor = 0, fill = 0;
                for (int y = 0; y < readback.height; y++)
                    for (int x = 0; x < readback.width; x++)
                    {
                        var color = readback.GetPixel(x, y);
                        bool atTarget = Mathf.Abs(x-readback.width/2) <= 3 && Mathf.Abs(y-readback.height/2) <= 3;
                        if (atTarget && color.r > .6f) cursor++;
                        if (!atTarget && color.b > .05f) outline++;
                        if (!atTarget && color.b > .6f) fill++;
                    }
                Require(cursor > 0 && outline > 5 && outline < readback.width*readback.height*.05f && fill < 15,
                    $"Hand {side} cursor={cursor} outline={outline} opaque={fill}");
                input.PinchReplay = true;
                var head = new Vector3(.1f, 1.6f, -.1f);
                var orientation = Quaternion.Euler(18, -31, 8);
                input.ReplayHands(head, orientation);
                CheckHandAim(input, side, head, orientation);
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                input.ReplayTracked = false;
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                Require(edges.Count == 2 && edges[0] == side*2+1 && edges[1] == side*2,
                    "Pinch must select once and release on loss");
                overlay.Update(input, Vector3.zero, Quaternion.identity);
                Require(!camera.GetComponentInChildren<MeshRenderer>().enabled, "Lost hand left a ghost");
            }
            overlay.Dispose();
            Debug.Log("AVTL TEST: Two hand replays, independent pinch, loss, outline and cursor passed");
        }

        public static void Run()
        {
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "GPU required (do not use -nographics)");
            Require(Marshal.SizeOf<StereoFrame>() == 88 && Marshal.OffsetOf<StereoFrame>("right").ToInt32() == 44,
                "ALVR stereo ABI mismatch");
            Directory.CreateDirectory("../Build/DeviceTests");
            CheckBeam();
            var scene = EditorSceneManager.NewPreviewScene();
            var camera = new GameObject("Measurement camera").AddComponent<Camera>();
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(camera.gameObject, scene);
            camera.scene = scene;
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowHDR = false;
            var target = new RenderTexture(128, 72, 16, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            var readback = new Texture2D(128, 72, TextureFormat.RGB24, false);
            var test = new Texture2D(256, 72, TextureFormat.RGBA32, false);
            var shader = Resources.Load<Shader>("Stereo");
            Require(shader && shader.isSupported, "Stereo shader unavailable");
            var mat = new Material(shader) { mainTexture = test };
            var screen = new GameObject("Stereo surface", typeof(MeshFilter), typeof(MeshRenderer));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(screen, scene);
            var mesh = new Mesh
            {
                vertices = new[] {new Vector3(-1, -1, 1), new Vector3(3, -1, 1), new Vector3(-1, 3, 1)},
                triangles = new[] {0, 1, 2}
            };
            screen.GetComponent<MeshFilter>().sharedMesh = mesh;
            screen.GetComponent<MeshRenderer>().sharedMaterial = mat;
            try
            {
                var pixels = new Color32[256 * 72];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = i % 256 < 128 ? new Color32(20, 92, 215, 255) : new Color32(215, 92, 20, 255);
                test.SetPixels32(pixels);
                test.Apply();
                var projection = new Vector4(-.4f, .4f, .225f, -.225f);
                var left = new Eye {rotation = Quaternion.identity, position = Vector3.left * .032f};
                var right = new Eye {rotation = Quaternion.identity, position = Vector3.right * .032f};
                for (int i = 0; i < 4; i++) left.angles[i] = right.angles[i] = Mathf.Atan(projection[i]*1.1f);
                var poll = new FramePoll();
                int lateReads = 0;
                int Late(IntPtr _, out StereoFrame result)
                {
                    lateReads++;
                    result = new StereoFrame { left = left, right = right };
                    return 23;
                }
                int Empty(IntPtr _, out StereoFrame result) { result = default; return 0; }
                poll.Begin(1,FrameTiming.Retry,IntPtr.Zero,Empty);
                Require(poll.BeforeRender(1,IntPtr.Zero,Late) == 23 && poll.Current.left.position == left.position,
                    "Frame decoded between Update and render was lost");
                poll.BeforeRender(1,IntPtr.Zero,Late);
                poll.Begin(2,FrameTiming.Retry,IntPtr.Zero,Late);
                poll.BeforeRender(2,IntPtr.Zero,Late);
                poll.Begin(3,FrameTiming.Retry,IntPtr.Zero,Empty);
                poll.BeforeRender(4,IntPtr.Zero,Late);
                poll.Begin(5,FrameTiming.Retry,IntPtr.Zero,Empty);
                poll.BeforeRender(5,IntPtr.Zero,Empty);
                Require(lateReads == 2 && poll.LateChecks == 2 && poll.LateFrames == 1 &&
                    poll.Current.right.position == right.position, "Duplicate ticket or lost metadata on late poll");
                int newest = 24, reads = 0;
                int Latest(IntPtr _, out StereoFrame result)
                {
                    reads++;
                    result = new StereoFrame { left = left, right = right };
                    result.left.position.z = result.right.position.z = newest;
                    return newest;
                }
                Require(poll.Begin(6,FrameTiming.Latest,IntPtr.Zero,Latest) == 0 && reads == 0,
                    "First motion latched the stale image in Update");
                newest = 25;
                Require(poll.BeforeRender(6,IntPtr.Zero,Latest) == 25 && poll.Current.left.position.z == 25 &&
                    poll.Current.right.position.z == 25 && poll.BeforeRender(6,IntPtr.Zero,Latest) == 0 && reads == 1,
                    "First motion must submit only the newest stereo pair");
                poll.Begin(7,FrameTiming.Latest,IntPtr.Zero,Latest);
                Require(poll.BeforeRender(7,IntPtr.Zero,Empty) == 0 && poll.Current.right.position.z == 25,
                    "Busy renderer must preserve the previous image");
                poll.Begin(8,FrameTiming.Normal,IntPtr.Zero,Empty);
                Require(poll.BeforeRender(8,IntPtr.Zero,Latest) == 0 && reads == 1,
                    "Fast response off unexpectedly polled at render time");
                var shown = new StereoFrame();
                int held = 0;
                for (int frame = 0; frame < 120; frame++)
                {
                    var mode = (WarpMode)(frame / 40);
                    int Decode(IntPtr _, out StereoFrame result)
                    {
                        result = default;
                        if (frame % 5 != 0) return 0;
                        result = new StereoFrame { left = left, right = right };
                        return frame + 1;
                    }

                    if (shown.Acquire(IntPtr.Zero, Decode) == 0) held++;
                    var rotation = Quaternion.Euler(Mathf.Sin(frame * .1f), Mathf.Cos(frame * .2f), 0);
                    var center = new Vector3(.02f, .01f, .015f);
                    shown.left.Bind(mat, 0, left, projection, rotation, center, mode);
                    shown.right.Bind(mat, 1, right, projection, rotation, center, mode);
                    for (int eye = 0; eye < 2; eye++)
                    {
                        camera.transform.position = eye == 0 ? left.position : right.position;
                        camera.Render();
                        RenderTexture.active = target;
                        readback.ReadPixels(new Rect(0, 0, 128, 72), 0, 0, false);
                        // ReadPixels populates the CPU buffer directly. Check a grid, not just a central pixel.
                        for (int y = 8; y < 72; y += 14)
                            for (int x = 8; x < 128; x += 16)
                            {
                                var pixel = readback.GetPixel(x, y);
                                Require((eye == 0 ? pixel.b - pixel.r : pixel.r - pixel.b) > .4f,
                                    $"{mode}, frame {frame}, eye {eye}, blank/wrong pixel at ({x},{y}): {pixel}");
                            }
                    }
                }
                Debug.Log($"AVTL TEST: GPU passed 240 eye renders, {held} empty polls, all warp modes");
                screen.SetActive(false);
                var handTarget = new RenderTexture(512, 288, 16, RenderTextureFormat.ARGB32);
                var handPixels = new Texture2D(512, 288, TextureFormat.RGB24, false);
                try
                {
                    camera.targetTexture = handTarget;
                    CheckHands(camera, handPixels);
                }
                finally
                {
                    RenderTexture.active = null;
                    camera.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(handTarget);
                    UnityEngine.Object.DestroyImmediate(handPixels);
                }
            }
            finally
            {
                RenderTexture.active = null;
                EditorSceneManager.ClosePreviewScene(scene);
                foreach (var item in new UnityEngine.Object[] {target, readback, test, mat, mesh})
                    UnityEngine.Object.DestroyImmediate(item);
            }
        }
    }
}
