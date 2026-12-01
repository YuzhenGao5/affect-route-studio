using System;
using UnityEngine;
using static SmaAudioSpace.ListeningSiteMesh;

namespace SmaAudioSpace
{
    internal static class UrbanRouteEnvironment
    {
        // The shared source actors use these same physical planes for wheels, doors and feet.
        public const float StreetBikeX=-2.65f, StreetCarNearX=-4.85f, StreetCarFarX=-8.10f;
        public const float StationNearTrackX=-2.32f, StationFarTrackX=-7.28f, StationRailY=-.80f;
        public static readonly Vector3 StreetDoor=P(4.50f,0,9.15f);
        public static readonly Vector3 StationDoor=P(4.45f,0,12);
        public static readonly Vector3 StationVending=P(3.96f,0,10);
        public static readonly Vector3 StationCoin=P(3.51f,0,10.32f);

        private const int Steel=0x35565A, Iron=0x3E4453, Stone=0xB5A08B, Pane=0x55787D, WarmGlass=0xF5BF79;

        public static GameObject Create(Transform parent,string themeId,string siteId=null)
        {
            var site=Begin(parent,siteId ?? (themeId=="street"?"Evening high street":"Wayside railway station"));
            if(themeId=="street") Street(site,siteId=="street-frontage",siteId=="street-traffic");
            else if(siteId=="station-hall") Concourse(site);
            else if(themeId=="station") Station(site);
            else throw new ArgumentException("Unknown urban listening site "+themeId,nameof(themeId));
            return site.Finish();
        }

        private static void B(ListeningSiteMesh m,float x,float y,float z,float w,float h,float d,int tint,float glow=0)
        {
            m.Box(P(x,y,z),P(w,h,d),tint,glow);
        }

