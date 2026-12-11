using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    public sealed class GoldSpiderVisuals : MonoBehaviour
    {
        [Serializable] private sealed class Look { public string name; public int color, emission; public float metal, rough; }
        [Serializable] private sealed class GroupInfo { public string owner; public int mat, vertices, indices; }
        [Serializable] private sealed class HingeInfo { public string lower, foot; public float[] a, b; }
        [Serializable] private sealed class VisualFile
        {
            public string[] names;
            public Look[] materials;
            public GroupInfo[] groups;
            public HingeInfo[] hinges;
            public int terrainMaterial, terrainBlocks, sourceGlbPrimitives, visibleGlb, hiddenGlb, textureSize;
        }

        // All arenas have the same geometry. Only the scene objects and their transforms vary.
        private sealed class SharedGeometry
        {
            public readonly List<UnityEngine.Object> resources = new List<UnityEngine.Object>();
            public VisualFile metadata;
            public Material[] materials;
            public Mesh[] meshes;
            public Material ballSurface, boxSurface;
            public Shader shader;
            public int users;
        }
        private static readonly Dictionary<string, SharedGeometry> geometryByFile = new Dictionary<string, SharedGeometry>();

        private sealed class Hinge
        {
            public Transform lower, foot, sleeve, rod;
            public Vector3 lowerAnchor, footAnchor;

            public void Update()
            {
                var a = lower.TransformPoint(lowerAnchor);
                var b = foot.TransformPoint(footAnchor);
                var axis = b - a;
                if (axis.sqrMagnitude < 1e-12f) return;
                axis.Normalize();
                var rotation = Quaternion.FromToRotation(Vector3.up, axis);
                sleeve.SetPositionAndRotation(a + .065f * axis, rotation);
                rod.SetPositionAndRotation(b - .060f * axis, rotation);
            }
        }

        private readonly Dictionary<string, Transform> links = new Dictionary<string, Transform>();
        private SharedGeometry geometry;
        private string geometryFile;
        private Transform visualRoot;
        private Transform[] poseLinks, propLinks;
        private Hinge[] pistons;
        private VisualFile asset => geometry?.metadata;
        public Transform Torso => links.TryGetValue("body", out var t) ? t : null;
        public int RenderedParts { get; private set; }
        public int TerrainBlocks => asset?.terrainBlocks ?? 0;
        public int ArticulatedBodies => asset?.names?.Length ?? 0;
        public int VisibleProjectiles { get; private set; }
        public int VisibleRobotBodies
        {
            get
            {
                int count = 0;
                if (poseLinks != null)
                    foreach (var link in poseLinks) if (link.gameObject.activeSelf) count++;
                return count;
            }
        }

        public void ShowLegs(int missing)
        {
            if (missing < -1 || missing > 5) throw new ArgumentOutOfRangeException(nameof(missing));
            if (poseLinks == null) return;
            string prefix = missing < 0 ? null : "leg_" + missing.ToString("00") + "_";
            foreach (var link in poseLinks)
                link.gameObject.SetActive(prefix == null || !link.name.StartsWith(prefix, StringComparison.Ordinal));
            for (int i = 0; i < pistons.Length; i++)
            {
                pistons[i].rod.gameObject.SetActive(i != missing);
                pistons[i].sleeve.gameObject.SetActive(i != missing);
            }
        }

        public void Build(string dataPath, JObject ready)
        {
            Build(dataPath);
            Configure(ready);
        }

        public void Build(string dataPath)
        {
            if (asset != null) return;
            geometryFile = Path.GetFullPath(Directory.Exists(dataPath) ? Path.Combine(dataPath, "visuals.gsm") : dataPath);
            try
            {
                if (!geometryByFile.TryGetValue(geometryFile, out geometry))
                {
                    geometry = new SharedGeometry {users = 1};
                    geometryByFile.Add(geometryFile, geometry);
                    LoadGeometry();
                }
                else geometry.users++;
                visualRoot = new GameObject("Published Gold Spider environment").transform;
                visualRoot.SetParent(transform, false);
                visualRoot.gameObject.SetActive(false);
                foreach (string name in asset.names) Link(name);
                for (int i = 0; i < asset.groups.Length; i++)
                {
                    var group = asset.groups[i];
                    AddMesh(group, geometry.meshes[i], geometry.materials[group.mat]);
                }
                pistons = new Hinge[asset.hinges.Length];
                for (int i = 0; i < pistons.Length; i++)
                {
                    var h = asset.hinges[i];
                    pistons[i] = new Hinge {lower = links[h.lower], foot = links[h.foot], lowerAnchor = Point(h.a),
                        footAnchor = Point(h.b), sleeve = links["piston" + i + "_0"], rod = links["piston" + i + "_1"]};
                }
            }
            catch { Release(); throw; }
        }

        private void LoadGeometry()
        {
            using var compressed = File.OpenRead(geometryFile);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var reader = new BinaryReader(gzip, Encoding.UTF8);
            if (Encoding.ASCII.GetString(Exactly(reader, 4)) != "GSM2") throw new InvalidDataException("Unknown Gold Spider mesh format.");
            int size = reader.ReadInt32();
            if (size <= 0 || size > 1000000) throw new InvalidDataException("Invalid Gold Spider mesh metadata.");
            geometry.metadata = JsonUtility.FromJson<VisualFile>(Encoding.UTF8.GetString(Exactly(reader, size)));
            if (asset.names?.Length != 25 || asset.hinges?.Length != 6 || asset.sourceGlbPrimitives != 247 ||
                asset.visibleGlb + asset.hiddenGlb != 247 || asset.terrainBlocks != 8640 || asset.textureSize != 256)
                throw new InvalidDataException("Unexpected Gold Spider asset inventory.");
            geometry.shader = GraphicsSettings.currentRenderPipeline == null
                ? Shader.Find("Standard") : Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit");
            if (geometry.shader == null) throw new InvalidOperationException("Missing a lit shader in the active Unity render pipeline.");
            geometry.materials = Array.ConvertAll(asset.materials, MakeMaterial);
            var stone = geometry.materials[asset.terrainMaterial];
            var albedo = ReadTexture(reader, false);
            if (stone.HasProperty("_BaseMap")) stone.SetTexture("_BaseMap", albedo);
            if (stone.HasProperty("_MainTex")) stone.SetTexture("_MainTex", albedo);
            var normal = ReadTexture(reader, true);
            if (stone.HasProperty("_BumpMap")) {stone.SetTexture("_BumpMap", normal); stone.EnableKeyword("_NORMALMAP");}
            geometry.meshes = Array.ConvertAll(asset.groups, group => ReadMesh(reader, group));
            if (gzip.ReadByte() != -1) throw new InvalidDataException("Unexpected trailing mesh data.");
        }

        public void Configure(JObject ready)
        {
            if (asset == null) throw new InvalidOperationException("Load the Gold Spider meshes before binding the worker.");
            string[] names = ready["names"]?.ToObject<string[]>();
            var props = ready["projectiles"] as JArray;
            if (names?.Length != asset.names.Length || props == null ||
                (ready["blocks"] is JArray blocks && blocks.Count != asset.terrainBlocks))
                throw new InvalidDataException("Worker and visual course inventories differ.");
            poseLinks = new Transform[names.Length];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < names.Length; i++)
            {
                if (!seen.Add(names[i]) || !links.TryGetValue(names[i], out poseLinks[i]) || Array.IndexOf(asset.names, names[i]) < 0)
                    throw new InvalidDataException("Unexpected worker link: " + names[i]);
            }
            if (propLinks != null) foreach (var t in propLinks) if(t != null) Destroy(t.gameObject);
            propLinks = new Transform[props.Count];
            geometry.ballSurface ??= MakeMaterial(new Look {name="Steel ball", color=12896203, metal=1, rough=.6f});
            geometry.boxSurface ??= MakeMaterial(new Look {name="Wooden crate", color=10119738, rough=.8f});
            for (int i = 0; i < props.Count; i++)
            {
                var prop = props[i];
                bool ball = (string)prop["kind"] == "ball";
                if (!ball && (string)prop["kind"] != "box") throw new InvalidDataException("Unknown prop type.");
                var go = GameObject.CreatePrimitive(ball ? PrimitiveType.Sphere : PrimitiveType.Cube);
                go.name = (ball ? "Steel ball " : "Wooden crate ") + i;
                go.transform.SetParent(visualRoot, false);
                var collider = go.GetComponent<Collider>();
                collider.enabled = false;
                Destroy(collider);
                float radius = (float)prop[ball ? "radius" : "half"];
                go.transform.localScale = Vector3.one * (2 * radius);
                go.GetComponent<MeshRenderer>().sharedMaterial = ball ? geometry.ballSurface : geometry.boxSurface;
                go.SetActive(false);
                propLinks[i] = go.transform;
            }
            var initial = ready["pose"]?.ToObject<float[]>();
            if (initial == null) throw new InvalidDataException("Worker has no initial pose.");
            Apply(initial);
            visualRoot.gameObject.SetActive(true);
        }

        public void BindNative(string[] names)
        {
            if (asset == null || names.Length != asset.names.Length)
                throw new InvalidDataException("Native robot and visual geometry have different link counts.");
            poseLinks = new Transform[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                if (Array.IndexOf(asset.names, names[i]) < 0 || !links.TryGetValue(names[i], out poseLinks[i]))
                    throw new InvalidDataException("Missing native visual link: " + names[i]);
            }
            visualRoot.gameObject.SetActive(true);
        }

        public void ApplyNative(Transform[] bodies)
        {
            for (int i = 0; i < poseLinks.Length; i++)
                poseLinks[i].SetPositionAndRotation(bodies[i].position, bodies[i].rotation);
            foreach (var hinge in pistons) hinge.Update();
        }

        public void Apply(float[] pose)
        {
            if (poseLinks == null || propLinks == null || pose == null || pose.Length != 7 * (poseLinks.Length + propLinks.Length))
                throw new InvalidDataException("Unexpected Gold Spider pose length.");
            for (int i=0; i<poseLinks.Length; i++) SetPose(poseLinks[i],pose,7*i);
            foreach (var hinge in pistons) if (hinge.rod.gameObject.activeSelf) hinge.Update();
            VisibleProjectiles = 0;
            for (int i=0; i<propLinks.Length; i++)
            {
                int offset = 7 * (poseLinks.Length+i);
                var t = propLinks[i];
                bool visible = pose[offset+2] > -5;
                if (t.gameObject.activeSelf != visible) t.gameObject.SetActive(visible);
                if (visible) {SetPose(t,pose,offset); VisibleProjectiles++;}
            }
        }

        private static void SetPose(Transform t, float[] data, int index)
        {
            // MuJoCo XYZ -> Unity XZY. The odd axis permutation negates the
            // quaternion vector; w,x,y,z is the original worker ordering.
            var p = new Vector3(data[index],data[index+2],data[index+1]);
            var q = new Quaternion(-data[index+4],-data[index+6],-data[index+5],data[index+3]);
            if (!float.IsFinite(p.sqrMagnitude) || !float.IsFinite(Quaternion.Dot(q,q)))
                throw new InvalidDataException("Non-finite Gold Spider transform.");
            t.SetLocalPositionAndRotation(p,q);
        }

        private Transform Link(string name)
        {
            if (!links.TryGetValue(name,out var link))
            {
                link = new GameObject(name).transform;
                link.SetParent(visualRoot,false);
                links.Add(name,link);
            }
            return link;
        }
        private static byte[] Exactly(BinaryReader reader, int count)
        {
            var bytes = reader.ReadBytes(count);
            if(bytes.Length != count) throw new EndOfStreamException("Incomplete Gold Spider mesh.");
            return bytes;
        }
        private static Vector3 Point(float[] p) => new Vector3(p[0],p[1],p[2]);
        private static Color ColorFromHex(int rgb) => new Color32((byte)(rgb >> 16),(byte)(rgb >> 8),(byte)rgb,255);

        private Material MakeMaterial(Look look)
        {
            var material = new Material(geometry.shader) {name=look.name};
            geometry.resources.Add(material);
            var color = ColorFromHex(look.color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor",color);
            if (material.HasProperty("_Color")) material.SetColor("_Color",color);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic",look.metal);
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness",1-look.rough);
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness",1-look.rough);
            if (look.emission!=0) {material.EnableKeyword("_EMISSION"); material.SetColor("_EmissionColor",ColorFromHex(look.emission));}
            return material;
        }
        private Texture2D ReadTexture(BinaryReader reader,bool normal)
        {
            int n=asset.textureSize;
            var t=new Texture2D(n,n,TextureFormat.RGBA32,true,normal) {
                name=normal?"Course surface relief":"Course stone and sand", wrapMode=TextureWrapMode.Repeat,
                filterMode=FilterMode.Trilinear, anisoLevel=4};
            geometry.resources.Add(t);
            t.SetPixelData(Exactly(reader,n*n*4),0);
            t.Apply(true,true);
            return t;
        }
        private Mesh ReadMesh(BinaryReader reader, GroupInfo info)
        {
            if(info.vertices<=0 || info.vertices>2000000 || info.indices<=0 || info.indices>8000000 || info.indices%3!=0)
                throw new InvalidDataException("Invalid Gold Spider mesh dimensions.");
            var mesh = new Mesh {name=info.owner+" / "+geometry.materials[info.mat].name};
            geometry.resources.Add(mesh);
            mesh.SetVertexBufferParams(info.vertices,
                new VertexAttributeDescriptor(VertexAttribute.Position,VertexAttributeFormat.Float32,3),
                new VertexAttributeDescriptor(VertexAttribute.Normal,VertexAttributeFormat.Float32,3),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,2));
            var vertexData=Exactly(reader,checked(info.vertices*32));
            mesh.SetVertexBufferData(vertexData,0,0,vertexData.Length);
            mesh.SetIndexBufferParams(info.indices,IndexFormat.UInt32);
            var ixBytes=Exactly(reader,checked(info.indices*4));
            var ix=new int[info.indices]; Buffer.BlockCopy(ixBytes,0,ix,0,ixBytes.Length);
            mesh.SetIndexBufferData(ix,0,0,ix.Length);
            mesh.subMeshCount=1;
            mesh.SetSubMesh(0,new SubMeshDescriptor(0,ix.Length,MeshTopology.Triangles));
            mesh.RecalculateBounds();
            if (info.owner=="course") mesh.RecalculateTangents();
            mesh.UploadMeshData(true);
            return mesh;
        }
        private void AddMesh(GroupInfo info, Mesh mesh, Material material)
        {
            var instance=new GameObject(mesh.name);
            instance.transform.SetParent(Link(info.owner),false);
            instance.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=instance.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=material;
            renderer.receiveShadows=true;
            RenderedParts++;
        }

        private void OnDestroy() => Release();
        private void Release()
        {
            if (visualRoot!=null) Destroy(visualRoot.gameObject);
            if (geometry != null && --geometry.users == 0)
            {
                geometryByFile.Remove(geometryFile);
                foreach (var resource in geometry.resources) if (resource != null) Destroy(resource);
            }
            geometry = null;
            links.Clear();
            visualRoot=null; poseLinks=null; propLinks=null; pistons=null;
            RenderedParts=0; VisibleProjectiles=0;
        }
    }
}
