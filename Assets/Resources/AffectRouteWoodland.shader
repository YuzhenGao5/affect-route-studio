Shader "Moon Coast/Envelope Woodland"
{
    Properties { _Cue ("Valence, arousal, sound, vibration", Vector)=(0,.5,0,0) _Elapsed ("Playback seconds",Float)=0 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            float4 _Cue;
            float _Elapsed;
            struct Input { float4 vertex:POSITION; float3 normal:NORMAL; float4 color:COLOR; float2 wind:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos:SV_POSITION; float3 color:TEXCOORD0; float3 world:TEXCOORD1; UNITY_FOG_COORDS(2) UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Input v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(Varyings,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p=mul(unity_ObjectToWorld,v.vertex).xyz;
                float bend=v.wind.x, phase=v.wind.y;
                float t=_Elapsed;
                float gust=(.055+.62*_Cue.z+.19*_Cue.w)*(.72+.4*_Cue.y);
                p.x+=bend*gust*(.8*sin(.93*t+phase)+.34*sin(1.68*t+phase*.61));
                p.z+=bend*gust*.46*cos(1.21*t+phase);
                p.y+=bend*.10*_Cue.w*sin(2.4*t+phase);
                float shade=.58+.53*saturate(dot(UnityObjectToWorldNormal(v.normal),normalize(float3(-.58,.73,.23))));
                float warmth=smoothstep(-1,1,_Cue.x);
                o.color=v.color.rgb*shade*lerp(float3(.58,.78,1.03),float3(1.22,1.08,.78),warmth);
                o.world=p; o.pos=mul(UNITY_MATRIX_VP,float4(p,1));
                UNITY_TRANSFER_FOG(o,o.pos); return o;
            }
            fixed4 frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float grain=.94+.06*sin(i.world.x*7+sin(i.world.z*4)*2.8);
                fixed4 col=fixed4(i.color*grain,1);
                UNITY_APPLY_FOG(i.fogCoord,col);
                return col;
            }
            ENDCG
        }
    }
}