        private static void Street(ListeningSiteMesh m,bool frontage,bool traffic)
        {
            B(m,-6,-.25f,0,9,.30f,143,0x716C7B);
            B(m,4,-.10f,0,11.1f,.20f,143,0xC4AE99);
            B(m,-14,-.10f,0,7.1f,.20f,143,0xADA797);
            B(m,0,-.34f,0,210,.12f,210,0x87908B);
            // A narrow brick-coloured cycle lane and a soft kerb edge distinguish modes of travel.
            B(m,StreetBikeX,-.091f,0,1.66f,.014f,140,0xB4776A);
            for(int z=-65;z<=67;z+=5)
            {
                B(m,-6.48f,-.092f,z,.085f,.012f,1.74f,0xC1BBA7);
                B(m,-1.55f,-.022f,z,.20f,.15f,4.96f,0xA79E8F);
            }
            for(int i=0;i<8;i++) B(m,-9.7f+i*1.03f,-.089f,27,.46f,.015f,2.5f,0xC4BFAC);
            if(frontage)
            {
                // The frontage recording contains voices and cycles in a pedestrian precinct.
                // The paving runs to the far shopfront with no painted road or cycle lane.
                B(m,-6,-.036f,0,10.1f,.080f,140,0xBDA890);
                for(int i=-36;i<37;i++)
                {
                    float z=i*1.87f;
                    B(m,-6,.006f,z,10.1f,.003f,.032f,0xA79581);
                    for(int j=0;j<4;j++) B(m,-10.6f+2.42f*j+(i%2==0?1.19f:0),.006f,z+.935f,.019f,.003f,1.87f,0xA79581);
                }
                for(int i=0;i<5;i++)
                {
                    float x=-5.32f-(i%2)*2.55f,z=6.7f+i*3.06f;
                    m.Stem(P(x,.06f,z),P(x,.79f,z),.05f,.041f,Steel);
                    m.Stem(P(x,.79f,z),P(x,.86f,z),.51f,.51f,0xA77C55,14);
                    for(int side=-1;side<=1;side+=2){
                        float cx=x+side*.71f;
                        B(m,cx,.44f,z,.42f,.072f,.42f,0x956547);
                        B(m,cx+side*.18f,.64f,z,.059f,.37f,.43f,0xA17550);
                        for(int leg=-1;leg<=1;leg+=2) B(m,cx,.23f,z+leg*.15f,.22f,.40f,.042f,Steel);
                    }
                    if(i%2==1) continue;
                    m.Stem(P(x,.84f,z),P(x,2.85f,z),.027f,.022f,0x947651);
                    var top=P(x,2.89f,z);
                    for(int slice=0;slice<10;slice++){
                        float a=slice*Mathf.PI/5,b=(slice+1)*Mathf.PI/5;
                        var u=P(x+1.37f*Mathf.Cos(a),2.49f,z+1.37f*Mathf.Sin(a));
                        var v=P(x+1.37f*Mathf.Cos(b),2.49f,z+1.37f*Mathf.Sin(b));
                        m.Tri(top,u,v,slice%2==0?0xCE8969:0xDDB998);
                    }
                }
                // Unobtrusive listeners at the far terrace belong to the voices in the ambient recording.
                for(int i=0;i<4;i++)
                {
                    float x=-6.1f+(i%2)*1.2f,z=18.6f+(i/2)*3.35f;
                    m.Form(P(x,1.00f,z),P(.22f,.34f,.16f),i%2==0?0x697D78:0xA4715B,.74f*i);
                    m.Form(P(x,1.48f,z),P(.128f,.162f,.13f),0xB39979,.55f*i);
                    B(m,x,.56f,z,.41f,.22f,.39f,0x515B60);
                    for(int leg=-1;leg<=1;leg+=2) B(m,x+leg*.11f,.28f,z-.12f,.15f,.49f,.15f,0x515B60);
                }
            }
            else if(traffic)
            {
                // A roadside shelter, stop pole and near lane establish the traffic listening point.
                for(int post=-1;post<=1;post+=2)
                {
                    B(m,-.35f,1.34f,9.5f+post*1.87f,.086f,2.66f,.085f,Steel);
                    B(m,-.24f,1.17f,9.5f+post*1.11f,.072f,.94f,1.08f,0x71938E);
                }
                B(m,-.44f,2.69f,9.5f,1.92f,.14f,4.40f,0x41636B);
                B(m,-.04f,.52f,9.5f,.48f,.13f,2.76f,0xA58764);
                for(int side=-1;side<=1;side+=2)
                    B(m,-.04f,.23f,9.5f+side*.93f,.21f,.46f,.091f,Steel);
                B(m,-1.05f,1.96f,6.7f,.072f,3.92f,.074f,Iron);
                B(m,-1.05f,3.73f,6.7f,.11f,.73f,.54f,0xD7A75C);
                B(m,-1.11f,3.70f,6.7f,.014f,.34f,.43f,0x46747A);
            }
            int[] shades={0xC47F66,0xC79374,0x739490,0xB16C65,0xD2AA81};
            float[] bays={-55,-43,-35,-25,-14,-5,4,14,23,32,43,55};
            for(int side=0;side<2;side++)
            {
                float x=side==0?4.56f:-14.8f, forward=side==0?-1:1;
                for(int k=0;k<bays.Length-1;k++)
                {
                    if(k==8) continue;
                    float start=bays[k],length=bays[k+1]-start-.12f,z=start+length*.5f;
                    float h=5.3f+(k*3+side)%4*.96f;
                    int wall=shades[(k+side*2)%shades.Length];
                    B(m,x-forward*3.17f,h*.5f,z,6,h,length,wall);
                    B(m,x-forward*3.0f,h+.10f,z,6.6f,.21f,length+.23f,0x746F6A);
                    B(m,x-forward*.02f,3.04f,z,.39f,.17f,length,0xA59A85);
                    // A pitched roof with an occasional street-facing gable breaks up the skyline.
                    var near=P(x+forward*.29f,h+.23f,start-.12f);
                    var back=near-P(forward*6.77f,0,0);
                    var ridge=.5f*(near+back)+Vector3.up*(1.35f+(k%3)*.31f);
                    var run=P(0,0,length+.24f);
                    int tile=k%3==0?0x6A5A68:k%3==1?0x8A5D63:0x515B67;
                    m.Quad(near,ridge,ridge+run,near+run,tile); m.Quad(ridge,back,back+run,ridge+run,tile);
                    m.Tri(near,back,ridge,wall); m.Tri(near+run,back+run,ridge+run,wall);
                    B(m,ridge.x+.8f*forward,ridge.y+.04f,start+1.65f,.52f,2,.54f,wall);
                    B(m,ridge.x+.8f*forward,ridge.y+1.05f,start+1.65f,.66f,.13f,.69f,tile);
                    B(m,x+.16f*forward,2.77f,z,.18f,.34f,length,k%2==0?0x345756:0x71464D);
                    int windows=Mathf.Max(2,Mathf.FloorToInt(length/2.1f));
                    for(int j=0;j<windows;j++)
                    {
                        float wz=start+(j+.5f)*length/windows;
                        bool door=side==0 && Mathf.Abs(wz-StreetDoor.z)<1.28f;
                        if(!door)
                        {
                            B(m,x+.073f*forward,1.26f,wz,.15f,1.67f,length/windows-.25f,Steel);
                            B(m,x+.158f*forward,1.31f,wz,.028f,1.38f,length/windows-.42f,
                                (k+j)%4==0?WarmGlass:Pane,(k+j)%4==0?.20f:0);
                            B(m,x+.18f*forward,1.29f,wz,.05f,1.51f,.066f,0x6B736A);
                            if(k==6 || k==7 || k==5) DisplayWindow(m,x,forward,wz,length/windows-.50f,k+j);
                        }
                        for(int level=0;level<(h>7?2:1);level++)
                        {
                            float wy=4.25f+level*1.9f;
                            B(m,x+forward*.18f,wy-.68f,wz,.43f,.095f,1.37f,0xD7B397);
                            B(m,x+forward*.015f,wy,wz,.26f,1.38f,1.11f,0xAAA393);
                            B(m,x+forward*.164f,wy,wz,.05f,1.23f,.94f,
                                (k+level+j)%5==0?0xCDAF85:0x72858B,(k+level+j)%5==0?.16f:0);
                        }
                    }
                    if(k%3==0){
                        float bx=x+forward*.46f, bz=z-.9f;
                        B(m,bx,3.64f,bz,1.00f,.12f,2.82f,0x76645F);
                        B(m,bx+forward*.48f,4.16f,bz,.045f,.047f,2.76f,0x56585A);
                        for(int post=-3;post<=3;post++) B(m,bx+forward*.48f,3.92f,bz+.44f*post,.035f,.48f,.035f,0x56585A);
                    }
                    if(k==6 || (k+side)%3==1)
                    {
                        const float stripeWidth=.51f;
                        float ax=x+1.19f*forward;
                        int stripes=Mathf.CeilToInt(length/stripeWidth);
                        int cloth=(k+side)%3==0?0xAD5847:(k+side)%3==1?0x477F72:0x946B54;
                        for(int j=0;j<stripes;j++){
                            float az=start+length*j/stripes, bz=start+length*(j+1)/stripes;
                            int tint=(j&1)==0?cloth:0xE1C49D;
                            var e0=P(ax,2.48f,az); var e1=P(ax,2.48f,bz);
                            m.Quad(P(x,2.96f,az),e0,e1,P(x,2.96f,bz),tint);
                            m.Quad(e0,e0-P(0,.145f,0),e1-P(0,.145f,0),e1,tint);
                        }
                    }
                }
            }
            // Pavement courses reveal scale even with realtime shadows disabled on low quality settings.
            for(int i=-34;i<36;i++){
                float z=i*1.9f;
                B(m,1.52f,.002f,z,5.94f,.003f,.021f,0xA39082);
                for(int j=0;j<3;j++) B(m,-1.27f+j*2.18f+(i%2==0?.89f:0),.002f,z+.95f,.017f,.003f,1.89f,0xAE9788);
            }
            ShopWindow(m,-14.8f,1,9);
            ShopWindow(m,4.56f,-1,16.6f);
            EntryFrame(m,StreetDoor);
            for(int i=-3;i<=4;i++)
            {
                float z=i*11.8f+4.6f;
                bool opposite=(i&1)==0;
                float x=opposite?-11.65f:2.30f;
                if(!opposite && Mathf.Abs(z-StreetDoor.z)<4) continue;
                var at=P(x,0,z);
                m.Stem(at,at+Vector3.up*2.65f,.10f,.065f,0x807867);
                m.Form(at+P(-.26f,3.25f,0),P(1.29f,1.42f,1.22f),0x768879,i*.83f,.21f);
                m.Form(at+P(.41f,3.46f,.22f),P(.92f,1.14f,1.06f),0x829281,i*.71f,.21f);
                Lamp(m,opposite?-10.95f:-1.14f,z+5.7f);
            }
            for(int end=-1;end<=1;end+=2)
            for(int k=-3;k<=3;k++)
            {
                float x=k*8.7f,z=end*(62+Mathf.Abs(k%3)*2);
                float height=7+(k+4)%3*1.6f;
                B(m,x,height*.5f,z,8.5f,height,5,shades[(k+5)%5]);
                B(m,x,height+.12f,z,8.67f,.24f,5.25f,Steel);
                for(int row=0;row<2;row++)
                for(int pane=-2;pane<=2;pane++)
                    B(m,x+pane*1.36f,2.3f+row*2.5f,z-end*2.56f,.75f,1.23f,.12f,Pane);
            }
        }

