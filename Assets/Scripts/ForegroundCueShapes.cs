using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SmaAudioSpace
{
    internal enum ForegroundMotion
    {
        Fly, Land, Perch, Marsh, Grass, Branch, Steps, Cycle, Ride, Drive, Rail, RailDoor,
        Door, Lever, Vending, Coin, Surf, Current, Bubbles, Launch
    }

    // All dimensions are metres. The shore, bank, path, rails and shopfront use the same
    // local coordinates as their environments. Animation is evaluated from playback time.
    internal sealed class ForegroundCueShapes : MonoBehaviour
    {
        // Unity invokes MonoBehaviour field initializers on its loading thread.
        // Native handles are acquired only when the main thread prepares or poses a resident.
        [SerializeField, HideInInspector] private Mesh mesh;
        private MeshRenderer surface;
        private MaterialPropertyBlock poseBlock;

        private static (string, ForegroundMotion) Source(string id) => id switch
        {
            "nessti-bat" => ("蝙蝠", ForegroundMotion.Fly),
            "nessti-cricket" => ("蟋蟀", ForegroundMotion.Grass),
            "nessti-owl" => ("猫头鹰", ForegroundMotion.Perch),
            "nessti-pigeon" => ("鸽子", ForegroundMotion.Perch),
            "aad-349" => ("鸽子落地", ForegroundMotion.Land),
            "aad-175" => ("夜莺", ForegroundMotion.Perch),
            "aad-370" => ("知更鸟", ForegroundMotion.Perch),
            "nessti-frog" => ("蛙鸣", ForegroundMotion.Marsh),
            "naturalistic-oa23" => ("蛙鸣 OA23", ForegroundMotion.Marsh),
            "naturalistic-oa25" => ("蛙鸣 OA25", ForegroundMotion.Marsh),
            "aad-202" => ("池塘蛙声", ForegroundMotion.Marsh),
            "aad-001" => ("树枝吱响", ForegroundMotion.Branch),
            "nessti-footsteps" => ("脚步", ForegroundMotion.Steps),
            "nessti-bicycle" => ("自行车", ForegroundMotion.Cycle),
            "aad-529" => ("自行车滑行", ForegroundMotion.Cycle),
            "naturalistic-tr25" => ("摩托车引擎", ForegroundMotion.Ride),
            "naturalistic-tr26" => ("摩托车驶远", ForegroundMotion.Ride),
            "aad-413" => ("摩托车驶过", ForegroundMotion.Ride),
            "aad-577" => ("轿车减速", ForegroundMotion.Drive),
            "naturalistic-tr24" => ("汽艇离岸", ForegroundMotion.Launch),
            "nessti-train" => ("列车", ForegroundMotion.Rail),
            "aad-038" => ("地铁列车", ForegroundMotion.Rail),
            "aad-218" => ("列车车门", ForegroundMotion.RailDoor),
            "aad-317" => ("货运列车", ForegroundMotion.Rail),
            "nessti-door" => ("开合的门", ForegroundMotion.Door),
            "nessti-doorknob" => ("门把手", ForegroundMotion.Lever),
            "nessti-coin" => ("硬币", ForegroundMotion.Coin),
            "naturalistic-me20" => ("自动售货机", ForegroundMotion.Vending),
            "nessti-ocean" => ("海浪", ForegroundMotion.Surf),
            "aad-147" => ("拍岸水声", ForegroundMotion.Surf),
            "aad-687" => ("崖下海浪", ForegroundMotion.Surf),
            "aad-737" => ("海湾岸浪", ForegroundMotion.Surf),
            "naturalistic-nw1" => ("轻柔溪流", ForegroundMotion.Current),
            "naturalistic-nw2" => ("湍急河流", ForegroundMotion.Current),
            "nessti-waterbubbling" => ("水泡", ForegroundMotion.Bubbles),
            _ => (id ?? "前景声音", ForegroundMotion.Grass)
        };

        public static string Label(string clipId) => Source(clipId).Item1;
        public static ForegroundMotion MotionFor(string clipId) => Source(clipId).Item2;

        // Several recordings describe the same physical source (e.g. different calls from
        // the marsh). They drive a single resident instead of placing duplicate models.
        internal static string ResidentId(string clipId) => clipId switch
        {
            "aad-202" or "naturalistic-oa23" or "naturalistic-oa25" => "nessti-frog",
            "aad-175" => "aad-370",
            "aad-737" or "aad-687" or "aad-147" => "nessti-ocean",
            "naturalistic-nw2" => "naturalistic-nw1",
            "aad-529" => "nessti-bicycle",
            "naturalistic-tr26" or "aad-413" => "naturalistic-tr25",
            "aad-038" or "aad-218" => "nessti-train",
            "nessti-doorknob" => "nessti-door",
            "nessti-coin" => "naturalistic-me20",
            _ => clipId
        };

        internal static ForegroundCueShapes Create(string id, Transform parent, Material material)
        {
            var model = new Model();
            var motion = MotionFor(id);
            switch (motion)
            {
                case ForegroundMotion.Fly: case ForegroundMotion.Land: case ForegroundMotion.Perch: model.Bird(id); break;
                case ForegroundMotion.Marsh: case ForegroundMotion.Bubbles: model.Pond(id); break;
                case ForegroundMotion.Surf: case ForegroundMotion.Current: model.Crest(id); break;
                case ForegroundMotion.Grass: model.Grass(.32f); break;
                case ForegroundMotion.Branch: model.Leaves(); break;
                case ForegroundMotion.Steps: model.Person(false, false); break;
                case ForegroundMotion.Cycle: case ForegroundMotion.Ride: model.Bike(id); break;
                case ForegroundMotion.Drive: model.Car(); break;
                case ForegroundMotion.Launch: model.Launch(); break;
                case ForegroundMotion.Rail: model.Coach(id); break;
                case ForegroundMotion.Door: model.DoorLeaf(); break;
                case ForegroundMotion.Vending: model.Vending(); break;
                default: throw new ArgumentException("Unknown resident " + id, nameof(id));
            }
            var obj = new GameObject(id);
            obj.transform.SetParent(parent, false);
            var shape = obj.AddComponent<ForegroundCueShapes>();
            shape.mesh = model.Finish(id);
            obj.AddComponent<MeshFilter>().sharedMesh = shape.mesh;
            shape.surface = obj.AddComponent<MeshRenderer>();
            shape.surface.sharedMaterial = material;
            bool casts = motion is ForegroundMotion.Steps or ForegroundMotion.Cycle or ForegroundMotion.Ride
                or ForegroundMotion.Drive or ForegroundMotion.Rail or ForegroundMotion.Launch or ForegroundMotion.Vending;
            shape.surface.shadowCastingMode = casts ? ShadowCastingMode.On : ShadowCastingMode.Off;
            shape.surface.receiveShadows = false;
            return shape;
        }

        internal void SetPose(float activity, float clock, Vector4 fixture)
        {
            if (!surface) surface = GetComponent<MeshRenderer>();
            if (!surface) return;
            poseBlock ??= new MaterialPropertyBlock();
            poseBlock.SetVector("_Pose", new Vector4(activity, clock, 0, 0));
            poseBlock.SetVector("_Fixture", fixture);
            surface.SetPropertyBlock(poseBlock);
        }

        private void OnDestroy()
        {
            if (mesh) Destroy(mesh);
        }

        private sealed class Model
        {
            private const int Bark = 0x534B3E, Leaf = 0x647355, Dark = 0x303938, Steel = 0x84908B;
            private const int Glass = 0x25363E, CoachPaint = 0xDDC39B, CarPaint = 0x427C78;
            private const int BrightGlass = 0x90AA9D, Lamp = 0xFFE5B8, Trim = 0x313A3B;
            private const int CabinetPanel = 0xB97359, DoorPanel = 0x487B71;
            private const int Foam = 0xD3DCCE, Reed = 0xA49A57, Plumage = 0x726956;
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Color32> colors = new List<Color32>();
            private readonly List<Vector2> rig = new List<Vector2>();
            private readonly List<Vector2> finish = new List<Vector2>();
            private readonly List<int> indices = new List<int>();
            private static Vector3 V(float x,float y,float z) => new Vector3(x,y,z);
            private void Face(Vector3 a,Vector3 b,Vector3 c,int color,int joint=0,float wa=0,float wb=0,float wc=0)
            {
                int i=vertices.Count;
                var shade=new Color32((byte)(color>>16),(byte)(color>>8),(byte)color,255);
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                colors.Add(shade); colors.Add(shade); colors.Add(shade);
                float surface=color==Glass || color==BrightGlass?1:color==Steel?2:color==CoachPaint || color==CarPaint?3:
                    color==Lamp?4:color==CabinetPanel?5:color==DoorPanel?6:0;
                Vector2 response=new Vector2(surface,0);
                finish.Add(response); finish.Add(response); finish.Add(response);
                rig.Add(new Vector2(joint,wa)); rig.Add(new Vector2(joint,wb)); rig.Add(new Vector2(joint,wc));
                indices.Add(i); indices.Add(i+1); indices.Add(i+2);
            }
            private void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,int color,int joint=0,float start=0,float end=0)
            {
                Face(a,b,c,color,joint,start,start,end);
                Face(a,c,d,color,joint,start,end,end);
            }

            // Elliptical sections give wings, torsos and vehicles tapered profiles.
            private void Hull(float[] z,float[] y,float[] width,float[] height,int color,int sides=12,int joint=0,float weight=0)
            {
                Vector3 Point(int section,int i)
                {
                    float a=2*Mathf.PI*i/sides;
                    return V(width[section]*Mathf.Cos(a),y[section]+height[section]*Mathf.Sin(a),z[section]);
                }
                for(int n=0;n<z.Length-1;n++) for(int i=0;i<sides;i++)
                    Quad(Point(n,i),Point(n,i+1),Point(n+1,i+1),Point(n+1,i),color,joint,weight,weight);
                for(int i=0;i<sides;i++)
                {
                    Face(V(0,y[0],z[0]),Point(0,i+1),Point(0,i),color,joint,weight,weight,weight);
                    int n=z.Length-1;
                    Face(V(0,y[n],z[n]),Point(n,i),Point(n,i+1),color,joint,weight,weight,weight);
                }
            }
            public void Ellipsoid(Vector3 p,Vector3 r,int color,int joint=0,float weight=0)
            {
                const int sides=12,rings=6;
                Vector3 At(int ring,int lon)
                {
                    float a=Mathf.PI*(ring/(float)rings-.5f), b=2*Mathf.PI*lon/sides;
                    return p+Vector3.Scale(r,V(Mathf.Cos(a)*Mathf.Cos(b),Mathf.Sin(a),Mathf.Cos(a)*Mathf.Sin(b)));
                }
                for(int j=0;j<rings;j++) for(int i=0;i<sides;i++)
                    Quad(At(j,i),At(j+1,i),At(j+1,i+1),At(j,i+1),color,joint,weight,weight);
            }
            public void Box(Vector3 p,Vector3 size,int color,int joint=0,float weight=0)
            {
                Vector3 At(int i) => p+Vector3.Scale(size,V((i&1)-.5f,((i>>1)&1)-.5f,((i>>2)&1)-.5f));
                void Side(int a,int b,int c,int d) => Quad(At(a),At(b),At(c),At(d),color,joint,weight,weight);
                Side(0,2,3,1); Side(4,5,7,6); Side(0,4,6,2); Side(1,3,7,5); Side(0,1,5,4); Side(2,6,7,3);
            }
            private void Stem(Vector3 a,Vector3 b,float ra,float rb,int color,int joint=0,float wa=0,float wb=0)
            {
                Vector3 forward=(b-a).normalized;
                Vector3 right=Vector3.Cross(forward,Mathf.Abs(forward.y)>.85f?Vector3.forward:Vector3.up).normalized;
                Vector3 up=Vector3.Cross(forward,right);
                Vector3 Radial(int i){float t=2*Mathf.PI*i/8; return right*Mathf.Cos(t)+up*Mathf.Sin(t);}
                for(int i=0;i<8;i++)
                {
                    var u=Radial(i); var v=Radial(i+1);
                    Quad(a+ra*u,a+ra*v,b+rb*v,b+rb*u,color,joint,wa,wb);
                }
            }
            public Mesh Finish(string name)
            {
                var mesh=new Mesh { name="Habitat source · "+name };
                mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetUVs(0,rig); mesh.SetUVs(1,finish); mesh.SetTriangles(indices,0);
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                // Allow shader-deformed limbs, fixtures and crests to cross their bind-pose bounds.
                var bounds=mesh.bounds; bounds.Expand(new Vector3(2,1.5f,4)); mesh.bounds=bounds;
                return mesh;
            }
            public void Bird(string id)
            {
                bool owl=id=="nessti-owl", bat=id=="nessti-bat", pigeon=id=="nessti-pigeon" || id=="aad-349";
                bool spread=bat || id=="aad-349";
                float s=owl?1.42f:pigeon?1.08f:bat?.75f:.72f;
                int feather=bat?0x433D39:owl?0x706752:pigeon?0x788186:Plumage;
                Vector3 P(float x,float y,float z)=>s*V(x,y,z);
                Ellipsoid(P(0,.13f,-.012f),P(.085f,owl?.145f:.104f,.145f),feather);
                Ellipsoid(P(0,owl?.285f:.226f,.095f),P(owl?.109f:.067f,.071f,.077f),feather);
                if(id=="aad-370") Ellipsoid(P(0,.176f,.094f),P(.059f,.066f,.054f),0xA2734D);
                Stem(P(0,.221f,.146f),P(0,.20f,.209f),.023f*s,.002f,0x54554A);
                if(!bat)
                {
                    Quad(P(-.041f,.126f,-.085f),P(.041f,.126f,-.085f),P(.060f,.105f,-.247f),P(-.060f,.105f,-.247f),feather);
                    foreach(int side in new[]{-1,1})
                    {
                        Stem(P(side*.029f,.059f,.016f),P(side*.033f,.008f,.034f),.006f*s,.005f*s,0x71695D);
                        Stem(P(side*.033f,.008f,.034f),P(side*.037f,.004f,.074f),.005f*s,.001f,0x71695D);
                    }
                }
                else foreach(int side in new[]{-1,1})
                    Face(P(side*.04f,.247f,.101f),P(side*.089f,.321f,.07f),P(side*.071f,.237f,.063f),feather);
                foreach(int side in new[]{-1,1})
                {
                    if(!bat)
                    {
                        float eyeY=owl?.298f:.233f;
                        if(owl) Ellipsoid(P(side*.055f,eyeY,.148f),P(.045f,.044f,.022f),0xD4B784);
                        Ellipsoid(P(side*(owl?.056f:.044f),eyeY,.16f),P(.013f,.015f,.014f),0x373B37);
                    }
                    if(!spread)
                    {
                        Ellipsoid(P(side*.062f,.143f,-.045f),P(.031f,.060f,.127f),pigeon?0x627075:feather);
                        continue;
                    }
                    var root=P(side*.048f,.17f,.060f);
                    var elbow=P(side*.207f,.21f,.114f);
                    var tip=P(side*.39f,.224f,.007f);
                    var wrist=P(side*.19f,.171f,-.068f);
                    Face(root,elbow,wrist,feather,2,0,.080f*s,.058f*s);
                    Face(elbow,tip,wrist,feather,2,.080f*s,.211f*s,.058f*s);
                    var inner=P(side*.042f,.13f,-.088f);
                    Face(root,wrist,inner,feather,2,0,.058f*s,.015f*s);
                    for(int i=0;i<5;i++)
                    {
                        float f=i/5f;
                        var a=Vector3.Lerp(wrist,tip,f); var b=Vector3.Lerp(wrist,tip,(i+1)/5f);
                        var end=a+P(side*.032f,0,bat?-.026f:-.076f+.035f*f);
                        Face(a,b,end,feather,2,.060f*s+f*.13f*s,.085f*s+f*.13f*s,.065f*s+f*.13f*s);
                    }
                }
            }

            public void Grass(float height)
            {
                // A small field cricket rests on the grassy bank; its call also stirs the stem tips.
                Ellipsoid(V(.047f,.024f,.012f),V(.019f,.019f,.047f),0x534A3C);
                Ellipsoid(V(.048f,.037f,.050f),V(.015f,.017f,.016f),0x554A37);
                for(int side=-1;side<=1;side+=2)
                {
                    Vector3 knee=V(.047f+side*.036f,.046f,.001f);
                    Stem(V(.047f+side*.012f,.026f,.017f),knee,.006f,.005f,0x685D3E);
                    Stem(knee,V(.047f+side*.049f,.007f,-.039f),.004f,.002f,0x685D3E);
                }
                for(int i=0;i<29;i++)
                {
                    float a=i*2.39996f, r=.13f*Mathf.Sqrt(i/29f);
                    var p=V(r*Mathf.Cos(a),0,r*Mathf.Sin(a));
                    float h=height*(.56f+.42f*Mathf.Abs(Mathf.Sin(i*8.1f)));
                    var knee=p+V(.025f*Mathf.Cos(a),.59f*h,.026f*Mathf.Sin(a));
                    var tip=p+V(.15f*Mathf.Cos(a),h,.15f*Mathf.Sin(a));
                    Vector3 width=V(-.011f*Mathf.Sin(a),0,.011f*Mathf.Cos(a));
                    Quad(p-width,p+width,knee+width*.64f,knee-width*.64f,i%4==0?Reed:Leaf,1,0,.27f);
                    Face(knee-width*.64f,knee+width*.64f,tip,i%4==0?Reed:Leaf,1,.27f,.27f,1);
                }
            }

            public void Leaves()
            {
                for(int i=0;i<11;i++)
                {
                    float t=(i+1)/11f;
                    Vector3 a=V(.85f*t,.25f*t,.2f*t),b=a+V(.10f,.045f,(i%2==0?1:-1)*.17f);
                    Stem(a,b,.006f,.002f,Bark,1,t*.40f,t*.67f);
                    for(int k=0;k<4;k++)
                    {
                        Vector3 p=Vector3.Lerp(a,b,.28f+.22f*k);
                        Vector3 tip=p+V(.029f,-.058f-.023f*t,(k%2==0?1:-1)*.062f);
                        Vector3 rim=Vector3.Lerp(p,tip,.44f);
                        Quad(p,rim+V(.025f,0,0),tip,rim-V(.019f,0,0),k%3==0?0x82916B:Leaf,1,t*.45f,t);
                    }
                }
                Stem(V(0,0,0),V(.86f,.25f,.20f),.027f,.006f,Bark,1,0,.5f);
            }

            public void Pond(string id)
            {
                bool bubbles=id=="nessti-waterbubbling";
                float spread=id=="naturalistic-oa23"?.67f:id=="naturalistic-oa25"?.49f:id=="aad-202"?.74f:bubbles?.63f:.52f;
                for(int n=0;n<6;n++)
                {
                    float phase=(n%3)/3f, start=n*1.86f, length=n%2==0?2.88f:2.14f;
                    for(int i=0;i<30;i++)
                    {
                        float a=start+length*i/30f,b=start+length*(i+1)/30f;
                        Vector3 At(float angle,float off) => V(Mathf.Cos(angle)*(spread+off),.004f+n*.0006f,
                            Mathf.Sin(angle)*(spread+off)*.77f);
                        float w=.016f*(.2f+Mathf.Sin(Mathf.PI*(i+.5f)/30));
                        Quad(At(a,-w),At(a,w),At(b,w),At(b,-w),n%2==0?0xA5ADA0:0x879B91,3,phase,phase);
                    }
                }
                if(bubbles)
                {
                    // A submerged stone anchors the bubbling spring even while the water is still.
                    Ellipsoid(V(.11f,-.032f,.02f),V(.20f,.065f,.13f),0x646F69);
                    return;
                }
                // Only the back and snout break the waterline. The widening disturbance carries the call.
                int skin=id=="naturalistic-oa25"?0x767653:0x5F6850;
                Ellipsoid(V(.01f,.012f,0),V(.061f,.031f,.105f),skin);
                Ellipsoid(V(.006f,.024f,.069f),V(.051f,.032f,.048f),skin);
                Ellipsoid(V(.007f,.030f,.098f),V(.036f,.027f,.028f),0xA6A476,13,1);
            }

            public void Crest(string id)
            {
                bool stream=id=="naturalistic-nw1" || id=="naturalistic-nw2";
                float width=stream?(id.EndsWith("2",StringComparison.Ordinal)?.85f:.55f):
                    id=="aad-687"?2.45f:id=="aad-737"?1.42f:id=="aad-147"?1.2f:1.94f;
                float salt=id=="aad-687"?1.6f:id=="aad-737"?2.3f:id=="aad-147"?.4f:3.2f;
                for(int band=0;band<4;band++) for(int j=0;j<5;j++)
                {
                    float phase=band*.25f;
                    float start=(j*.41f-1f)+.07f*Mathf.Sin(j*7+band+salt);
                    float length=.18f+.22f*Mathf.Abs(Mathf.Sin(.81f*j+band+salt));
                    for(int i=0;i<12;i++)
                    {
                        float t=i/12f, t1=(i+1)/12f;
                        Vector3 At(float f,float edge)
                        {
                            float x=(start+length*f)*width;
                            float z=band*.18f + .10f*Mathf.Sin(x*2.4f+salt)+.05f*Mathf.Sin(7*x+j)+.027f*Mathf.Sin(13*x+salt);
                            float thickness=(stream?.014f:.032f)*Mathf.Sin(Mathf.PI*f);
                            return V(x,.002f*band,z+edge*thickness);
                        }
                        Quad(At(t,-1),At(t,1),At(t1,1),At(t1,-1),band%2==0?Foam:0x95AAA5,stream?11:4,phase,phase);
                    }
                }
            }
            // Local +Z is the direction of travel. Each tyre sits on the actual road or rail.
            private void Wheel(Vector3 p,float radius,float tyre,bool spokes)
            {
                Vector3 At(int i){float a=i*Mathf.PI/12; return p+V(0,radius*Mathf.Cos(a),radius*Mathf.Sin(a));}
                for(int i=0;i<24;i++)
                {
                    Stem(At(i),At(i+1),tyre,tyre,Dark);
                    if(spokes && i%3==0) Stem(p,At(i),.004f,.003f,Steel);
                }
            }

            public void Person(bool riding,bool motor)
            {
                int coat=motor?0x435A69:riding?0xBF8A41:0xB5654B;
                const int Trousers=0x454B50, Hair=0x48433C;
                float hipY=riding?.93f:.92f;
                Vector3 hips=V(0,hipY,-.07f),shoulders=hips+V(0,riding?.416f:.52f,riding?.18f:.025f);
                Stem(hips,shoulders,.135f,.162f,coat);
                Ellipsoid(hips,V(.134f,.082f,.095f),Trousers);
                var head=shoulders+V(0,.169f,.022f);
                Ellipsoid(head,V(.09f,.125f,.096f),0x947E69);
                Ellipsoid(head+V(0,.048f,-.004f),V(.095f,.092f,.099f),motor?0x5C6562:Hair);
                if(!riding){
                    // Cross-body strap, field satchel, scarf and collar give this listener a readable silhouette at eye height.
                    var bag=hips+V(-.139f,.074f,-.088f);
                    Ellipsoid(bag,V(.076f,.137f,.119f),0x586E66);
                    Box(bag+V(-.046f,.044f,0),V(.08f,.112f,.19f),0x728477);
                    Stem(shoulders+V(.103f,-.013f,-.102f),bag+V(0,.091f,-.023f),.022f,.022f,0x514E48);
                    Stem(shoulders+V(.103f,-.013f,.041f),bag+V(.011f,.079f,.081f),.020f,.020f,0x594E45);
                    Ellipsoid(shoulders+V(0,.029f,.010f),V(.119f,.050f,.115f),0xC49255);
                    Ellipsoid(head+V(0,.075f,0),V(.104f,.071f,.105f),0x566A69);
                    Ellipsoid(head+V(0,.053f,-.003f),V(.111f,.025f,.108f),0x607B76);
                }
                foreach(int side in new[]{-1,1})
                {
                    var h=hips+V(.073f*side,0,0);
                    var knee=riding?h+V(.067f*side,-.22f,.30f):h+V(side*.019f,-.39f,side*.059f+.012f);
                    var foot=riding?knee+V(0,-.37f,-.105f):knee+V(side*.023f,-.446f,side*.046f-.013f);
                    int joint=riding?6:5;
                    float swing=motor?0:side*(riding?.126f:.278f);
                    Stem(h,knee,.075f,.056f,Trousers,joint,0,swing*.55f);
                    Stem(knee,foot,.053f,.044f,Trousers,joint,swing*.55f,swing);
                    Ellipsoid(foot-V(0,.021f,-.043f),V(.052f,.045f,.119f),Dark,joint,swing);
                    var top=shoulders+V(.145f*side,-.012f,0);
                    var elbow=top+V(.048f*side,-.235f,riding?.159f:side*.048f-.03f);
                    var wrist=elbow+V(.016f*side,riding?-.04f:-.19f,riding?.24f:.089f-side*.035f);
                    float arm=riding?0:-swing*.60f;
                    Stem(top,elbow,.059f,.046f,coat,5,0,arm*.52f);
                    Stem(elbow,wrist,.046f,.033f,coat,5,arm*.52f,arm);
                    Ellipsoid(wrist,V(.039f,.055f,.038f),motor?Dark:0x937D68,5,arm);
                }
            }

            public void Bike(string id)
            {
                bool motor=MotionFor(id)==ForegroundMotion.Ride;
                float radius=motor?.295f:.31f, length=motor?.72f:.55f;
                foreach(int side in new[]{-1,1})
                {
                    Wheel(V(0,radius+(motor?.070f:.022f),side*length),radius,motor?.070f:.022f,true);
                    Stem(V(.052f*side,.31f,-length),V(.052f*side,.84f,-.07f),.017f,.017f,Dark);
                    Stem(V(.052f*side,.31f,-length),V(.052f*side,.34f,.035f),.018f,.019f,Dark);
                    Stem(V(.052f*side,.31f,length),V(.052f*side,.89f,.37f),motor?.030f:.017f,.020f,Steel);
                }
                Stem(V(0,.34f,.035f),V(0,.84f,-.07f),.026f,.023f,0x4B605D);
                Stem(V(0,.34f,.035f),V(0,.88f,.37f),.027f,.024f,0x4B605D);
                Stem(V(0,.84f,-.07f),V(0,.88f,.37f),.024f,.020f,0x4B605D);
                Stem(V(0,.88f,.37f),V(0,1.085f,.51f),.020f,.022f,Steel);
                Stem(V(-.23f,1.06f,.51f),V(.23f,1.06f,.51f),.019f,.019f,Dark);
                Ellipsoid(V(0,.868f,-.14f),V(motor?.15f:.085f,.047f,.15f),Dark);
                if(motor)
                {
                    int enamel=id=="naturalistic-tr26"?0x556774:id=="aad-413"?0x737262:0x715649;
                    Ellipsoid(V(0,.70f,.13f),V(.195f,.155f,.296f),enamel);
                    Box(V(0,.43f,.08f),V(.31f,.24f,.33f),Dark);
                    Stem(V(.17f,.34f,.10f),V(.19f,.34f,-.58f),.056f,.067f,Steel);
                    Ellipsoid(V(0,.90f,.48f),V(.097f,.087f,.056f),0xC7BDA3);
                }
                Person(true,motor);
            }

            // Rounded rectangular carriage sections, taken around the longitudinal axis.
            private void Shell(float[] z,float[] floor,float[] roof,float[] halfWidth,int color)
            {
                Vector3 At(int section,int corner)
                {
                    float w=halfWidth[section], low=floor[section],high=roof[section];
                    float bevel=Mathf.Min((high-low)*.24f,w*.22f);
                    switch(corner%8)
                    {
                        case 0:return V(w-bevel,low,z[section]); case 1:return V(w,low+bevel,z[section]);
                        case 2:return V(w,high-bevel,z[section]); case 3:return V(w-bevel,high,z[section]);
                        case 4:return V(-w+bevel,high,z[section]); case 5:return V(-w,high-bevel,z[section]);
                        case 6:return V(-w,low+bevel,z[section]); default:return V(-w+bevel,low,z[section]);
                    }
                }
                for(int i=0;i<8;i++)
                {
                    int end=z.Length-1;
                    for(int n=0;n<end;n++) Quad(At(n,i),At(n,i+1),At(n+1,i+1),At(n+1,i),color);
                    Face(At(0,i+1),At(0,i),V(0,.5f*(floor[0]+roof[0]),z[0]),color);
                    Face(At(end,i),At(end,i+1),V(0,.5f*(floor[end]+roof[end]),z[end]),color);
                }
            }

            public void Car()
            {
                Shell(new[]{-2.12f,-1.82f,-1.12f,1.26f,1.86f,2.08f},new[]{.46f,.31f,.31f,.31f,.36f,.42f},
                    new[]{.82f,.97f,1.04f,.99f,.86f,.76f},new[]{.69f,.84f,.895f,.895f,.82f,.69f},CarPaint);
                Shell(new[]{-1.61f,-.93f,.44f,1.19f},new[]{.94f,.95f,.95f,.95f},
                    new[]{.98f,1.45f,1.47f,.99f},new[]{.78f,.71f,.70f,.79f},Glass);
                Box(V(0,1.46f,-.22f),V(1.16f,.041f,1.27f),CarPaint);
                foreach(int side in new[]{-1,1})
                {
                    Stem(V(side*.754f,.98f,-.22f),V(side*.676f,1.44f,-.22f),.027f,.024f,Dark);
                    Stem(V(side*.868f,.58f,-1.63f),V(side*.868f,.60f,1.62f),.013f,.011f,Steel);
                    Box(V(side*.892f,.91f,-.17f),V(.032f,.032f,.15f),Steel);
                    Ellipsoid(V(side*.903f,1.02f,.62f),V(.124f,.068f,.099f),CarPaint);
                    foreach(int axle in new[]{-1,1})
                    {
                        var hub=V(side*.812f,.327f,axle*1.29f);
                        Ellipsoid(hub,V(.105f,.326f,.326f),Dark);
                        Ellipsoid(hub+V(side*.098f,0,0),V(.018f,.172f,.172f),Steel);
                        Ellipsoid(hub+V(side*.114f,0,0),V(.007f,.069f,.069f),Trim);
                    }
                    Box(V(side*.55f,.70f,2.077f),V(.29f,.091f,.021f),Lamp);
                    Box(V(side*.55f,.72f,-2.121f),V(.27f,.094f,.024f),0x8B6054);
                }
                Box(V(0,.56f,2.084f),V(.68f,.15f,.015f),Trim);
                Box(V(0,.47f,2.098f),V(.28f,.077f,.019f),0xACAEA0);
                Box(V(0,.57f,-2.129f),V(.30f,.084f,.018f),0xB5B2A0);
            }

            public void Launch()
            {
                Hull(new[]{-1.85f,-1.53f,-.2f,1.12f,1.85f},new[]{.10f,.08f,.09f,.13f,.25f},
                    new[]{.62f,.76f,.79f,.49f,.018f},new[]{.21f,.26f,.29f,.31f,.10f},0xB0634D);
                Ellipsoid(V(0,.246f,-.08f),V(.67f,.075f,1.52f),0x6B7770);
                Box(V(0,.47f,-.02f),V(.66f,.29f,.41f),0x92988C);
                for(int side=-1;side<=1;side+=2){
                    for(int end=-1;end<=1;end+=2)
                        Stem(V(side*.40f,.31f,end*.53f-.17f),V(side*.36f,1.01f,end*.43f-.17f),.024f,.024f,Trim);
                    Stem(V(side*.36f,.95f,.27f),V(side*.36f,.95f,-.62f),.026f,.026f,Trim);
                    Stem(V(side*.735f,.18f,-1.38f),V(side*.75f,.21f,-.23f),.027f,.027f,0xEFCD90);
                }
                Box(V(0,1.04f,-.17f),V(.95f,.072f,1.18f),0xE5C48C);
                Box(V(0,.74f,.30f),V(.74f,.38f,.037f),Glass);
                Box(V(0,.53f,.33f),V(.80f,.13f,.09f),0xEBCAA3);
                Box(V(0,.23f,-1.88f),V(.33f,.48f,.34f),Dark);
            }

            public void Coach(string id)
            {
                bool freight=id=="aad-317";
                float len=freight?6.45f:7.9f;
                Box(V(0,.65f,0),V(1.67f,.36f,2*len-1.72f),Trim);
                Box(V(0,.43f,.26f),V(1.80f,.29f,3.65f),0x4D5350);
                foreach(int axle in new[]{-1,1})
                {
                    float at=axle*(len-2.16f);
                    Box(V(0,.515f,at),V(1.91f,.285f,1.91f),0x3C4140);
                    foreach(int wheel in new[]{-1,1})foreach(int side in new[]{-1,1})
                        Ellipsoid(V(side*.7175f,.39f,at+wheel*.56f),V(.108f,.39f,.39f),Dark);
                }
                if(freight)
                {
                    Shell(new[]{-len,-len+.19f,len-.19f,len},new[]{.85f,.80f,.80f,.85f},
                        new[]{3.45f,3.56f,3.56f,3.45f},new[]{1.18f,1.27f,1.27f,1.18f},0x785C4A);
                    for(int side=-1;side<=1;side+=2)
                        for(float z=-len+.43f;z<len-.4f;z+=.42f)
                            Box(V(side*1.272f,2.19f,z),V(.042f,2.23f,.057f),0x5F4D42);
                    return;
                }
                // Two cab ends taper in plan and section. The windscreens sit on the raked nose.
                Shell(new[]{-len,-len+.30f,-len+1.02f,-len+1.65f,len-1.65f,len-1.02f,len-.30f,len},
                    new[]{.93f,.72f,.68f,.68f,.68f,.68f,.72f,.93f},
                    new[]{1.54f,1.77f,3.16f,3.54f,3.54f,3.16f,1.77f,1.54f},
                    new[]{.96f,1.12f,1.24f,1.33f,1.33f,1.24f,1.12f,.96f},CoachPaint);
                Shell(new[]{-len+.45f,-len+.85f,len-.85f,len-.45f},new[]{.72f,.63f,.63f,.72f},
                    new[]{.87f,.92f,.92f,.87f},new[]{1.10f,1.276f,1.276f,1.10f},0x414D4C);
                Box(V(0,3.52f,.06f),V(1.63f,.17f,6.2f),0x79807C);
                for(int side=-1;side<=1;side+=2)
                {
                    Box(V(side*1.333f,2.27f,0),V(.017f,1.11f,12.45f),Trim);
                    Box(V(side*1.336f,1.39f,0),V(.016f,.28f,12.43f),0x337B78);
                    Box(V(side*1.336f,1.54f,0),V(.019f,.057f,12.43f),0xB45947);
                    for(int i=-5;i<=5;i++)
                    {
                        if(Mathf.Abs(i)<=1) continue;
                        float z=i*1.14f;
                        Box(V(side*1.348f,2.29f,z),V(.018f,.84f,1.004f),i%3==0?BrightGlass:Glass);
                        Box(V(side*1.364f,2.48f,z),V(.009f,.021f,.995f),Trim);
                    }
                    for(int rib=0;rib<4;rib++)
                        Box(V(side*1.337f,1.03f+.059f*rib,0),V(.012f,.013f,12.4f),Steel);
                    Box(V(side*1.351f,1.89f,0),V(.018f,2.14f,1.81f),Trim);
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        Box(V(side*1.365f,1.87f,sign*.432f),V(.017f,2.09f,.82f),0x458983,10,sign);
                        Box(V(side*1.379f,2.29f,sign*.432f),V(.013f,.83f,.59f),Trim,10,sign);
                        Box(V(side*1.390f,2.29f,sign*.432f),V(.010f,.73f,.508f),Glass,10,sign);
                    }
                    Box(V(side*1.358f,.812f,0),V(.13f,.042f,1.76f),Steel);
                }
                for(int sign=-1;sign<=1;sign+=2)
                {
                    Vector3 Wind(float x,float h)
                    {
                        float s=Mathf.InverseLerp(1.77f,3.16f,h);
                        return V(x,h+.008f,sign*(len-.292f-.721f*s));
                    }
                    Quad(Wind(-.997f,1.91f),Wind(.997f,1.91f),Wind(.924f,3.065f),Wind(-.924f,3.065f),Trim);
                    for(int half=-1;half<=1;half+=2)
                    {
                        Vector3 Out(float x,float h)=>Wind(half*x,h)+V(0,.004f,sign*.014f);
                        Quad(Out(.035f,1.995f),Out(.922f,2.015f),Out(.847f,2.97f),Out(.035f,2.97f),Glass);
                        Stem(Out(.23f,2.0f),Out(.13f,2.52f),.011f,.009f,Trim);
                        Stem(Out(.06f,2.34f),Out(.25f,2.72f),.012f,.011f,Trim);
                        float x=half*.709f;
                        Ellipsoid(V(x,1.36f,sign*(len+.007f)),V(.159f,.083f,.016f),Trim);
                        Ellipsoid(V(x,1.36f,sign*(len+.022f)),V(.099f,.050f,.014f),sign<0?0x9E5246:Lamp);
                    }
                    float nose=sign*(len+.015f);
                    Quad(V(-.91f,1.18f,nose),V(-.67f,1.05f,nose),V(.67f,1.05f,nose),V(.91f,1.18f,nose),0x407976);
                    Box(V(0,1.04f,sign*(len+.017f)),V(.59f,.196f,.055f),Trim);
                    Box(V(0,.75f,sign*(len+.042f)),V(.23f,.21f,.24f),0x4B4E48);
                    for(int k=0;k<6;k++)
                        Box(V((k-2.5f)*.075f,1.04f,sign*(len+.05f)),V(.029f,.098f,.013f),0x5D6360);
                }
            }
            public void DoorLeaf()
            {
                Box(V(0,1.08f,0),V(.053f,2.13f,1.085f),DoorPanel,7);
                Box(V(-.028f,1.48f,0),V(.013f,.96f,.85f),Trim,7);
                Box(V(-.038f,1.48f,0),V(.010f,.91f,.80f),Glass,7);
                Box(V(-.028f,.16f,0),V(.012f,.25f,.97f),Steel,7);
                Box(V(-.029f,1.02f,.30f),V(.024f,.126f,.055f),Steel,7);
                Stem(V(-.064f,1.04f,.281f),V(-.064f,1.04f,.435f),.016f,.014f,Steel,8);
            }
            public void Vending()
            {
                Box(V(0,.935f,0),V(.80f,1.87f,1.06f),CabinetPanel);
                Box(V(0,.057f,0),V(.762f,.114f,1.01f),Trim);
                Box(V(-.401f,1.24f,-.1f),V(.016f,.97f,.78f),Trim);
                Box(V(-.413f,1.24f,-.1f),V(.013f,.88f,.70f),Glass);
                int[] packaging={0x8C594D,0xAC9769,0x687F74,0x707F90};
                for(int row=0;row<3;row++)for(int col=0;col<4;col++)
                {
                    float z=-.38f+col*.155f,y=.967f+row*.254f;
                    int tint=packaging[(col+row)%packaging.Length];
                    Ellipsoid(V(-.432f,y,z),V(.018f,.090f,.043f),tint);
                    Box(V(-.437f,y+.091f,z),V(.017f,.036f,.040f),0xABAB9A);
                    Box(V(-.450f,y-.008f,z),V(.006f,.036f,.076f),0xC3B79C);
                    Box(V(-.431f,y-.105f,z),V(.03f,.016f,.155f),Steel);
                }
                Box(V(-.413f,1.30f,.374f),V(.023f,.26f,.115f),Dark);
                Box(V(-.431f,1.34f,.370f),V(.006f,.081f,.084f),0x9FAA93,9);
                for(int k=0;k<9;k++)
                    Box(V(-.430f,1.245f-(k/3)*.029f,.346f+(k%3)*.024f),V(.011f,.014f,.016f),Steel);
                Box(V(-.412f,.55f,-.023f),V(.024f,.18f,.62f),Dark);
                Box(V(-.429f,.47f,-.023f),V(.022f,.041f,.61f),Steel);
                // A coin already rests in the shallow return tray.
                Ellipsoid(V(-.448f,.505f,.108f),V(.017f,.006f,.021f),0xBFA16B,14,1);
            }
        }
    }
}
