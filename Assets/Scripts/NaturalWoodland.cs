using UnityEngine;
using static SmaAudioSpace.ListeningSiteMesh;

namespace SmaAudioSpace
{
    internal static class NaturalWoodland
    {
        private static float Channel(float z)
        {
            float d=z-6;
            return -2.15f+1.75f*(1-Mathf.Cos(d*.29f))+.49f*Mathf.Sin(d*.25f)-.015f*d;
        }
        private static float BankWidth(float z,float side)
        {
            float pool=1.04f+.43f*Mathf.Exp(-.045f*(z-6)*(z-6));
            return pool+.17f*Mathf.Sin(z*.83f+side*1.8f)+.075f*Mathf.Sin(z*1.47f+side);
        }
        internal static float Height(float x,float z,bool dry=false)
        {
            if (dry)
            {
                float trail=1.1f+.7f*Mathf.Sin(z*.27f);
                float slope=Mathf.SmoothStep(0,1,Mathf.InverseLerp(1.1f,8.0f,Mathf.Abs(x-trail)));
                return -.014f+slope*(.54f+.31f*Mathf.Sin(z*.24f+.33f*x));
            }
            float offset=x-Channel(z);
            float bank=Mathf.Abs(offset)-BankWidth(z,Mathf.Sign(offset));
            float rise=Mathf.SmoothStep(0,1,Mathf.InverseLerp(-.55f,.35f,bank));
            float far=Mathf.SmoothStep(0,1,Mathf.InverseLerp(8,28,Mathf.Sqrt(x*x+z*z)));
            return Mathf.Lerp(-.48f,-.014f+far*(.3f+.6f*Mathf.Sin(x*.11f+z*.08f)),rise);
        }