        private static void Station(ListeningSiteMesh m)
        {
            StationTrusses(m);
            for(int end=-1;end<=1;end+=2){
                // A lattice footbridge bounds the platforms, with an actual opening for both rail lines.
                float z=43.8f*end;
                B(m,-4.6f,4.13f,z,18.5f,.37f,2.04f,0x526467);
                for(int side=-1;side<=1;side+=2){
                    float dz=z+side*.94f;
                    B(m,-4.6f,5.38f,dz,18.5f,.12f,.10f,0x537674);
                    for(int j=0;j<12;j++){
                        float x=-13.7f+1.51f*j;
                        m.Stem(P(x,4.26f,dz),P(x+1.51f,5.35f,dz),.045f,.045f,Steel,5);
                        m.Stem(P(x,5.35f,dz),P(x+1.51f,4.26f,dz),.045f,.045f,Steel,5);
                    }
                }
                B(m,2.49f,2.04f,z,.58f,4.10f,1.21f,0x8B8176);
                B(m,-12.7f,2.04f,z,.58f,4.10f,1.21f,0x8B8176);
                for(int j=-3;j<=3;j++){
                    var hill=P(j*11.5f,-.9f,end*(60.5f+Mathf.Abs(j%3)*2));
                    m.Form(hill,P(12,3.5f+Mathf.Abs(j%2)*1.5f,5.6f),j%2==0?0x748F83:0x889582,j*.6f);
                }
            }
            B(m,-9,-1.39f,0,24,.16f,144,0x7E827C);
            B(m,3.53f,-.31f,0,9.15f,.62f,135,0xBAAB94);
            B(m,-13.35f,-.31f,0,8.85f,.62f,135,0xA9A291);
            B(m,-.83f,.010f,0,.18f,.018f,134,0xE3B976);
            B(m,-9.22f,.010f,0,.18f,.018f,134,0xDBC596);
            for(int z=-61;z<66;z+=2){
                B(m,2.97f,.002f,z,7.85f,.003f,.021f,0x978D81);
                for(int i=0;i<3;i++)
                    B(m,-.70f+2.42f*i+(z%4==0?1.2f:0),.002f,z+1,.012f,.003f,1.97f,0xA49585);
            }
            for(int z=-47;z<50;z++){
                for(int stud=0;stud<4;stud++)
                    B(m,-.56f,.006f,z+.21f*stud,.064f,.011f,.13f,0xD4B585);
            }
            foreach(float track in new[]{StationNearTrackX,StationFarTrackX})
            {
                for(int k=-87;k<=87;k++)
                    B(m,track,-1.11f,k*.77f,2.23f,.13f,.18f,0x695F58);
                for(int side=-1;side<=1;side+=2)
                {
                    B(m,track+side*.713f,-.955f,0,.085f,.20f,140,Steel);
                    B(m,track+side*.713f,StationRailY-.027f,0,.096f,.054f,140,0xB3AEA3);
                }
            }
            for(int side=-1;side<=1;side+=2)
            {
                float foot=side==1?1.85f:-11.55f;
                float roofMid=side==1?2.6f:-12.33f;
                B(m,roofMid,4.8f,3.6f,6.28f,.20f,56,0x466567);
                B(m,roofMid,4.67f,3.6f,6.40f,.10f,56,0xA59B86);
                for(int batten=0;batten<6;batten++)
                    B(m,roofMid-2.42f+.95f*batten,4.55f,3.6f,.062f,.125f,55.87f,0x686E69);
                for(int i=-3;i<=4;i++)
                {
                    float z=i*7.0f+2;
                    B(m,foot,2.0f,z,.16f,4.0f,.20f,Steel);
                    for(int arm=-1;arm<=1;arm+=2)
                        m.Stem(P(foot,3.18f,z),P(foot+arm*1.73f,4.62f,z),.087f,.083f,Steel,4);
                    B(m,roofMid,4.57f,z,5.93f,.18f,.12f,Iron);
                    B(m,roofMid,4.44f,z,.13f,.06f,1.2f,0xF0D2A5,.8f);
                }
            }
            float f=StationDoor.x;
            B(m,f+2.24f,1.72f,12.5f,4.1f,3.44f,20,0xB48368);
            B(m,f+2.08f,3.50f,12.5f,4.78f,.17f,20.36f,0x677777);
            for(int i=0;i<9;i++)
            {
                float z=4+i*2.02f;
                if(Mathf.Abs(z-StationDoor.z)<1.46f) continue;
                B(m,f+.10f,1.51f,z,.19f,1.31f,1.54f,Steel);
                B(m,f-.015f,1.51f,z,.042f,1.12f,1.31f,i%3==2?WarmGlass:Pane,i%3==2?.25f:0);
            }
            EntryFrame(m,StationDoor);
            for(int i=-2;i<4;i++)
            {
                float z=i*9.8f+4.5f;
                if(z>7 && z<15) continue;
                Bench(m,3.55f,z);
            }
            // A hanging station clock, readable as a silhouette from the listening position.
            var centre=P(.25f,3.65f,13.6f);
            B(m,centre.x,4.19f,centre.z,.075f,.89f,.075f,Steel);
            m.Stem(centre+P(0,0,.08f),centre+P(0,0,-.08f),.45f,.45f,Iron,32);
            m.Stem(centre+P(0,0,-.08f),centre+P(0,0,-.095f),.39f,.39f,0xE5D5AE,32);
            var pivot=centre+P(0,0,-.112f);
            for(int tick=0;tick<12;tick++){
                float a=tick*Mathf.PI/6;
                var radial=P(Mathf.Sin(a),Mathf.Cos(a),0);
                m.Stem(pivot+.32f*radial,pivot+.36f*radial,.011f,.011f,Iron,4);
            }
            m.Stem(pivot,pivot+P(.17f,.21f,0),.022f,.015f,Iron,4);
            m.Stem(pivot,pivot+P(-.17f,.035f,0),.029f,.018f,Iron,4);
            // The low distant trees and station roofs bound the railway without enclosing the listener.
            for(int i=-12;i<13;i++)
            {
                float z=i*5.1f;
                m.Form(P(-17.5f,2.8f,z),P(2.6f,2.9f,3.1f),i%2==0?0x798879:0x859085,i*.63f);
            }
            B(m,0,-1.58f,0,198,.19f,196,0x899380);
        }

