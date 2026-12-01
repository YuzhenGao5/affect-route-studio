using UnityEngine;
using static SmaAudioSpace.ListeningSiteMesh;

namespace SmaAudioSpace
{
    // These fixed, authored landmarks suggest a listening position for each recording. They do
    // not reconstruct its original recording site. Only the small prop meshes are bed-specific.
    internal static class RecordingSiteProps
    {
        internal static GameObject Create(Transform parent, string site, string recording)
        {
            // An unrecognised external recording can still use its acoustic site's terrain.
            switch ((site,recording))
            {
                case ("forest-canopy","Forest-Wind-Anya-523389-86s-32s"):
                case ("forest-canopy","Woodland-03"):
                case ("forest-bank","ForestStream-333987"):
                case ("forest-bank","ForestStream-806471"):
                case ("street-frontage","PedestrianStreet-689548"):
                case ("street-frontage","PedestrianStreet-849952"):
                case ("street-traffic","BusyStreet-03"):
                case ("street-traffic","Street-DistantRoad-658451"):
                case ("coast-surf","Beach-02"):
                case ("coast-surf","Beach-03"):
                case ("station-platform","TrainStation-01"):
                case ("station-platform","TrainStation-05"):
                    break;
                default: return null;
            }
            var mesh=Begin(parent,recording+" listening position");
            switch(recording)
            {
                case "Forest-Wind-Anya-523389-86s-32s":
                    LeaningBough(mesh,-3.55f,5.1f,1.1f,1.0f,true);
                    LeaningBough(mesh,-4.0f,7.2f,.8f,1.24f,true);
                    break;
                case "Woodland-03":
                    for(int i=0;i<5;i++) Canopy(mesh,3.45f+.54f*i,7.8f+1.82f*i,4.15f+.37f*i);
                    break;
                case "ForestStream-333987":
                    // The winding channel narrows around a bar of cobbles then opens at the near bank.
                    for(int i=0;i<23;i++){
                        float z=6.48f+.72f*i, x=-2.05f+.075f*i+.91f*Mathf.Sin(.37f*i+.33f);
                        float s=.19f+.09f*Mathf.Cos(1.29f*i);
                        mesh.Form(P(x,-.11f,z),P(1.71f*s,.67f*s,1.3f*s),i%3==0?0x82938D:0x647C79,.77f*i);
                    }
                    break;
                case "ForestStream-806471":
                    LeaningBough(mesh,-3.58f,7.72f,1.55f,.96f,false);
                    LeaningBough(mesh,-3.71f,9.12f,1.37f,.74f,false);
                    for(int i=0;i<13;i++){
                        float z=5.38f+.41f*i, x=-2.68f-.32f*Mathf.Cos(.65f*i);
                        mesh.Form(P(x,-.105f,z),P(.12f,.011f,.096f),i%2==0?0x748C57:0x8A965E,.84f*i);
                    }
                    break;
                case "PedestrianStreet-689548":
                    BikeStands(mesh);
                    break;
                case "PedestrianStreet-849952":
                    ShopStall(mesh);
                    break;
                case "Street-DistantRoad-658451":
                    for(int i=0;i<7;i++){
                        float z=4.1f+1.65f*i;
                        mesh.Box(P(-1.14f,.29f,z),P(.63f,.58f,1.47f),0xB09B80);
                        mesh.Form(P(-1.14f,.70f,z),P(.43f,.51f,.82f),i%2==0?0x657E61:0x758967,.37f*i,.18f);
                    }
                    break;
                case "BusyStreet-03":
                    CrossingLights(mesh,-1.30f,18.7f);
                    CrossingLights(mesh,-10.36f,22.8f);
                    for(int i=0;i<7;i++) mesh.Box(P(-2.07f-1.13f*i,-.088f,19.90f),P(.43f,.014f,1.92f),0xD2C8AE);
                    break;
                case "Beach-02":
                    for(int i=0;i<14;i++){
                        float x=1.62f+.69f*i,z=2.58f+.21f*x+.37f*Mathf.Sin(i*.78f);
                        mesh.Form(P(x,-.21f,z),P(.84f,.48f+.13f*Mathf.Sin(i),.84f),0xC3AA81,i*.33f);
                        mesh.Grass(P(x,.19f,z),.60f,i%2==0?0x87955D:0xA6A575,i*.93f);
                    }
                    break;
                case "Beach-03":
                    // An offshore stack leaves the centre of the breaker line open.
                    mesh.Form(P(8.58f,-.38f,19.3f),P(2.27f,2.61f,1.63f),0x626B7A,.89f);
                    mesh.Form(P(8.85f,1.43f,19.29f),P(1.28f,1.69f,1.05f),0x767A81,.36f);
                    mesh.Form(P(10.4f,-.10f,20.01f),P(.87f,.82f,.71f),0x788188,.81f);
                    break;
                case "TrainStation-01":
                    PlatformInformation(mesh);
                    break;
                case "TrainStation-05":
                    PlatformSeats(mesh);
                    break;
            }
            return mesh.Finish();
        }