        public static GameObject Create(Transform parent,string siteId=null)
        {
            bool dry=siteId=="forest-canopy", marsh=siteId=="forest-bank";
            var site=Begin(parent,dry?"Trail beneath the canopy":marsh?"Reed bank at the woodland stream":"Stream through a woodland clearing");
            float Ground(float x,float z) => Height(x,z,dry);
            bool OnPath(float x,float z) => dry && Mathf.Abs(x-1.1f-.7f*Mathf.Sin(z*.27f))<1.65f;
            // The mesh follows the winding banks in plan. The listening path and tree roots retain a floor.
            const int rows=115,cols=66;
            Vector3 Floor(float u,float v)
            {
                float z=-37+v*82, k=u*2-1;
                float x=Channel(z)+k*(3+Mathf.Abs(k)*38);
                return P(x,Ground(x,z),z);
            }
            for(int j=0;j<rows;j++)
            for(int i=0;i<cols;i++)
            {
                float u=i/(float)cols,v=j/(float)rows;
                var a=Floor(u,v); var b=Floor(u,(j+1)/(float)rows);
                var c=Floor((i+1)/(float)cols,(j+1)/(float)rows); var d=Floor((i+1)/(float)cols,v);
                float midZ=(a.z+c.z)*.5f, offset=(a.x+c.x)*.5f-Channel(midZ);
                float inland=Mathf.Abs(offset)-BankWidth(midZ,Mathf.Sign(offset));
                float shelf=.24f+.34f*Mathf.Sin(midZ*.40f+Mathf.Sign(offset));
                int color=inland<shelf?0x9B946E:inland<1.3f?0x8A9A63:0x82995E;
                if (dry)
                {
                    float trail=1.1f+.7f*Mathf.Sin(midZ*.27f);
                    float distance=Mathf.Abs((a.x+c.x)*.5f-trail);
                    color=distance<.94f?0xB5986E:distance<1.72f?0xA69465:0x7A8957;
                }
                site.Quad(a,b,c,d,color);
            }
            if (!dry) site.Water(13,126,(u,v) =>
            {
                float z=-36+v*80;
                float k=u*2-1;
                return P(Channel(z)+k*(BankWidth(z,Mathf.Sign(k))+.30f),-.115f,z);
            },true);

            var rng=new System.Random(dry?7181:9317);
            float Next(float low,float high)=>Mathf.Lerp(low,high,(float)rng.NextDouble());
            int[] leaves={0x296552,0x5D8551,0xA4A45D,0x397B59,0x79974F};
            for(int i=0;i<123;i++)
            {
                float angle=Next(0,2*Mathf.PI),r=Next(8,37);
                float x=r*Mathf.Sin(angle),z=r*Mathf.Cos(angle);
                if((!dry && Mathf.Abs(x-Channel(z))<BankWidth(z,Mathf.Sign(x-Channel(z)))+1f) || z>0 && Mathf.Abs(x)<3.8f && z<25) continue;
                float h=Next(4.2f,9.3f),baseY=Ground(x,z);
                var foot=P(x,baseY-.03f,z); var fork=foot+P(Next(-.32f,.32f),h*.56f,Next(-.3f,.3f));
                var crown=fork+P(Next(-.3f,.3f),h*.24f,Next(-.3f,.3f));
                site.Form(foot+Vector3.up*.008f,P(h*.17f,.035f,h*.13f),0x79866B,angle);
                site.Stem(foot,fork,h*.045f,h*.022f,0x796B56);
                site.Stem(fork,crown,h*.021f,h*.008f,0x73685B);
                for(int j=0;j<3;j++)
                {
                    float a=j*2.09f+angle;
                    var centre=crown+P(h*.17f*Mathf.Sin(a),h*(j==2?.14f:-.038f),h*.16f*Mathf.Cos(a));
                    site.Stem(fork,centre,h*.018f,.026f,0x766C60,5);
                    site.Form(centre,P(h*.22f,h*.225f,h*.21f),leaves[(i+j)%leaves.Length],a,.30f);
                }
            }
            for(int i=0;i<145;i++)
            {
                float side=i%2==0?-1:1, z=Next(-18,30),x=Channel(z)+side*(BankWidth(z,side)+Next(.33f,6));
                float y=Ground(x,z);
                if(x*x+z*z<3) continue;
                if(OnPath(x,z)) continue;
                site.Grass(P(x,y,z),Next(.17f,.53f),i%3==0?0xA3AD7F:0x74916E,Next(0,6));
            }
            for(int i=0;i<(dry?0:34);i++)
            {
                float side=i%2==0?-1:1, z=Next(-14,26),x=Channel(z)+side*(BankWidth(z,side)+Next(-.33f,.40f)),s=Next(.13f,.50f);
                if(Mathf.Abs(z-6)<1 && Mathf.Abs(x+2.1f)<.7f) continue;
                site.Form(P(x,-.14f,z),P(s*1.3f,s*.49f,s),i%3==0?0x919580:0x777F77,Next(0,6));
            }
            // Varied margins break up the waterline. Leave both the marsh and the walking path open.
            for(int zBand=-3;zBand<=8;zBand++)
            for(int side=-1;side<=1;side+=2)
            {
                float z=zBand*2.8f+Next(-.6f,.6f);
                float x=Channel(z)+side*(BankWidth(z,side)+Next(.55f,1.0f));
                if(z>-1f && z<2f && Mathf.Abs(x)<2.6f) continue;
                if(OnPath(x,z)) continue;
                for(int k=0;k<7;k++)
                {
                    float px=x+Next(-.27f,.27f),pz=z+Next(-.5f,.5f);
                    site.Grass(P(px,Ground(px,pz),pz),Next(.25f,.58f),
                        k%3==0?0xC0AC77:k%3==1?0x819462:0xA2A674,Next(0,6));
                }
                if(zBand%2==0)
                {
                    float px=x+side*.6f, py=Ground(px,z);
                    site.Form(P(px,py+.22f,z),P(.68f,.42f,.92f),0x80915F,z,.27f);
                    site.Form(P(px+.35f,py+.30f,z+.28f),P(.58f,.48f,.69f),0x929F69,z+.7f,.31f);
                }
            }
            for(int k=0;k<21;k++)
            {
                float z=Next(5.5f,21), side=k%2==0?-1:1;
                float x=Channel(z)+side*Next(5.0f,10f),h=Next(.43f,1.2f);
                if(OnPath(x,z)) continue;
                site.Form(P(x,Ground(x,z)+h*.45f,z),P(h*1.45f,h*.67f,h),
                    k%3==0?0x909666:0x657F63,Next(0,6),.34f);
            }
            // This branch carries the resident birds even when no bird recording is sounding.
            var elbow=P(3.37f,.83f,6.49f); var forkPoint=P(2.67f,1.36f,6.32f); var perch=P(2,1.555f,6);
            site.Stem(P(4.16f,-.045f,6.84f),elbow,.145f,.095f,0x77695C);
            site.Stem(elbow,forkPoint,.095f,.060f,0x77695C); site.Stem(forkPoint,perch,.060f,.045f,0x82705E);
            site.Stem(perch,P(1.63f,1.59f,5.91f),.045f,.008f,0x82705E);
            site.Stem(elbow,P(2.8f,1.12f,5.83f),.047f,.009f,0x77695C);
            site.Stem(forkPoint,P(2.43f,1.78f,6.68f),.032f,.006f,0x82705E);
            // Leaning birches frame the clearing. The bright strip of ground between them is the walking path.
            Birch(site,-4.4f,5.6f,7.9f,1.85f,dry);
            Birch(site,-5.2f,6.7f,8.4f,1.26f,dry);
            Birch(site,4.75f,8.4f,8.2f,-1.24f,dry);
            Birch(site,5.1f,10.2f,7.35f,-.82f,dry);
            if (dry)
            {
                // Low interlocking crowns frame a sheltered, leaf-littered path.
                Birch(site,-2.83f,8.1f,6.95f,1.95f,true);
                Birch(site,3.9f,12.8f,7.52f,-1.85f,true);
                for (int i=0;i<120;i++)
                {
                    float z=Next(1.6f,21),x=1.1f+.7f*Mathf.Sin(z*.27f)+Next(-1.55f,1.55f);
                    var p=P(x,Ground(x,z)+.012f,z);
                    var leaf=P(Next(-.10f,.10f),0,Next(.06f,.16f));
                    int tint=i%3==0?0xA26744:i%3==1?0xB78B4D:0x97724B;
                    site.Quad(p,p+leaf*.45f+P(.034f,.007f,0),p+leaf,p+leaf*.50f-P(.032f,0,0),tint);
                }
            }
            else if (marsh)
            {
                // Reed clusters flank the stream; the open middle keeps ripples and the opposite bank in view.
                for (int i=0;i<56;i++)
                {
                    float z=Next(3.4f,18),side=i%3==0?1:-1;
                    float x=Channel(z)+side*(BankWidth(z,side)+Next(-.17f,.05f));
                    if(z<8 && side>0) continue;
                    var foot=P(x,-.16f,z);
                    float h=Next(.60f,.96f);
                    var tip=foot+P(Next(-.10f,.10f),h,Next(-.07f,.07f));
                    site.Grass(foot,h*.84f,i%2==0?0x799044:0x9B9D55,Next(0,6));
                    site.Stem(foot,tip,.010f,.007f,0x88914D,5);
                    site.Stem(tip,tip+Vector3.up*.15f,.025f,.022f,0x795E42,6);
                }
            }
            for(int i=0;i<31;i++)
            {
                float z=Next(16,36), x=Next(-19,19);
                if(Mathf.Abs(x-Channel(z))<2) continue;
                float h=Next(4.6f,9);
                var at=P(x,Ground(x,z),z);
                site.Stem(at,at+Vector3.up*h,.20f,.023f,0x635A45);
                for(int tier=0;tier<5;tier++){
                    float t=.21f+.135f*tier, r=h*(.23f-.036f*tier);
                    for(int j=0;j<9;j++){
                        float angle=j*(2*Mathf.PI/9)+.38f*tier+.29f*i;
                        var outwards=P(Mathf.Sin(angle),0,Mathf.Cos(angle));
                        var side=P(outwards.z,0,-outwards.x);
                        float length=r*(.80f+.19f*Mathf.Sin(j*2.3f+i+tier));
                        var root=at+P(.06f*tier,h*(t+.25f),0);
                        var tip=at+outwards*length+Vector3.up*(h*t+.18f*Mathf.Sin(j*2.9f));
                        var bough=Vector3.Lerp(tip,root,.30f);
                        site.Tri(root,bough-side*length*.33f,tip,0x3C785B);
                        site.Tri(root,tip,bough+side*length*.37f,tier%2==0?0x386C55:0x477E5D);
                        site.Tri(root,bough+side*length*.37f,at+Vector3.up*(h*t),0x386954);
                    }
                }
            }
            for(int i=0;i<42;i++)
            {
                float z=Next(1.3f,15), side=i%2==0?1:-1;
                float x=Channel(z)+side*(BankWidth(z,side)+Next(.34f,1.8f));
                if((Mathf.Abs(x)<1.3f && z<7) || z>4.8f && z<7 && x>1 && x<3.2f) continue;
                if(OnPath(x,z)) continue;
                Fern(site,P(x,Ground(x,z)-.015f,z),Next(.28f,.66f),Next(0,6));
            }
            return site.Finish();
        }
        // Pale peeling bark, a split crown and spars of leaves distinguish these mature trunks from the far canopy.
        private static void Birch(ListeningSiteMesh m,float x,float z,float h,float lean,bool dry)
        {
            var foot=P(x,Height(x,z,dry),z);
            Vector3 Axis(float t)=>foot+P(lean*(.25f*t+.75f*t*t),h*t,.43f*t*t);
            float Radius(float t)=>.23f*(1-.82f*t);
            for(int i=0;i<5;i++)
                m.Stem(Axis(i/5f),Axis((i+1)/5f),Radius(i/5f),Radius((i+1)/5f),i==0?0xADA88F:0xE0CEAA,9);
            for(int i=0;i<18;i++)
            {
                float t=.054f+i*.047f, angle=i*2.399f;
                var c=Axis(t); float r=Radius(t)+.006f;
                Vector3 Edge(float a)=>c+P(r*Mathf.Cos(a),0,r*Mathf.Sin(a));
                m.Tri(Edge(angle-.86f),Edge(angle+.79f),Edge(angle)+P(0,.044f+.025f*(i%3),0),0x676756);
            }
            for(int j=0;j<6;j++)
            {
                float a=2.40f*j+.22f*x, t=.40f+.083f*j;
                var split=Axis(t); var elbow=split+P(.67f*Mathf.Sin(a),.42f,.61f*Mathf.Cos(a));
                var tip=elbow+P(1.34f*Mathf.Sin(a),1.01f,1.19f*Mathf.Cos(a));
                m.Stem(split,elbow,.089f,.061f,0xC7BC97); m.Stem(elbow,tip,.061f,.019f,0x9F9979,6);
                for(int k=0;k<4;k++){
                    var b=tip+P(.56f*Mathf.Cos(2.4f*k+a),.38f*(k%2),.57f*Mathf.Sin(2.4f*k+a));
                    m.Form(b,P(.91f,.41f,.72f),k%2==0?0x9DAB57:0x73954F,k+a,.30f);
                }
            }
        }

        private static void Fern(ListeningSiteMesh m,Vector3 foot,float size,float angle)
        {
            for(int j=0;j<7;j++)
            {
                float a=angle+j*2.4f;
                var axis=P(Mathf.Sin(a),0,Mathf.Cos(a)); var cross=P(axis.z,0,-axis.x);
                Vector3 Spine(float t)=>foot+size*(axis*t*.86f+Vector3.up*(.25f*t+.48f*Mathf.Sin(t*2.2f)));
                for(int k=0;k<5;k++)
                {
                    float t=.13f+.16f*k; var s=Spine(t);
                    m.Tri(s-cross*.012f,s+cross*.012f,Spine(t+.21f),0x7E9856,.24f);
                    for(int side=-1;side<=1;side+=2){
                        var tip=s+size*(cross*side*(.17f-.023f*k)+axis*.20f+Vector3.up*.11f);
                        m.Tri(s,Spine(t+.14f),tip,side==1?0x6D984F:0x8CA65A,.34f);
                    }
                }
            }
        }
    }
}