        private static void Concourse(ListeningSiteMesh m)
        {
            // Interior terminal room. The platform recording uses the separate open track-side geometry.
            B(m,-.61f,-.14f,0,13.2f,.28f,48,0xC4B69E);
            B(m,-.61f,5.05f,0,13.3f,.25f,48,0xADB8AF);
            B(m,4.74f,2.47f,0,.51f,4.95f,48,0xBEA18A);
            B(m,-6.63f,2.47f,0,.34f,4.95f,48,0xAEAD99);
            B(m,-.91f,2.45f,-23.5f,11.4f,4.90f,.32f,0xBBA48C);
            B(m,-1.1f,2.45f,23.5f,12.1f,4.90f,.32f,0xA5A89B);
            for(int i=-11;i<=11;i++){
                float z=i*2.05f;
                B(m,-1.05f,.001f,z,11.27f,.002f,.026f,0xAA9C86);
                for(int j=0;j<6;j++) B(m,-6.13f+2.05f*j,.001f,z+.99f,.019f,.002f,1.98f,0xAA9C86);
            }
            for(int i=-3;i<=3;i++)
            {
                float z=i*6.22f;
                B(m,-1.01f,4.68f,z,11.19f,.34f,.30f,0x6B7670);
                B(m,-1.01f,4.46f,z,3.65f,.09f,.30f,0xEDDDB4,.8f);
                B(m,-6.24f,2.24f,z,.31f,4.58f,.32f,Steel);
                for(int j=0;j<3;j++)
                {
                    float pane=z-1.94f+1.44f*j;
                    B(m,-6.40f,2.69f,pane,.13f,2.39f,1.40f,0x638982);
                    B(m,-6.326f,2.70f,pane,.04f,2.20f,1.26f,0x9FB8AF,.28f);
                }
                if (i%2==0) Bench(m,-5.40f,z);
            }
            for(int side=-1;side<=1;side+=2){
                float x=side<0?-6.41f:4.47f;
                B(m,x,.18f,0,.15f,.36f,47.8f,0x788780);
                B(m,x,3.25f,0,.14f,.05f,47.8f,0xD1C8AD);
            }
            // A glazed exit is visible through the opening past the ticket booths.
            B(m,1.78f,1.39f,23.28f,3.56f,2.78f,.23f,Steel);
            for(int side=-1;side<=1;side+=2){
                float x=1.78f+side*.84f;
                B(m,x,1.42f,23.13f,1.55f,2.52f,.055f,0xAFC3B5,.30f);
                B(m,x,1.12f,23.08f,1.48f,.082f,.08f,Steel);
            }
            B(m,4.44f,1.83f,6.50f,.12f,1.46f,1.94f,0x596F68);
            B(m,4.365f,1.83f,6.50f,.045f,1.33f,1.81f,0xC7C3A2,.12f);
            var mapPoints=new[]{P(4.331f,1.56f,5.84f),P(4.331f,1.56f,6.13f),P(4.331f,2.08f,6.65f),P(4.331f,2.08f,7.16f)};
            for(int i=0;i<mapPoints.Length-1;i++) m.Stem(mapPoints[i],mapPoints[i+1],.018f,.018f,0x567B79,6);
            for(int i=0;i<mapPoints.Length;i++)
                m.Stem(mapPoints[i]+P(.006f,0,0),mapPoints[i]-P(.017f,0,0),.039f,.039f,0x7E6954,9);
            EntryFrame(m,StationDoor);
            // Two staffed ticket windows and their lit shelf, beside an open passage further down the hall.
            B(m,-3.58f,1.95f,14.52f,5.93f,3.90f,.47f,0xA77E63);
            for(int i=0;i<2;i++)
            {
                float x=-5.05f+i*2.71f;
                B(m,x,1.78f,14.23f,2.33f,1.42f,.11f,Steel);
                B(m,x,1.78f,14.15f,2.15f,1.25f,.065f,0x668D8A);
                B(m,x,1.19f,13.97f,2.53f,.13f,.57f,0xD4B18A);
                B(m,x,2.74f,14.21f,.47f,.33f,.076f,0xE9CB8D,.35f);
            }
            var dial=P(-1.4f,3.09f,14.12f);
            m.Stem(dial,dial-P(0,0,.085f),.32f,.32f,Steel,24);
            var centre=dial-P(0,0,.10f);
            m.Stem(dial-P(0,0,.085f),centre,.274f,.274f,0xEBDFC7,24);
            m.Stem(centre,centre+P(.11f,.15f,0),.017f,.012f,Iron,4);
            m.Stem(centre,centre+P(-.13f,.018f,0),.023f,.014f,Iron,4);
            B(m,-1.01f,3.76f,11.34f,3.77f,.96f,.16f,0x365859);
            for(int y=0;y<3;y++)
            for(int x=0;x<3;x++) B(m,-2.44f+x*.98f,3.99f-y*.22f,11.24f,.51f+(x%2)*.21f,.052f,.025f,0xE2BD77,.5f);
            for(int i=0;i<4;i++){
                float x=-4.87f+1.17f*i;
                m.Stem(P(x,0,10.65f),P(x,1.0f,10.65f),.042f,.037f,0x76807A);
                m.Stem(P(x,.01f,10.65f),P(x,.07f,10.65f),.18f,.13f,0x65746E);
                if (i<3) B(m,x+.585f,.87f,10.65f,1.13f,.086f,.047f,0xA87559);
            }
        }

