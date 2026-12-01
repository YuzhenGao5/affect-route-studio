Shader "Moon Coast/Listening Site Surface"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.0
            #pragma multi_compile_fwdbase nolightmap nodynlightmap nodirlightmap novertexlight
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            float _ListeningSite;
            float4 _RouteCue;
            float _RouteSceneSeconds;
            struct Input { float4 vertex:POSITION; float3 normal:NORMAL; fixed4 color:COLOR; float2 response:TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 pos:SV_POSITION; half4 paint:COLOR; float3 world:TEXCOORD0; half3 normal:TEXCOORD1; UNITY_FOG_COORDS(2) SHADOW_COORDS(3) UNITY_VERTEX_OUTPUT_STEREO };
            Varyings vert(Input v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(Varyings,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p=mul(unity_ObjectToWorld,v.vertex).xyz;
                float phase=p.z*.37+p.x*.21, t=_RouteSceneSeconds;
                float gust=v.response.x*(.035+.13*_RouteCue.z+.048*_RouteCue.w)*(.78+.3*_RouteCue.y);
                p.x+=gust*(sin(t*.89+phase)+.33*sin(t*1.69+phase*.77));
                p.z+=gust*.32*cos(t*1.1+phase);
                o.paint=half4(v.color.rgb,v.response.y); o.world=p;
                o.normal=UnityObjectToWorldNormal(v.normal);
                o.pos=mul(UNITY_MATRIX_VP,float4(p,1));
                TRANSFER_SHADOW(o); UNITY_TRANSFER_FOG(o,o.pos);
                return o;
            }
            fixed4 frag(Varyings i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n=normalize(i.normal), p=i.world;
                half3 paint=i.paint.rgb;
                half sun=saturate(dot(n,normalize(float3(-.48,.69,-.56))));
                half shade=SHADOW_ATTENUATION(i);
                half warmth=smoothstep(-1,1,_RouteCue.x);
                half3 fill=half3(.61,.72,.84);
                half3 key=lerp(half3(.30,.28,.24),half3(.54,.39,.25),warmth);
                half3 c=paint*(fill+key*sun*lerp(.13,1,shade)+.09*saturate(n.y));
                // Meter-scale pigment variations remain fixed to the object's surface in both eyes.
                float2 brush=p.xz+float2(.68*p.y,.29*p.y);
                float wash=sin(brush.x*.83+sin(brush.y*1.73))*.5+sin(brush.y*.92+brush.x*.63)*.5;
                c*=1+.045*wash;
                if(_ListeningSite>.5 && _ListeningSite<1.5){
                    float leaf=sin(brush.x*2.1+sin(brush.y*1.1))*sin(brush.y*1.3+.7*brush.x);
                    float pool=smoothstep(-.27,.70,.68*leaf+.32*wash);
                    if(n.y>.72 && p.y<.65){
                        float pathX=1.32+.59*sin(.31*p.z)+.055*p.z;
                        float path=1-smoothstep(.64,1.27,abs(p.x-pathX)+.19*sin(p.z*2.1));
                        c=lerp(c,c*half3(1.20,1.05,.83)+half3(.035,.005,0),.86*path);
                    }
                    c*=lerp(half3(.79,.88,.97),half3(1.12,1.08,.93),pool*saturate(n.y));
                }
                c=lerp(c,paint*half3(1.12,1.03,.91),saturate(i.paint.a));
                #ifndef UNITY_COLORSPACE_GAMMA
                c=GammaToLinearSpace(c);
                #endif
                fixed4 color=fixed4(c,1);
                UNITY_APPLY_FOG(i.fogCoord,color); return color;
            }
            ENDCG
        }
        UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
    }
}
