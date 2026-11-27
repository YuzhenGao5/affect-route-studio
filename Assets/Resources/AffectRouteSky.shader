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
            float _Valence, _Forest;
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
                float3 coastTop = lerp(float3(.012,.019,.072),float3(.020,.090,.150),v);
                float3 coastHaze = lerp(float3(.080,.101,.187),float3(.420,.247,.192),v);
                float3 pineTop = lerp(float3(.026,.052,.092),float3(.132,.270,.297),v);
                float3 pineHaze = lerp(float3(.160,.232,.273),float3(.740,.466,.252),v);
                float3 top = lerp(coastTop,pineTop,_Forest);
                float3 haze = lerp(coastHaze,pineHaze,_Forest);
                float3 col = lerp(top,haze,exp(-max(d.y,0)*4.7));
                float3 luminary = normalize(lerp(float3(.51,.42,.95),float3(-.59,.35,.94),_Forest));
                float radius = length(d-luminary);
                float3 light = lerp(float3(.48,.67,.96),float3(1,.81,.54),v);
                col += light * exp(-radius*8) * lerp(.15,.42,v);
                // Stable disc texture and star field. Only the route valence changes their palette.
                float disc = 1 - smoothstep(.029,.032,radius);
                float2 face=(d.xy-luminary.xy)*32;
                float craters=(1-smoothstep(.12,.33,length(face-float2(-.20,.18))))+
                              .68*(1-smoothstep(.08,.22,length(face-float2(.24,-.27))));
                float mottling=.94+.03*face.x-.105*craters;
                col = lerp(col,light * mottling * lerp(.82,1.10,v),disc);
                float2 sky = float2(atan2(d.x,d.z)*82,d.y*105);
                float2 cell=floor(sky);
                float2 pt=.2+.6*float2(hash21(cell+2.6),hash21(cell+17.4));
                float stars=(1-smoothstep(.018,.095,length(frac(sky)-pt)))*step(.97,hash21(cell));
                col += stars*smoothstep(.08,.34,d.y)*(1-disc)*(1-.86*_Forest)*float3(.22,.29,.32);
                if (_Forest>.5)
                {
                    float a=atan2(d.x,d.z);
                    float ridge=.038+.065*abs(sin(3*a+.4))+.038*abs(sin(7*a+2))+.018*abs(sin(17*a));
                    col=lerp(col,lerp(float3(.08,.13,.17),float3(.20,.22,.18),v),
                        1-smoothstep(ridge-.001,ridge+.001,d.y));
                }
                return float4(col,1);
            }
            ENDCG
        }
    }
}
