Shader "Moon Coast/Envelope Water"
{
    Properties { _Cue ("Valence, arousal, sound, vibration", Vector)=(0,.5,0,0) _Elapsed ("Playback seconds",Float)=0 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float4 _Cue;
            float _Elapsed;
            struct Input { float4 vertex:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos:SV_POSITION; float3 world:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            float3 waves(float2 p)
            {
                // Height followed by its x/z derivatives. Audio moves the swell; vibration adds shorter crests.
                float2 k1=float2(.41,.89), k2=float2(-1.27,.55), k3=float2(2.69,1.65);
                float3 phase=float3(dot(p,k1)-_Elapsed*1.22, dot(p,k2)-_Elapsed*.92+.7, dot(p,k3)-_Elapsed*2.05);
                float3 amp=float3(.035+.21*_Cue.z,.020+.065*_Cue.z,.010+.06*_Cue.w)*lerp(.72,1.22,_Cue.y);
                float3 slope=amp*cos(phase);
                float edge=smoothstep(2.15,5,length(p)); // retain level water around the seated platform
                return edge*float3(dot(amp,sin(phase)),dot(slope,float3(k1.x,k2.x,k3.x)),dot(slope,float3(k1.y,k2.y,k3.y)));
            }
            Varyings vert(Input v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(Varyings,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.world.y+=waves(o.world.xz).x;
                o.pos=mul(UNITY_MATRIX_VP,float4(o.world,1)); return o;
            }
            fixed4 frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 p=i.world.xz;
                float3 w=waves(p);
                float2 micro=float2(sin(p.x*3.8+p.y*2.1-_Elapsed*1.15),sin(p.x*2.6-p.y*3.3+_Elapsed*1.56));
                float3 n=normalize(float3(-w.y+.034*micro.x,1,-w.z+.029*micro.y));
                float3 eye=normalize(_WorldSpaceCameraPos-i.world);
                float3 moon=normalize(float3(.51,.42,.95));
                float fr=pow(1-saturate(dot(n,eye)),3);
                float v=smoothstep(-1,1,_Cue.x);
                float3 deep=lerp(float3(.011,.025,.061),float3(.014,.075,.087),v);
                float3 horizon=lerp(float3(.075,.12,.19),float3(.18,.23,.24),v);
                float3 col=lerp(deep,horizon,.23+.58*fr);
                float3 light=lerp(float3(.43,.61,.88),float3(.94,.72,.45),v);
                float sheen=pow(saturate(dot(n,normalize(moon+eye))),80);
                col+=light*(sheen*.62+max(0,w.x+.30*w.z)*.21);
                float breakLine=smoothstep(.062,.19,w.x)*(.5+.5*sin(5.3*p.x-2.1*p.y+_Elapsed));
                col+=float3(.10,.15,.17)*breakLine*exp(-length(p)*.028);
                return float4(col,1);
            }
            ENDCG
        }
    }
}
