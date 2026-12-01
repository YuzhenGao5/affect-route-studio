Shader "Affect Route/Habitat sound sources"
{
    Properties { _Pose ("Activity and motion time", Vector) = (0,0,0,0) _Fixture ("Door, lever, dispenser/coin, train door", Vector) = (0,0,0,0) }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            float4 _Pose, _Fixture, _RouteCue;
            float _ListeningSite;
            struct Input {
                float4 vertex:POSITION; float3 normal:NORMAL; float2 rig:TEXCOORD0;
                float2 finish:TEXCOORD1; fixed4 color:COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct View {
                float4 pos:SV_POSITION; float3 world:TEXCOORD0; half4 color:TEXCOORD2;
                UNITY_FOG_COORDS(1) UNITY_VERTEX_OUTPUT_STEREO
            };
            View vert(Input i)
            {
                View o;
                UNITY_SETUP_INSTANCE_ID(i); UNITY_INITIALIZE_OUTPUT(View,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p=i.vertex.xyz;
                float t=_Pose.y, strength=_Pose.x, w=i.rig.y;
                int joint=(int)(i.rig.x+.5);
                float coverage=1, light=0;
                if (joint==1) p.x+=w*strength*(.088*sin(4*t+2*p.z)+.028*sin(8*t+3*p.x));
                if (joint==2) p.y+=w*strength*sin(t*14);
                if (joint==3 || joint==4 || joint==11)
                {
                    // The water is always present. Only its local capillary ripples brighten and spread.
                    float age=frac(t*(joint==3?.67:.29)+w);
                    if (joint==3) p.xz*=.38+.75*age+.22*strength;
                    else p.z-=age*(joint==4?1.35:.42);
                    coverage=(.12+.83*strength)*smoothstep(0,.16,age)*(1-smoothstep(.48,1,age));
                }
                if(joint==5) p.z+=strength*w*sin(t*6.3);
                if(joint==6){p.z+=strength*w*sin(t*5.6);p.y+=strength*w*cos(t*5.6);}
                if(joint==7 || joint==8){
                    if(joint==8) p.y-=_Fixture.y*max(0,p.z-.27)*.64;
                    float a=-.92*_Fixture.x; float2 q=p.xz-float2(0,-.54);
                    p.xz=float2(cos(a)*q.x+sin(a)*q.y,-sin(a)*q.x+cos(a)*q.y)+float2(0,-.54);
                }
                if(joint==9) light=.13+.78*_Fixture.z;
                if(joint==10) p.z+=.72*w*_Fixture.w;
                if(joint==13) {p.y+=strength*.036*w;p.z+=strength*.042*w;}
                if(joint==14) p.y+=abs(sin(9*t))*strength*.14;
                o.pos=UnityObjectToClipPos(float4(p,1));
                o.world=mul(unity_ObjectToWorld,float4(p,1)).xyz;
                half3 n=normalize(UnityObjectToWorldNormal(i.normal));
                half shade=.68+.40*saturate(dot(n,normalize(half3(-.48,.69,-.56))))+.09*saturate(n.y);
                half3 base=i.color.rgb; half kind=i.finish.x;
                if(kind>.5 && kind<1.5) base=lerp(base,half3(.36,.62,.67),.25+.26*saturate(n.y));
                if(kind>1.5 && kind<2.5) base+=.08*saturate(n.y);
                if(kind>3.5 && kind<4.5) light+=.22;
                half3 palette=lerp(half3(.85,.93,1),half3(1,.93,.81),saturate(.5+.5*_RouteCue.x));
                base=saturate(base*(shade+light)*palette);
                #ifndef UNITY_COLORSPACE_GAMMA
                base=GammaToLinearSpace(base);
                #endif
                // Capillary lines fade into the surface continuously. World-grid dithering sparkles in a headset.
                if(joint==3 || joint==4 || joint==11){
                    half3 under=_ListeningSite>.5?half3(.30,.53,.51):half3(.37,.58,.66);
                    #ifndef UNITY_COLORSPACE_GAMMA
                    under=GammaToLinearSpace(under);
                    #endif
                    base=lerp(under,base,coverage);
                }
                o.color=half4(base,coverage);
                UNITY_TRANSFER_FOG(o,o.pos);return o;
            }
            half4 frag(View i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(i.color.a-.012);
                half4 col=half4(i.color.rgb,1);
                UNITY_APPLY_FOG(i.fogCoord,col);
                return col;
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
