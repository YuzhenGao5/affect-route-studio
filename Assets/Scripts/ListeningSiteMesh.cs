using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SmaAudioSpace
{
    // One opaque vertex-colour mesh per setting, with an optional independently moving water surface.
    internal sealed class ListeningSiteMesh : MonoBehaviour
    {
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<Color32> colors = new List<Color32>();
        private readonly List<Vector2> response = new List<Vector2>();
        private readonly List<int> triangles = new List<int>();
        private readonly List<Mesh> meshes = new List<Mesh>(2);
        private readonly List<Material> materials = new List<Material>(2);

        public static ListeningSiteMesh Begin(Transform parent, string title)
        {
            var root = new GameObject(title);
            root.transform.SetParent(parent, false);
            return root.AddComponent<ListeningSiteMesh>();
        }

        public static Vector3 P(float x, float y, float z) => new Vector3(x, y, z);

        public void Tri(Vector3 a, Vector3 b, Vector3 c, int color, float flex = 0, float glow = 0)
        {
            int start = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c);
            var pigment = new Color32((byte)(color >> 16), (byte)(color >> 8), (byte)color, 255);
            for (int j=0; j<3; j++)
            {
                colors.Add(pigment);
                response.Add(new Vector2(flex, glow));
                triangles.Add(start+j);
            }
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int color, float flex = 0, float glow = 0)
        {
            Tri(a,b,c,color,flex,glow);
            Tri(a,c,d,color,flex,glow);
        }

        public void Box(Vector3 at, Vector3 size, int color, float glow = 0)
        {
            Vector3 low=at-size*.5f, high=at+size*.5f;
            var a=P(low.x,low.y,low.z); var b=P(high.x,low.y,low.z);
            var c=P(high.x,low.y,high.z); var d=P(low.x,low.y,high.z);
            var up=Vector3.up*size.y;
            Quad(a+up,d+up,c+up,b+up,color,0,glow);
            Quad(a,b,c,d,color,0,glow);
            Quad(a,a+up,b+up,b,color,0,glow);
            Quad(d,c,c+up,d+up,color,0,glow);
            Quad(a,d,d+up,a+up,color,0,glow);
            Quad(b,b+up,c+up,c,color,0,glow);
        }

        public void Stem(Vector3 from, Vector3 to, float baseRadius, float tipRadius, int color, int sides = 7)
        {
            var axis=(to-from).normalized;
            var u=Vector3.Cross(axis,Mathf.Abs(axis.y)>.8f?Vector3.right:Vector3.up).normalized;
            var v=Vector3.Cross(axis,u);
            Vector3 past=u;
            for(int i=1;i<=sides;i++)
            {
                float a=i*2*Mathf.PI/sides;
                Vector3 next=Mathf.Cos(a)*u+Mathf.Sin(a)*v;
                Quad(from+baseRadius*past,from+baseRadius*next,to+tipRadius*next,to+tipRadius*past,color);
                Tri(to,to+tipRadius*past,to+tipRadius*next,color);
                past=next;
            }
        }

        // An irregular rounded silhouette. Ring offsets keep rocks, shrubs and crowns distinct in profile.
        public void Form(Vector3 at, Vector3 radius, int color, float phase, float flex = 0)
        {
            const int sides=9, levels=5;
            var points=new Vector3[(levels-1)*sides];
            for(int j=1;j<levels;j++)
            {
                float angle=-Mathf.PI*.5f+Mathf.PI*j/levels;
                for(int i=0;i<sides;i++)
                {
                    float heading=i*2*Mathf.PI/sides+phase+j*.17f;
                    float r=Mathf.Cos(angle)*(1+.09f*Mathf.Sin(3*heading+phase)+.045f*Mathf.Cos(2*j-heading));
                    points[(j-1)*sides+i]=at+Vector3.Scale(radius,
                        P(r*Mathf.Cos(heading),Mathf.Sin(angle)+.044f*Mathf.Sin(heading*2+j),r*Mathf.Sin(heading)));
                }
            }
            for(int i=0;i<sides;i++)
            {
                int n=(i+1)%sides;
                Tri(at-Vector3.up*radius.y,points[i],points[n],color,flex);
                for(int j=0;j<levels-2;j++)
                {
                    int i0=j*sides+i, n0=j*sides+n;
                    Quad(points[i0],points[i0+sides],points[n0+sides],points[n0],color,flex);
                }
                int top=(levels-2)*sides;
                Tri(at+Vector3.up*radius.y,points[top+n],points[top+i],color,flex);
            }
        }

        public void Grass(Vector3 basePoint,float height,int color,float phase)
        {
            for(int k=0;k<5;k++)
            {
                float a=phase+k*2.4f;
                var forward=P(Mathf.Sin(a),0,Mathf.Cos(a));
                var side=P(forward.z,0,-forward.x);
                var foot=basePoint+forward*.07f;
                Tri(foot-side*height*.048f,foot+forward*height*.54f+Vector3.up*height*(.76f+.1f*k),
                    foot+side*height*.048f,color,.8f);
            }
        }

        public void Water(int columns,int rows,Func<float,float,Vector3> point,bool stream)
        {
            var pos=new Vector3[(columns+1)*(rows+1)];
            var inds=new int[columns*rows*6];
            int index=0;
            for(int j=0;j<=rows;j++)
            for(int i=0;i<=columns;i++)
            {
                int a=j*(columns+1)+i;
                pos[a]=point(i/(float)columns,j/(float)rows);
                if(i==columns || j==rows) continue;
                int b=a+columns+1;
                inds[index++]=a; inds[index++]=b; inds[index++]=a+1;
                inds[index++]=a+1; inds[index++]=b; inds[index++]=b+1;
            }
            var mesh=new Mesh {name=stream?"Water along streambed":"Open water", vertices=pos,triangles=inds};
            mesh.RecalculateBounds(); var bounds=mesh.bounds; bounds.Expand(1f); mesh.bounds=bounds;
            var mat=Attach(mesh,"AffectRouteWaves");
            mat.SetFloat("_Stream",stream?1:0);
        }

        public GameObject Finish()
        {
            var mesh=new Mesh { name=name, indexFormat=vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16 };
            mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetUVs(0,response); mesh.SetTriangles(triangles,0);
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            var bounds=mesh.bounds; bounds.Expand(.5f); mesh.bounds=bounds;
            Attach(mesh,"AffectRouteWoodland");
            vertices.Clear(); vertices.TrimExcess(); colors.Clear(); colors.TrimExcess();
            response.Clear(); response.TrimExcess(); triangles.Clear(); triangles.TrimExcess();
            return gameObject;
        }

        private Material Attach(Mesh mesh,string resource)
        {
            var shader=Resources.Load<Shader>(resource);
            if(!shader) throw new InvalidOperationException("Missing listening site shader "+resource);
            var material=new Material(shader) { name=mesh.name }; meshes.Add(mesh); materials.Add(material);
            var part=new GameObject(mesh.name); part.transform.SetParent(transform,false);
            part.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=material;
            bool solid = resource=="AffectRouteWoodland";
            renderer.shadowCastingMode = solid ? ShadowCastingMode.On : ShadowCastingMode.Off;
            renderer.receiveShadows = solid;
            return material;
        }

        private void OnDestroy()
        {
            foreach(var mesh in meshes) if(mesh) Destroy(mesh);
            foreach(var material in materials) if(material) Destroy(material);
        }
    }
}
