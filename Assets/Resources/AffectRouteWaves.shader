Shader "Moon Coast/Envelope Water"
{
    Properties { _Stream ("Woodland stream",Float)=0 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            float4 _RouteCue;
            float _RouteSceneSeconds, _Stream;
            struct Input { float4 vertex:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos:SV_POSITION; float3 world:TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            float3 waves(float2 p)
            {
                // Height followed by its x/z derivatives. Audio moves the swell; vibration adds shorter crests.
                float2 k1=float2(.41,.89), k2=float2(-1.27,.55), k3=float2(2.69,1.65);
                float3 phase=float3(dot(p,k1)-_RouteSceneSeconds*1.22, dot(p,k2)-_RouteSceneSeconds*.92+.7, dot(p,k3)-_RouteSceneSeconds*2.05);
                float3 amp=float3(.035+.21*_RouteCue.z,.020+.065*_RouteCue.z,.010+.06*_RouteCue.w)*lerp(.72,1.22,_RouteCue.y);
                float3 slope=amp*cos(phase);
                float edge=lerp(.52,.13,_Stream); // The stream and its small animals stay close to the bank.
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
                float2 micro=float2(sin(p.x*3.8+p.y*2.1-_RouteSceneSeconds*1.15),sin(p.x*2.6-p.y*3.3+_RouteSceneSeconds*1.56));
                float3 n=normalize(float3(-w.y+.034*micro.x,1,-w.z+.029*micro.y));
                float3 eye=normalize(_WorldSpaceCameraPos-i.world);
                float fr=pow(1-saturate(dot(n,eye)),3);
                float v=smoothstep(-1,1,_RouteCue.x);
                float shore=3.1+.22*p.x+1.1*sin(p.x*.19+.28);
                float distanceFromShore=p.y-shore;
                float depth=smoothstep(.35,8.5,distanceFromShore);
                float3 shoal=lerp(float3(.23,.55,.59),float3(.32,.69,.65),v);
                float3 deep=lerp(float3(.15,.26,.45),float3(.15,.43,.53),v);
                float3 col=lerp(shoal,deep,depth);
                float t=_RouteSceneSeconds;
                float swell=.51+.49*sin(.69*p.y+.17*p.x-t*.56+.49*sin(.73*p.x));
                col*=.90+.14*swell;
                col=lerp(col,lerp(float3(.51,.53,.65),float3(.69,.62,.68),v),fr*.72);
                float fade=1-smoothstep(15,53,length(p));
                float crestPhase=p.y*7.7+1.07*sin(p.x*2.7+p.y*.88)+.41*cos(1.4*p.x-.94*p.y)-t*.74;
                float lengthMask=sin(p.x*3.72+p.y*.31)+.65*sin(.97*p.x+3.12*p.y);
                float flecks=smoothstep(.82,.995,sin(crestPhase))*smoothstep(.47,1.18,lengthMask);
                if(_Stream>.5){
                    col=lerp(float3(.19,.44,.43),float3(.48,.66,.62),.30*fr+.45*swell);
                    col+=float3(.12,.14,.10)*flecks*fade;
                }else{
                    float tide=distanceFromShore+.15*sin(p.x*1.1+.85*t)+.12*cos(.78*p.x-.48*t);
                    float edge=1-smoothstep(.04,.18,abs(tide-.28));
                    float lace=1-smoothstep(.025,.13,abs(tide-.79-.17*sin(1.62*p.x+.45*t)));
                    col=lerp(col, float3(.80,.86,.79),.67*edge+.47*lace*smoothstep(-.45,.49,sin(p.x*1.2+.86*t)));
                    col+=float3(.10,.13,.14)*flecks*fade*(.23+.45*swell);
                    float streak=pow(saturate(dot(n,normalize(normalize(float3(.39,.37,1))+eye))),51);
                    col+=float3(.48,.36,.21)*streak*(.53+.47*swell);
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
