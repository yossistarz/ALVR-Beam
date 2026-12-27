Shader "AVTL/Stereo"
{
    Properties
    {
        _MainTex ("Decoded stereo", 2D) = "black" {}
        _BeamDepth ("Stereo inverse depth", 2D) = "black" {}
        _DepthLimits ("Maximum inverse depth per eye", Vector) = (4,4,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Background" }
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ AVTL_DEPTH_HD AVTL_FORWARD
            #pragma target 4.5 AVTL_FORWARD
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            sampler2D _BeamDepth;
            float4 _BeamDepth_TexelSize;
            float4 _DepthLeft, _DepthRight, _DepthLimits;
            float4 _DisplayLeft, _DisplayRight, _EncodedLeft, _EncodedRight;
            float4x4 _DeltaLeft, _DeltaRight;
            #if defined(AVTL_FORWARD)
            StructuredBuffer<uint> _Winners;
            float4 _ForwardSize;
            #endif
            struct Vertex
            {
                float4 position : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 position : SV_POSITION;
                float4 uv : TEXCOORD0;
                #if defined(AVTL_FORWARD)
                float2 target : TEXCOORD1;
                #endif
                UNITY_VERTEX_OUTPUT_STEREO
            };
            Output vert(Vertex v)
            {
                Output o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Output, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                #if defined(UNITY_STEREO_MULTIVIEW_ENABLED) || defined(UNITY_STEREO_INSTANCING_ENABLED)
                    float eye = unity_StereoEyeIndex;
                #else
                    float eye = step(0, mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).x);
                #endif
                float4 view = eye > .5 ? _DisplayRight : _DisplayLeft;
                float4 encoded = eye > .5 ? _EncodedRight : _EncodedLeft;
                float2 xy = v.position.xy;
                float3 ray = float3(lerp(view.xw, view.yz, xy * .5 + .5), 1);
                float3 p = eye > .5 ? mul((float3x3)_DeltaRight, ray) : mul((float3x3)_DeltaLeft, ray);
                // Interpolate homogeneous texture coordinates, then divide per fragment.
                o.uv = float4((p.xy - p.z * encoded.xw) / (encoded.yz - encoded.xw), p.z, eye);
                #if defined(AVTL_FORWARD)
                o.target = xy*.5 + .5;
                #endif
                o.position = float4(xy, 0, 1);
                return o;
            }
            #if defined(AVTL_FORWARD)
            uint projectedDepth(float2 target, float eye)
            {
                uint2 size = (uint2)_ForwardSize.xy;
                uint2 p = min((uint2)(target*size),size-1);
                uint stride = 2*size.x;
                uint index = p.y*stride + (uint)eye*size.x + p.x;
                uint hit = _Winners[index];
                if (hit != 0) return hit & 255u;
                // One-cell splat gaps only. Never read the other eye or propagate a repair.
                uint a = _Winners[index - (p.x > 0 ? 1u : 0u)];
                uint b = _Winners[index + (p.x+1 < size.x ? 1u : 0u)];
                uint c = _Winners[index - (p.y > 0 ? stride : 0u)];
                uint d = _Winners[index + (p.y+1 < size.y ? stride : 0u)];
                return max(max(a,b),max(c,d)) & 255u;
            }
            #else
            float inverseDepth(float2 uv, float eye)
            {
                // Depth rows are top-first. Clamp the lookup inside one eye.
                float2 dims = _BeamDepth_TexelSize.zw * float2(.5,1);
                float2 cell = clamp(floor(float2(uv.x,1-uv.y)*dims),0,dims-1);
                float depth = tex2Dlod(_BeamDepth,float4((cell + float2(dims.x*eye+.5,.5))*_BeamDepth_TexelSize.xy,0,0)).r * (255.0/64.0);
                #if defined(AVTL_DEPTH_HD)
                return depth;
                #else
                // No measured or neighbouring surface: use 1 / 2 m only here.
                return depth > 0 ? depth : .5;
                #endif
            }
            #if !defined(AVTL_DEPTH_HD)
            float surfaceDepth(float2 uv, float eye, float hit)
            {
                // Interpolate only adjacent 8-bit depth levels. Anchor the fit
                // in source space so it stays fixed as the head moves.
                const float2 tiles = float2(96,54);
                float2 f = frac(uv * tiles);
                float2 p = floor(uv * tiles) / tiles;
                float4 z = float4(
                    inverseDepth(p,eye),
                    inverseDepth(p+float2(1.0/tiles.x,0),eye),
                    inverseDepth(p+float2(0,1.0/tiles.y),eye),
                    inverseDepth(p+1.0/tiles,eye));
                z = lerp(z,hit,step(1.5/64,abs(z-hit)));
                return lerp(lerp(z.x,z.y,f.x),lerp(z.z,z.w,f.x),f.y);
            }
            #endif
            bool sourceUV(inout float2 uv, float2 offset, float eye)
            {
                // A destination ray can hit a foreground object even if the
                // unshifted pixel is empty. Look along the projected motion
                // from near to far and validate each hit in the source map.
                float nearest = eye > .5 ? _DepthLimits.y : _DepthLimits.x;
                #if !defined(AVTL_DEPTH_HD)
                nearest = max(.5,nearest);
                #endif
                float2 span = abs(offset) * _BeamDepth_TexelSize.zw * float2(.5,1);
                float cells = max(span.x,span.y);
                if (nearest * cells < .001) return true;
                int steps = (int)clamp(ceil(nearest * cells),1,8);
                float stepZ = nearest / steps;
                [loop] for (int k = 0; k <= steps; k++)
                {
                    float probe = (steps-k) * stepZ;
                    float d = inverseDepth(uv + offset * probe,eye);
                    #if defined(AVTL_DEPTH_HD)
                    if (d == 0)
                    {
                        if (k == steps) return true;
                        continue;
                    }
                    #endif
                    if (abs(probe-d) > stepZ) continue;
                    float hit = inverseDepth(uv + offset * d,eye);
                    if (hit > 0 && abs(hit-d) <= max(1.0/64,.25/cells) && abs(hit-d) < .25 * max(hit,d))
                    {
                        #if !defined(AVTL_DEPTH_HD)
                        float travel = max(abs(offset.x),abs(offset.y));
                        if (travel > .005)
                        {
                            float2 surface = uv + offset * ((d+hit)*.5);
                            float fitted = surfaceDepth(surface,eye,hit);
                            hit = lerp(hit,fitted,saturate((travel-.005)*50));
                        }
                        #endif
                        uv += offset * hit;
                        return true;
                    }
                }
                // Disocclusion: sampling the unshifted UV here draws a
                // second copy of the foreground at its old position.
                return false;
            }
            #endif
            fixed4 frag(Output i) : SV_Target
            {
                float2 uv = i.uv.xy / max(i.uv.z, .0001);
                if (i.uv.z <= 0) return fixed4(0,0,0,1);
                float4 motion = i.uv.w > .5 ? _DepthRight : _DepthLeft;
                if (motion.w > .5)
                {
                    float2 offset = motion.xy - uv * motion.z;
                    #if defined(AVTL_FORWARD)
                    uint code = projectedDepth(i.target,i.uv.w);
                    if (code == 0) return fixed4(0,0,0,1);
                    // Interpolate colour on the winning source plane, not on the coarser depth grid.
                    uv += offset * (code/64.0);
                    #else
                    if (any(uv < 0) || any(uv > 1) || !sourceUV(uv,offset,i.uv.w)) return fixed4(0,0,0,1);
                    #endif
                }
                if (any(uv < 0) || any(uv > 1)) return fixed4(0,0,0,1);
                // Do not bilinearly sample the other eye at the stereo seam.
                uv.x = (clamp(uv.x,_MainTex_TexelSize.x,1-_MainTex_TexelSize.x) + i.uv.w) * .5;
                // A neighbouring fragment may sample a different surface.
                // Its UV is not a valid filter footprint for this pixel.
                return tex2Dlod(_MainTex, float4(uv,0,0));
            }
            ENDCG
        }
    }
}