        private static void LeaningBough(ListeningSiteMesh m,float x,float z,float lean,float scale,bool dry)
        {
            var root=P(x,NaturalWoodland.Height(x,z,dry),z);
            var fork=root+scale*P(.42f*lean,1.71f,-.12f);
            m.Stem(root,fork,.11f*scale,.072f*scale,0x756647,8);
            for(int i=0;i<6;i++){
                var tip=fork+scale*P(lean*(.72f+.14f*i),1.02f+.47f*Mathf.Cos(i*1.17f),-.94f+i*.38f);
                var elbow=Vector3.Lerp(fork,tip,.51f)+Vector3.up*.28f;
                m.Stem(fork,elbow,.045f*scale,.026f*scale,0x776949);
                m.Stem(elbow,tip,.026f*scale,.009f*scale,0x807653);
                for(int j=0;j<3;j++){
                    float t=.26f+.30f*j;
                    var node=Vector3.Lerp(elbow,tip,t);
                    var end=node+scale*P(.23f*lean,-.09f,.24f*Mathf.Sin(i+j*1.72f));
                    var side=P(.012f,.11f,.066f)*scale;
                    m.Quad(node,node+(end-node)*.48f+side,end,node+(end-node)*.48f-side,
                        j%2==0?0x869652:0xA5AB69,.96f);
                }
            }
        }

        private static void Canopy(ListeningSiteMesh m,float x,float z,float height)
        {
            var basePoint=P(x,NaturalWoodland.Height(x,z,true),z);
            var joint=basePoint+P(-.20f,height*.63f,0);
            var top=joint+P(-1.27f,height*.33f,.39f);
            m.Stem(basePoint,joint,.14f,.085f,0x786949);
            m.Stem(joint,top,.085f,.029f,0x786949);
            m.Form(top,P(2.2f,.92f,1.67f),0x6F8C59,.14f*z,.29f);
            m.Form(top+P(.98f,.45f,.22f),P(1.49f,.81f,1.29f),0x899C5C,.73f*z,.30f);
        }

        private static void BikeStands(ListeningSiteMesh m)
        {
            for(int i=0;i<4;i++)
            {
                float z=4.48f+.91f*i,x=-2.95f;
                var a=P(x-.38f,0,z);var b=P(x+.38f,0,z);
                m.Stem(a,a+P(0,.58f,0),.038f,.038f,0x526966);
                m.Stem(b,b+P(0,.58f,0),.038f,.038f,0x526966);
                for(int j=0;j<8;j++){
                    float angle=j*Mathf.PI/8, next=(j+1)*Mathf.PI/8;
                    m.Stem(P(x+.38f*Mathf.Cos(angle),.58f+.32f*Mathf.Sin(angle),z),
                           P(x+.38f*Mathf.Cos(next),.58f+.32f*Mathf.Sin(next),z),.038f,.038f,0x526966);
                }
            }
        }

