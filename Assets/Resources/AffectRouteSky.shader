Shader "Moon Coast/Route Sky"
{
    Properties { _Valence ("Route valence", Range(-1,1)) = 0 _Forest ("Woodland", Float) = 0 }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float _Valence, _Forest, _ListeningSite;
            struct Input { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos : SV_POSITION; float3 direction : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Input v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(Varyings,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex); o.direction = v.vertex.xyz; return o;
            }
            float hash21(float2 p) { return frac(sin(dot(p,float2(127.1,311.7)))*43758.55); }
            fixed4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.direction);
                float v = smoothstep(-1,1,_Valence);
                bool forest=_Forest>.5, town=_ListeningSite>1.5;
                float3 haze=forest?float3(.91,.81,.57):town?float3(.96,.67,.54):float3(.87,.62,.60);
                float3 middle=forest?float3(.64,.78,.70):town?float3(.55,.51,.66):float3(.49,.57,.73);
                float3 high=forest?float3(.29,.56,.56):town?float3(.26,.28,.46):float3(.16,.24,.45);
                float y=max(0,d.y);
                float3 col=lerp(haze,middle,smoothstep(.005,.30,y));
                col=lerp(col,high,smoothstep(.13,.76,y));
                col*=lerp(float3(.78,.86,1),float3(1.06,1.02,.92),v);
                // A spherical cloud sheet keeps stationary, long-edged cloud banks continuous through a head turn.
                float2 cloud=d.xz/max(.13,d.y+.13);
                float bands=sin(cloud.y*4.7+cloud.x*.80+.49*sin(cloud.x*2.3));
                float islands=.49*sin(cloud.x*1.61+cloud.y*.41)+.30*sin(cloud.y*2.15-cloud.x*2.6)+.21*sin(6.1*cloud.x+.53*cloud.y);
                float rim=bands+.65*islands;
                float cloudAlpha=smoothstep(.53,.65,rim)*smoothstep(-.19,.55,islands)*smoothstep(.04,.16,y)*(1-smoothstep(.47,.76,y));
                col=lerp(col,lerp(haze,middle,.27)*float3(1.04,.99,.98),cloudAlpha*.50);
                float3 luminary=normalize(forest?float3(-.5,.42,1):town?float3(-.66,.36,1):float3(.39,.37,1));
                float radius=length(d-luminary);
                float disc=1-smoothstep(.032,.0335,radius);
                float3 light=lerp(float3(.89,.87,.80),float3(1,.92,.72),v);
                col=lerp(col,light,.27*exp(-radius*9)+disc*.73);
                float2 sky=float2(atan2(d.x,d.z)*81,d.y*94);
                float2 cell=floor(sky);
                float2 pt=.2+.6*float2(hash21(cell+2.6),hash21(cell+17.4));
                float stars=(1-smoothstep(.018,.095,length(frac(sky)-pt)))*step(.967,hash21(cell));
                col+=stars*smoothstep(.18,.42,d.y)*(1-disc)*(1-.95*_Forest)*.24;
                if(forest){
                    float a=atan2(d.x,d.z);
                    float ridge=.045+.038*sin(4*a+.6)+.024*sin(9*a+1.8)+.009*sin(21*a);
                    float nearRidge=.018+.023*sin(5*a+1.7)+.014*sin(13*a+.1)+.006*sin(27*a);
                    col=lerp(col,lerp(float3(.47,.65,.64),float3(.62,.70,.61),v),1-smoothstep(ridge-.001,ridge+.001,d.y));
                    col=lerp(col,lerp(float3(.35,.56,.54),float3(.46,.62,.53),v),1-smoothstep(nearRidge-.001,nearRidge+.001,d.y));
                }
                #ifndef UNITY_COLORSPACE_GAMMA
                col=GammaToLinearSpace(col);
                #endif
                return float4(col,1);
            }
            ENDCG
        }
    }
}
