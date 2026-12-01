Shader "Affect Route/Passing footfall"
{
    Properties { _Pose ("Opacity, seconds, phase", Vector) = (1,0,0,0) }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Cull Off ZWrite Off
            Blend DstColor Zero
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float4 _Pose;
            struct Input { float4 vertex:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varying { float4 pos:SV_POSITION; float2 ground:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varying vert(Input v)
            {
                Varying o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Varying,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos=UnityObjectToClipPos(v.vertex);
                o.ground=v.vertex.xz;
                return o;
            }
            float ellipse(float2 delta,float2 radii)
            {
                float2 d=delta/radii;
                return exp2(-2.3*dot(d,d));
            }
            half4 frag(Varying i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float gait=sin(6.8*_Pose.y);
                float depth=0;
                for(int leg=-1;leg<=1;leg+=2)
                {
                    float2 foot=float2(.108*leg,.30*leg*gait);
                    float2 delta=i.ground-foot;
                    float contact=saturate(.54+.67*leg*gait);
                    depth+=.32*contact*ellipse(delta,float2(.11,.23));
                    float2 across=float2(dot(delta,float2(.94,.34)),dot(delta,float2(-.34,.94)));
                    depth+=.16*ellipse(across-float2(.44,0),float2(.65,.14));
                }
                depth+=.12*ellipse(i.ground-float2(.90,.23),float2(.46,.31));
                float transmission=1-_Pose.x*min(.48,depth);
                return half4(transmission,transmission,transmission,1);
            }
            ENDCG
        }
    }
}
