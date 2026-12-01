using UnityEngine;
using static SmaAudioSpace.ListeningSiteMesh;

namespace SmaAudioSpace
{
    internal static class RouteCoastGeometry
    {
        public static GameObject Create(Transform parent,string siteId=null)
        {
            bool inlet=siteId=="coast-inlet",surf=siteId=="coast-surf";
            var site=Begin(parent,inlet?"Timber landing in a sheltered inlet":surf?"Slate ledges at the open coast":"Moonlit cove");
            site.Water(112,112,(u,v) =>
            {
                float k=u*2-1;
                float x=125*k*(.16f+.84f*Mathf.Abs(k));
                return P(x,-.045f,Shore(x)-.12f+136*v*(.18f+.82f*v));
            },false);
            // Join the two sand colours along the contour of the tide, preserving a level area for the listener.
            for(int i=0;i<52;i++)
            {
                float x0=-57+114*i/52f,x1=-57+114*(i+1)/52f;
                float z0=Shore(x0),z1=Shore(x1);
                var back0=P(x0,-.015f,-60); var back1=P(x1,-.015f,-60);
                var dry0=P(x0,.017f,z0-.6f); var dry1=P(x1,.017f,z1-.6f);
                var damp0=P(x0,-.025f,z0+.12f); var damp1=P(x1,-.025f,z1+.12f);
                var bed0=P(x0,-.36f,z0+2.8f); var bed1=P(x1,-.36f,z1+2.8f);
                site.Quad(back0,dry0,dry1,back1,0xD0AD82);
                site.Quad(dry0,damp0,damp1,dry1,0xB99173);
                site.Quad(damp0,bed0,bed1,damp1,0x9E8675);
            }

            var random=new System.Random(397);
            float Next(float low,float high)=>Mathf.Lerp(low,high,(float)random.NextDouble());
            // Two broken headlands leave the sea and the sound sources in view ahead.
            for(int side=-1;side<=1;side+=2)
            for(int i=0;i<19;i++)
            {
                float z=i*3.45f-9;
                float x=side*(14f+.16f*z+5f*Mathf.Sin(.13f*z+side));
                if(side==1) x+=9f;
                site.Form(P(x,-.4f,z),P(Next(3,5.8f),Next(1.1f,4.6f),Next(3,5.5f)),
                    side<0?0x425777:0x786F83,Next(0,6));
            }
            for(int i=0;i<12;i++)
                site.Form(P(-53+i*8,-.65f,68+Next(-4,5)),P(Next(5,14),Next(1.6f,5.7f),7),
                    0x858297,Next(0,6));

            for(int i=0;i<17;i++)
            {
                float x=-49+i*6.2f, z=-16-Mathf.Abs(x)*.15f+Next(-1,1);
                site.Form(P(x,-.19f,z),P(Next(6,9),Next(1.0f,2.5f),Next(4.8f,7.2f)),
                    i%3==0?0x9A9B84:0xA69F87,Next(0,6));
            }
            site.Stem(P(-3.4f,.08f,1.95f),P(-1.87f,.10f,2.37f),.10f,.07f,0x82796D);
            site.Stem(P(-2.83f,.09f,2.10f),P(-2.48f,.28f,2.37f),.046f,.012f,0x82796D);

            int[] stones={0x65747A,0x948F83,0x727E82};
            for(int i=0;i<39;i++)
            {
                float x=Next(-17,17), size=Next(.12f,.69f);
                float z=Shore(x)+Next(-.35f,2.7f);
                if(Mathf.Abs(x)<2.8f) size*=.55f;
                site.Form(P(x,-.055f,z),P(size*1.4f,size*.50f,size),stones[i%3],Next(0,6));
            }
            for(int i=0;i<90;i++)
            {
                float x=Next(-19,19),z=Shore(x)-Next(1.5f,7.9f);
                if(x*x+z*z<8.5f || Mathf.Abs(x)<3 && z>0) continue;
                site.Grass(P(x,.02f,z),Next(.23f,.62f),i%3==0?0xADA784:0x828C79,Next(0,6));
            }
            // Dark slate shelves and a small working beacon give the open water a middle distance.
            for(int i=0;i<7;i++)
            {
                float x=4.85f+i*1.3f,z=27.8f+.47f*i;
                site.Form(P(x,.15f,z),P(2.4f,.81f+i*.073f,2.3f),i%2==0?0x555472:0x715E71,.12f*i);
                site.Form(P(x,.75f+i*.065f,z+.2f),P(1.8f,.48f,1.45f),0x79785F,.21f*i);
            }
            var basePoint=P(7.6f,1.0f,29.3f);
            void Ring(float bottom,float top,float lower,float upper,int tint)
            {
                site.Stem(basePoint+Vector3.up*bottom,basePoint+Vector3.up*top,lower,upper,tint,12);
            }
            Ring(0,.24f,.98f,.92f,0x72666A);
            Ring(.24f,1.70f,.76f,.65f,0xE7C99D);
            Ring(1.70f,2.43f,.65f,.60f,0xB95849);
            Ring(2.43f,3.26f,.60f,.53f,0xE7C99D);
            Ring(3.26f,3.43f,.76f,.76f,0x414959);
            Ring(3.43f,4.12f,.45f,.45f,0xFDD58C);
            Ring(4.12f,4.55f,.66f,.05f,0x754A50);
            for(int i=0;i<8;i++){
                float a=i*Mathf.PI/4;
                var sill=basePoint+P(.46f*Mathf.Cos(a),3.43f,.46f*Mathf.Sin(a));
                site.Stem(sill,sill+Vector3.up*.69f,.031f,.031f,0x374B53,5);
            }
            site.Box(basePoint+P(0,.63f,-.69f),P(.37f,.8f,.13f),0x5F6267);
            for(int i=0;i<4;i++){
                float x=-4.6f+i*.55f,z=Shore(x)+.8f+.3f*i;
                site.Form(P(x,-.05f,z),P(.57f,.39f,.54f),i%2==0?0x566074:0x927C73,.7f*i);
            }
            if (inlet)
            {
                // A launch landing runs across the near-left shore, with vessels free to use open water beyond it.
                for (int i=0;i<30;i++)
                {
                    float z=1.08f+i*.34f;
                    site.Box(P(-3.88f,.48f,z),P(1.72f,.115f,.325f),i%4==0?0xAD8A66:0x99785D);
                }
                for (int i=0;i<5;i++)
                {
                    float z=1.33f+i*2.28f;
                    for(int side=-1;side<=1;side+=2)
                    {
                        var foot=P(-3.88f+.79f*side,-.32f,z);
                        site.Stem(foot,foot+Vector3.up*(side<0?1.62f:1.04f),.108f,.096f,0x785F51,8);
                    }
                    if(i==4) continue;
                    Vector3 a=P(-4.67f,1.14f,z), b=a+P(0,0,2.28f), mid=(a+b)*.5f-P(0,.17f,0);
                    site.Stem(a,mid,.024f,.024f,0xC8BA94,5); site.Stem(mid,b,.024f,.024f,0xC8BA94,5);
                }
                for(int i=0;i<3;i++)
                {
                    var at=P(3.45f+2.2f*i,.06f,13.82f+3.15f*i);
                    site.Form(at,P(.15f,.27f,.15f),0xCF7958,.3f*i);
                    site.Stem(at,at+Vector3.up*.55f,.013f,.011f,0xB7A879,5);
                }
            }
            if (surf)
            {
                // Uneven outcrops and isolated skerries leave open channels for the rolling water.
                var shelves=new[]{P(-4.4f,.43f,5.7f),P(-5.5f,.71f,5.8f),P(-5.03f,.58f,6.82f),
                    P(-6.48f,.55f,7.23f),P(-3.02f,.18f,5.99f),P(-4.15f,.28f,8.87f),
                    P(-9.27f,.35f,15.0f),P(10.56f,.34f,24.31f),P(11.44f,.20f,24.55f)};
                for(int i=0;i<shelves.Length;i++)
                {
                    var ledge=shelves[i];var at=P(ledge.x,-.085f,ledge.z);
                    site.Form(at,P(ledge.y*2.28f,ledge.y,ledge.y*1.38f),0x586C77,i*.64f);
                    site.Form(at+P(.58f*ledge.y,.012f,.48f*ledge.y),
                        P(1.6f*ledge.y,.70f*ledge.y,1.15f*ledge.y),0x79838B,i*.75f);
                }
            }
            return site.Finish();
        }

        private static float Shore(float x) => 3.1f+.22f*x+1.1f*Mathf.Sin(x*.19f+.28f);
    }
}