        private static void DisplayWindow(ListeningSiteMesh m,float x,float facing,float z,float w,int variant)
        {
            float front=x+.23f*facing;
            // A paper-shop window: warm backing, a pair of shelves and books arranged at different heights.
            B(m,front,1.25f,z,.025f,1.29f,w,variant%3==0?0xB49B77:0x657F79,.22f);
            int[] stock={0xD99E68,0xCF7762,0xECD5A0,0x487677,0xA7AC8D,0x846E7E};
            for(int shelf=0;shelf<2;shelf++){
                float baseY=.75f+.46f*shelf;
                B(m,front+.023f*facing,baseY,z,.042f,.048f,w*.95f,0x6C6258);
                for(int item=0;item<7;item++){
                    if((item+shelf+variant)%6==0) continue;
                    int seed=(item*3+shelf*5+variant)%11;
                    float h=.16f+.016f*seed;
                    float at=z+w*(item-3)*.115f;
                    B(m,front+.051f*facing,baseY+.025f+h*.5f,at,.035f,h,w*.065f,stock[(item+shelf+variant)%stock.Length]);
                }
            }
            B(m,front+.073f*facing,1.26f,z,.032f,1.37f,.043f,0x465C5A);
        }

        private static void ShopWindow(ListeningSiteMesh m,float x,float direction,float z)
        {
            // Hanging golden cup on a bracket and small flower boxes identify a shop from the pavement.
            var foot=P(x+direction*.22f,3.36f,z);
            m.Stem(foot,foot+P(direction*1.35f,0,0),.035f,.035f,Iron,6);
            var sign=foot+P(direction*1.06f,-.48f,0);
            m.Stem(sign+P(0,.45f,0),sign+P(0,.22f,0),.018f,.018f,Iron);
            m.Stem(sign-P(0,0,.04f),sign+P(0,0,.04f),.31f,.31f,0x345756,24);
            m.Stem(sign+P(0,-.14f,-.055f),sign+P(0,.06f,-.055f),.092f,.142f,0xEABE7F,10);
            for(int j=-1;j<=1;j+=2){
                var at=P(x+.48f*direction,.55f,z+2.0f*j);
                m.Box(at,P(.43f,.35f,1.15f),0xA16C51);
                for(int k=0;k<6;k++){
                    var sprig=at+P(.06f*Mathf.Sin(k),.25f,.17f*(k-2.5f));
                    m.Form(sprig,P(.16f,.19f,.18f),k%2==0?0x678459:0x466F59,k);
                    m.Form(sprig+P(direction*.09f,.115f,0),P(.061f,.07f,.07f),k%2==0?0xCB7858:0xCBA75B,k);
                }
            }
        }

