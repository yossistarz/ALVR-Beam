using System.Collections.Generic;
using UnityEngine;

namespace Avtl
{
    // Local geometry shares the eye cameras, not the delayed PC video.
    public sealed class InputOverlay
    {
        readonly Mesh mesh = new Mesh { name = "Beam and hands" };
        readonly Material material = new Material(Resources.Load<Shader>("InputOverlay"));
        readonly MeshRenderer renderer;
        readonly List<Vector3> vertices = new List<Vector3>(480);
        readonly List<Color32> colors = new List<Color32>(480);
        readonly List<int> triangles = new List<int>(860);
        static readonly Color32 Active = new Color32(255, 132, 57, 255);
        static readonly Color32 White = new Color32(248, 253, 255, 255);
        static readonly Color32 Contour = new Color32(207, 233, 255, 62);
        static readonly int[] FingerRoots = {2, 6, 11, 16, 21};

        public InputOverlay(Transform camera)
        {
            var obj = new GameObject("Local controller feedback", typeof(MeshFilter), typeof(MeshRenderer));
            obj.transform.SetParent(camera, false);
            mesh.MarkDynamic();
            obj.GetComponent<MeshFilter>().sharedMesh = mesh;
            renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.enabled = false;
        }

        public void Update(BeamInput input, Vector3 center, Quaternion rotation, bool showTargets = true)
        {
            vertices.Clear();
            colors.Clear();
            triangles.Clear();
            var inverse = Quaternion.Inverse(rotation);
            if (input.Calibration != null)
            {
                if (!input.Calibration.Done)
                {
                    var target = inverse * (input.Calibration.Target - center);
                    float r = target.z * .018f;
                    Disc(target, r, Active);
                    Disc(target, r * .73f, new Color32(15,16,22,255));
                    Disc(target, r * .24f, White);
                }
            }
            else if (showTargets && !input.Hands && input.RightAim != null)
            {
                var tip = inverse * (input.BeamRay.rotation * Vector3.forward) * 2f;
                Disc(tip, input.Pressed(1) ? .016f : .009f, input.Pressed(1) ? Active : White);
            }
            else if (input.Hands)
            {
                for (int side = 0; side < 2; side++)
                {
                    var joints = side == 0 ? input.Left : input.Right;
                    if (joints == null) continue;
                    Outline(joints, center, inverse);
                    if (!showTargets) continue;
                    var ray = input.HandRay(side);
                    var start = inverse * (ray.position - center);
                    var direction = inverse * (ray.rotation * Vector3.forward);
                    if (direction.z <= .001f || start.z >= input.DotDepth) continue;
                    var tip = start + direction * ((input.DotDepth - start.z) / direction.z);
                    Disc(tip, tip.z * (input.Pressed(side) ? .008f : .0045f), input.Pressed(side) ? Active : White);
                }
            }
            renderer.enabled = vertices.Count != 0;
            if (!renderer.enabled) return;
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
        }

        void Outline(DevicePose[] joints, Vector3 center, Quaternion inverse)
        {
            Vector3 Local(int index) => inverse * (Eye.Mirror(joints[index].position) - center);
            var wrist = Local(1);
            foreach (int root in FingerRoots)
            {
                int end = root + (root == 2 ? 3 : 4);
                int start = root == 2 ? root : root + 1;
                var a = Local(start);
                var edge = Vector3.Cross(Local(start + 1) - a, Vector3.forward).normalized * .009f;
                if (root == 2 || root == 21) Stroke(wrist, a, .0006f, Contour);
                for (int j = start + 1; j <= end; j++)
                {
                    var b = Local(j);
                    var next = Vector3.Cross(b - a, Vector3.forward).normalized * (j == end ? .005f : .008f);
                    Stroke(a + edge, b + next, .00055f, Contour);
                    Stroke(a - edge, b - next, .00055f, Contour);
                    if (j == end) Stroke(b + next, b - next, .00055f, Contour);
                    edge = next;
                    a = b;
                }
            }
        }

        void Vertex(Vector3 p, Color32 c)
        {
            vertices.Add(p);
            colors.Add(c);
        }

        void Stroke(Vector3 a, Vector3 b, float radius, Color32 color)
        {
            var width = Vector3.Cross(b - a, Vector3.forward).normalized * radius;
            int first = vertices.Count;
            Vertex(a - width, color);
            Vertex(a + width, color);
            Vertex(b - width, color);
            Vertex(b + width, color);
            triangles.Add(first); triangles.Add(first + 1); triangles.Add(first + 2);
            triangles.Add(first + 2); triangles.Add(first + 1); triangles.Add(first + 3);
        }

        void Disc(Vector3 p, float radius, Color32 color)
        {
            int first = vertices.Count;
            Vertex(p, color);
            for (int i = 0; i < 12; i++)
            {
                float angle = i * Mathf.PI / 6;
                Vertex(p + radius * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0), color);
                triangles.Add(first);
                triangles.Add(first + 1 + i);
                triangles.Add(first + 1 + (i + 1) % 12);
            }
        }

        public void Hide() => renderer.enabled = false;
        public void Dispose()
        {
            if (!Application.isPlaying)
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
                return;
            }
            Object.Destroy(mesh);
            Object.Destroy(material);
        }
    }
}
