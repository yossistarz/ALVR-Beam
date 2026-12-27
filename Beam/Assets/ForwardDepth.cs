#if AVTL_FORWARD || UNITY_EDITOR
using System;
using UnityEngine;

namespace Avtl
{
    public sealed class ForwardDepth : IDisposable
    {
        readonly ComputeShader shader;
        readonly int clear, project;
        ComputeBuffer winners;

        public ForwardDepth()
        {
            shader = Resources.Load<ComputeShader>("ForwardDepth");
            if (shader == null || !SystemInfo.supportsComputeShaders || SystemInfo.maxComputeBufferInputsFragment < 1)
                return;
            clear = shader.FindKernel("Clear");
            project = shader.FindKernel("Project");
            Supported = shader.IsSupported(clear) && shader.IsSupported(project);
        }

        public bool Supported { get; }

        public void Project(Material material, Texture depth, StereoFrame frame, Eye[] eyes,
            Vector4[] projections, Quaternion head, Vector3 center, IntPtr marker = default)
        {
            int width = depth.width/2, height = depth.height;
            int count = 2*width*height;
            if (winners == null || winners.count < count)
            {
                winners?.Release();
                winners = new ComputeBuffer(Math.Max(count,material.mainTexture.width*material.mainTexture.height),4);
            }
            shader.SetInt("_Width",width);
            shader.SetInt("_Height",height);
            SetEye(0,frame.left,eyes[0],projections[0],head,center);
            SetEye(1,frame.right,eyes[1],projections[1],head,center);
            shader.SetBuffer(clear,"_Winners",winners);
            shader.SetBuffer(project,"_Winners",winners);
            shader.SetTexture(project,"_SourceDepth",depth);
            int x = (2*width+7)/8, y = (height+7)/8;
            if (marker != IntPtr.Zero) GL.IssuePluginEvent(marker,2);
            shader.Dispatch(clear,x,y,1);
            if (marker != IntPtr.Zero)
            {
                GL.IssuePluginEvent(marker,3);
                GL.IssuePluginEvent(marker,4);
            }
            shader.Dispatch(project,x,y,1);
            if (marker != IntPtr.Zero) GL.IssuePluginEvent(marker,5);
            material.SetBuffer("_Winners",winners);
            material.SetVector("_ForwardSize",new Vector4(width,height,0,0));
        }

        void SetEye(int eye, Eye source, Eye calibration, Vector4 projection, Quaternion head, Vector3 center)
        {
            var inverse = Quaternion.Inverse(head * Eye.Mirror(calibration.rotation));
            var shift = Eye.Mirror(source.position) - (center + head * Eye.Mirror(calibration.position));
            var transform = Matrix4x4.TRS(inverse * shift,inverse * Eye.Mirror(source.rotation),Vector3.one);
            shader.SetMatrix(eye == 0 ? "_ToCurrent0" : "_ToCurrent1",transform);
            shader.SetVector(eye == 0 ? "_SourceFov0" : "_SourceFov1",source.Tangents());
            shader.SetVector(eye == 0 ? "_TargetFov0" : "_TargetFov1",projection);
        }

        public void Dispose()
        {
            winners?.Release();
            winners = null;
        }
    }
}
#endif