        private static void ShopStall(ListeningSiteMesh m)
        {
            m.Box(P(2.79f,.53f,6.1f),P(1.28f,1.04f,2.58f),0x96765C);
            m.Box(P(2.79f,1.07f,6.1f),P(1.45f,.10f,2.73f),0xD0A17B);
            for(int i=0;i<4;i++){
                float z=5.15f+.63f*i;
                m.Stem(P(2.58f,1.10f,z),P(2.58f,1.40f,z),.095f,.14f,0x667E75,8);
                for(int j=0;j<6;j++){
                    float angle=j*2.4f+i;
                    var p=P(2.58f+.15f*Mathf.Cos(angle),1.59f+.08f*Mathf.Sin(j),z+.13f*Mathf.Sin(angle));
                    m.Stem(P(2.58f,1.39f,z),p,.008f,.005f,0x858B57,4);
                    m.Form(p,P(.075f,.057f,.067f),i%2==0?0xC8A269:0xCD8470,angle);
                }
            }
            for(int i=-1;i<=1;i+=2) m.Stem(P(3.16f,1.07f,6.1f+i*1.18f),P(3.16f,2.68f,6.1f+i*1.18f),.029f,.029f,0x69776F);
            for(int i=0;i<7;i++){
                float z=4.76f+i*.38f;
                m.Quad(P(3.37f,2.70f,z),P(1.94f,2.46f,z),P(1.94f,2.46f,z+.38f),P(3.37f,2.70f,z+.38f),i%2==0?0xA7705D:0xDDC29B);
            }
        }

        private static void CrossingLights(ListeningSiteMesh m,float x,float z)
        {
            m.Stem(P(x,0,z),P(x,4.14f,z),.069f,.05f,0x526362);
            m.Stem(P(x,4.05f,z),P(x-2.24f,4.05f,z),.052f,.046f,0x526362);
            var p=P(x-2.15f,3.62f,z);
            m.Box(p,P(.42f,.96f,.31f),0x525B57);
            int[] colors={0xB66550,0x926F47,0x577168};
            for(int i=0;i<3;i++)
            {
                var centre=p+P(0,.30f-i*.30f,-.17f);
                m.Stem(centre,centre-P(0,0,.023f),.104f,.104f,colors[i],12);
            }
        }

        private static void PlatformInformation(ListeningSiteMesh m)
        {
            for(int side=-1;side<=1;side+=2) m.Box(P(2.75f+side*.66f,1.19f,7.38f),P(.09f,2.38f,.09f),0x667D74);
            m.Box(P(2.75f,1.66f,7.38f),P(1.57f,1.39f,.16f),0x536F69);
            m.Box(P(2.75f,1.66f,7.28f),P(1.41f,1.21f,.030f),0xC9C4A4);
            // Two stylized route branches, fixed to the same board as the return timetable.
            var stops=new[]{P(2.17f,1.38f,7.25f),P(2.46f,1.38f,7.25f),P(2.89f,1.94f,7.25f),P(3.32f,1.94f,7.25f)};
            for(int i=0;i<stops.Length-1;i++) m.Stem(stops[i],stops[i+1],.020f,.020f,0x567E77,6);
            for(int i=0;i<stops.Length;i++) m.Stem(stops[i],stops[i]-P(0,0,.019f),.044f,.044f,0x8F735C,9);
        }

        private static void PlatformSeats(ListeningSiteMesh m)
        {
            for(int i=0;i<4;i++){
                float x=1.92f+.55f*i;
                int color=i%2==0?0x698887:0x758E87;
                m.Box(P(x,.50f,6.29f),P(.46f,.092f,.45f),color);
                m.Box(P(x,.75f,6.48f),P(.46f,.47f,.071f),color);
            }
            m.Box(P(2.75f,.37f,6.33f),P(2.17f,.12f,.083f),0x63716B);
            for(int side=-1;side<=1;side+=2) m.Box(P(2.75f+side*.73f,.18f,6.33f),P(.12f,.36f,.38f),0x63716B);
        }
    }
}