        private static void StationTrusses(ListeningSiteMesh m)
        {
            // Curved riveted ribs span the tracks. Narrow roof strips leave clear sky between the steelwork.
            const float centre=-4.80f, half=7.2f, foot=4.56f, rise=2.36f;
            Vector3 Rib(int i,float z,float inset=0){
                float t=i*Mathf.PI/14;
                return P(centre+(half-inset)*Mathf.Cos(t),foot+(rise-inset)*Mathf.Sin(t),z);
            }
            for(int bay=0;bay<6;bay++){
                float z=5.3f+bay*5.3f;
                for(int i=0;i<14;i++){
                    var a=Rib(i,z); var b=Rib(i+1,z);
                    m.Stem(a,b,.081f,.081f,0x496D6B,5);
                    m.Stem(Rib(i,z,.31f),Rib(i+1,z,.31f),.038f,.038f,0x3F5B5C,5);
                    m.Stem(a,Rib(i+1,z,.31f),.023f,.023f,0x66827B,4);
                    if(bay==5) continue;
                    if(i==0 || i==13 || i==5 || i==8){
                        var dz=P(0,0,5.31f);
                        m.Quad(a,b,b+dz,a+dz,i==0||i==13?0x5F807D:0x83A19A);
                    } else if(i%2==0)
                        m.Stem(a,Rib(i,z+5.3f),.044f,.044f,0x66827B,5);
                }
                // The foot of the arch actually bears on the two platform canopies.
            }
            for(int k=0;k<2;k++){
                float x=k==0?.76f:-10.51f, z=k==0?8.1f:14.0f;
                B(m,x,4.19f,z,.047f,.82f,.047f,Steel);
                B(m,x,3.79f,z,.62f,.67f,.076f,0x375C64);
                B(m,x,3.79f,z-.044f,.077f,.37f,.019f,0xF6D29B,.65f);
                if(k==0) m.Stem(P(x-.12f,3.87f,z-.058f),P(x,3.98f,z-.058f),.034f,.034f,0xF6D29B,4);
                else B(m,x-.16f,3.79f,z-.044f,.077f,.37f,.019f,0xF6D29B,.65f);
            }
        }

