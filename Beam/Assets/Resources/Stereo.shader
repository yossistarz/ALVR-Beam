Shader "AVTL/Stereo"
{
    Properties { _MainTex ("Decoded stereo", 2D) = "black" {} }
    SubShader
    {
        Tags { "Queue"="Background" }
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _DisplayLeft, _DisplayRight, _EncodedLeft, _EncodedRight;
            float4x4 _DeltaLeft, _DeltaRight;
            struct Vertex
            {
                float4 position : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Output
            {
                float4 position : SV_POSITION;
                float4 uv : TEXCOORD0;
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
                o.position = float4(xy, 0, 1);
                return o;
            }
            fixed4 frag(Output i) : SV_Target
            {
                float2 uv = i.uv.xy / max(i.uv.z, .0001);
                if (i.uv.z <= 0 || any(uv < 0) || any(uv > 1)) return fixed4(0,0,0,1);
                uv.x = (uv.x + i.uv.w) * .5;
                return tex2D(_MainTex, uv);
            }
            ENDCG
        }
    }
}