        private static void EntryFrame(ListeningSiteMesh m,Vector3 p)
        {
            B(m,p.x+.13f,1.08f,p.z,.16f,2.16f,1.12f,0x4E615F);
            for(int side=-1;side<=1;side+=2)
                B(m,p.x-.002f,1.09f,p.z+side*.58f,.14f,2.18f,.085f,0x776F5E);
            B(m,p.x-.002f,2.20f,p.z,.14f,.10f,1.25f,0x776F5E);
        }

        private static void Lamp(ListeningSiteMesh m,float x,float z)
        {
            m.Stem(P(x,0,z),P(x,3.88f,z),.069f,.043f,Iron);
            m.Stem(P(x,3.88f,z),P(x-.60f,3.88f,z),.055f,.035f,Iron);
            B(m,x-.60f,3.85f,z,.38f,.11f,.29f,Iron);
            B(m,x-.60f,3.78f,z,.29f,.055f,.22f,0xF5D29E,1);
        }

        private static void Bench(ListeningSiteMesh m,float x,float z)
        {
            for(int i=0;i<3;i++) B(m,x+i*.12f-.12f,.46f,z,.095f,.072f,1.62f,0x9B7D60);
            B(m,x+.19f,.78f,z,.08f,.30f,1.62f,0xA28A6C);
            for(int i=-1;i<=1;i+=2) B(m,x,.23f,z+i*.56f,.27f,.46f,.095f,Iron);
        }
    }
}
