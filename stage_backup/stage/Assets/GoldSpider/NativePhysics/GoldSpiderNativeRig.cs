using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderNativeRig : MonoBehaviour
    {
        [Serializable] sealed class Body {
            public string name; public int parent; public Vector3 local, center, inertia, initialPos;
            public Quaternion rotation, inertiaRotation, initialRot; public float mass;
        }
        [Serializable] sealed class Joint {
            public string name; public int link, motor; public Vector3 axis, anchor;
            public float low, high, initial, hold, stiffness, damping, friction, torque;
        }
        [Serializable] sealed class Shape {
            public string name; public int body, type, mesh, pad; public Vector3 local, size;
            public Quaternion rotation; public float friction;
        }
        [Serializable] sealed class Hull { public Vector3[] verts; public int[] faces; }
        [Serializable] sealed class TerrainGrid {
            public int nx,ny; public float x0,z0,pitch; public float[] heights;
            public float Top(int x,int z) => x>=0 && z>=0 && x<nx && z<ny ? heights[z*nx+x] : -1000f;
        }
        [Serializable] sealed class Data {
            public Body[] bodies; public Joint[] joints; public Shape[] shapes; public Hull[] meshes;
            public TerrainGrid terrain; public int[] ignoredShapePairs;
        }

        static Data source;
        static Mesh[] hulls;
        static Mesh cylinder, terrainMesh;
        static readonly Dictionary<float,PhysicsMaterial> materials = new Dictionary<float,PhysicsMaterial>();
        GameObject rigRoot;
        MeshCollider terrain;
        readonly ArticulationBody[] coordinates = new ArticulationBody[36];
        readonly Joint[] motors = new Joint[24];
        readonly ArticulationBody[] drives = new ArticulationBody[24];
        readonly float[] targets = new float[24], actions = new float[24];
        readonly SphereCollider[] pads = new SphereCollider[6];
        readonly Dictionary<Collider,int> padByCollider = new Dictionary<Collider,int>();
        readonly List<float> initialQ = new List<float>(), zeroVelocity = new List<float>();
        readonly List<float> jointSpeeds = new List<float>(), frictionTorques = new List<float>();
        readonly int[] jointSlots = new int[36];
        readonly int[] jointLeg = new int[36], motorLeg = new int[24];
        readonly Transform[] legRoots = new Transform[6];
        readonly List<int> dofStarts = new List<int>();
        readonly List<float> statePositions = new List<float>(), stateVelocities = new List<float>();
        readonly float[] savedPositions = new float[36], savedVelocities = new float[36];
        Collider[] shapeColliders;
        readonly float[] visualPose = new float[25*7];
        double contactTime = double.NegativeInfinity;
        int supports;
        bool nonFoot;
        public ArticulationBody[] Links { get; private set; }
        public Transform[] BodyTransforms { get; private set; }
        public string[] BodyNames { get; private set; }
        public ArticulationBody Torso => Links[0];
        public int MissingLeg { get; private set; } = -1;
        public Vector3 LastBreakImpulse { get; private set; }
        public bool HasLeg(int leg) => leg != MissingLeg;
        public int SupportMask => HasRecentContacts ? supports & (MissingLeg < 0 ? 63 : ~(1 << MissingLeg)) : 0;
        public bool NonFootContact => HasRecentContacts && nonFoot;
        bool HasRecentContacts => Time.fixedTimeAsDouble - contactTime <= Time.fixedDeltaTime * 1.25;

        static void LoadSource()
        {
            if (source != null && terrainMesh != null) return;
            var file = Resources.Load<TextAsset>("GoldSpider/NativeRig");
            if (!file) throw new InvalidOperationException("GoldSpider/NativeRig was not imported");
            source = JsonUtility.FromJson<Data>(file.text);
            if (source.bodies.Length!=25 || source.joints.Length!=36 || source.shapes.Length!=105)
                throw new InvalidOperationException("Unexpected native Gold Spider configuration");
            hulls=new Mesh[source.meshes.Length];
            for(int i=0;i<hulls.Length;i++){
                var h=source.meshes[i];
                hulls[i]=new Mesh {name="Gold Spider collision hull "+i, vertices=h.verts, triangles=h.faces};
                hulls[i].RecalculateBounds();
            }
            cylinder=MakeCylinder();
            terrainMesh=MakeTerrain(source.terrain);
        }

        static Mesh MakeCylinder()
        {
            const int count=24;
            var verts=new Vector3[count*2+2]; var faces=new List<int>();
            verts[count*2]=Vector3.down; verts[count*2+1]=Vector3.up;
            for(int i=0;i<count;i++){
                float angle=2*Mathf.PI*i/count;
                verts[i]=new Vector3(Mathf.Cos(angle),-1,Mathf.Sin(angle)); verts[count+i]=verts[i]+2*Vector3.up;
                int j=(i+1)%count;
                faces.AddRange(new[]{i,i+count,j+count,i,j+count,j,2*count,i,j,2*count+1,j+count,i+count});
            }
            var mesh=new Mesh{name="Gold Spider cylinder",vertices=verts,triangles=faces.ToArray()};
            mesh.RecalculateBounds();return mesh;
        }

        static Mesh MakeTerrain(TerrainGrid g)
        {
            var verts=new List<Vector3>(); var tris=new List<int>();
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
            {
                int i=verts.Count; verts.Add(a);verts.Add(b);verts.Add(c);verts.Add(d);
                tris.Add(i);tris.Add(i+1);tris.Add(i+2);tris.Add(i);tris.Add(i+2);tris.Add(i+3);
            }
            void Face(Vector3 a,Vector3 b,float adjacent)
            {
                if(adjacent>=a.y-.00001f)return;
                float bottom=Mathf.Max(adjacent,a.y-.5f);
                Quad(b,a,new Vector3(a.x,bottom,a.z),new Vector3(b.x,bottom,b.z));
            }
            for(int z=0;z<g.ny;z++)for(int x=0;x<g.nx;x++){
                float y=g.Top(x,z);if(y< -999f)continue;
                float x0=g.x0+(x-.5f)*g.pitch,z0=g.z0-(z+.5f)*g.pitch;
                var a=new Vector3(x0,y,z0);var b=a+Vector3.forward*g.pitch;
                var c=b+Vector3.right*g.pitch;var d=a+Vector3.right*g.pitch;
                Quad(a,b,c,d);
                Face(a,b,g.Top(x-1,z));Face(b,c,g.Top(x,z-1));
                Face(c,d,g.Top(x+1,z));Face(d,a,g.Top(x,z+1));
            }
            var mesh=new Mesh{name="Gold Spider physical block terrain",indexFormat=IndexFormat.UInt32};
            mesh.SetVertices(verts);mesh.SetTriangles(tris,0);mesh.RecalculateBounds(); return mesh;
        }

        static PhysicsMaterial Surface(float friction)
        {
            if(!materials.TryGetValue(friction,out var mat) || !mat){
                mat=new PhysicsMaterial("Gold Spider friction "+friction){
                    dynamicFriction=friction,staticFriction=friction,bounciness=0,
                    frictionCombine=PhysicsMaterialCombine.Average,bounceCombine=PhysicsMaterialCombine.Minimum};
                materials[friction]=mat;
            }
            return mat;
        }

        static Transform Child(Transform parent,string label,Vector3 local,Quaternion rotation)
        {
            var child=new GameObject(label).transform;
            child.SetParent(parent,false);child.SetLocalPositionAndRotation(local,rotation);
            return child;
        }

        public void Build()
        {
            if(rigRoot)return;
            LoadSource();
            terrain=Child(transform,"Native collision terrain",Vector3.zero,Quaternion.identity).gameObject.AddComponent<MeshCollider>();
            terrain.sharedMesh=terrainMesh;terrain.sharedMaterial=Surface(.8f);terrain.contactOffset=.001f;
            rigRoot=Child(transform,"Unity articulation",Vector3.zero,Quaternion.identity).gameObject;
            rigRoot.SetActive(false);
            Links=new ArticulationBody[25]; BodyTransforms=new Transform[25];BodyNames=new string[25];
            for(int i=0;i<source.bodies.Length;i++){
                var body=source.bodies[i]; BodyNames[i]=body.name;
                bool root=body.parent<0;
                Transform parent=root?rigRoot.transform:BodyTransforms[body.parent];
                var location=root?body.initialPos:body.local;
                var rotation=root?body.initialRot:body.rotation;
                ArticulationBody ab=null;
                if(root)ab=Child(parent,body.name,location,rotation).gameObject.AddComponent<ArticulationBody>();
                else {
                    // The source ankle is three co-located scalar hinges, its middle axis is motorized.
                    // Serial native hinges preserve the ordered rotations and each asymmetric limit.
                    for(int j=0;j<36;j++){
                        Joint joint=source.joints[j]; if(joint.link!=i)continue;
                        bool last=j==35 || source.joints[j+1].link!=i;
                        var node=Child(parent,last?body.name:joint.name,location,rotation);
                        ab=node.gameObject.AddComponent<ArticulationBody>();
                        ab.jointType=ArticulationJointType.RevoluteJoint;
                        ab.matchAnchors=false;
                        Quaternion basis=Quaternion.FromToRotation(Vector3.right,joint.axis);
                        ab.anchorPosition=joint.anchor;ab.anchorRotation=basis;
                        ab.parentAnchorPosition=location+rotation*joint.anchor; ab.parentAnchorRotation=rotation*basis;
                        ab.twistLock=ArticulationDofLock.LimitedMotion;
                        ab.xDrive=new ArticulationDrive {lowerLimit=joint.low*Mathf.Rad2Deg, upperLimit=joint.high*Mathf.Rad2Deg,
                            stiffness=joint.stiffness,damping=joint.damping,forceLimit=joint.torque,
                            target=(joint.motor>=0?joint.hold:0f)*Mathf.Rad2Deg,driveType=ArticulationDriveType.Force};
                        // Source frictionloss is a torque in N m. PhysX jointFriction
                        // scales with load, so apply the source torque explicitly instead.
                        ab.jointFriction=0f;
                        coordinates[j]=ab;
                        if(joint.motor>=0){motors[joint.motor]=joint;drives[joint.motor]=ab;}
                        ConfigureBody(ab,last?body:null);
                        parent=node;location=Vector3.zero;rotation=Quaternion.identity;
                    }
                }
                if(root)ConfigureBody(ab,body);
                Links[i]=ab;BodyTransforms[i]=ab.transform;
            }
            // Direct parent/child links cannot collide in a PhysX articulation. The
            // source deliberately uses the torso armour as a physical hip stop and
            // permits upper/lower contact. Put those shape groups on zero-dof rigid
            // children so their neighbours can really collide. Their poses coincide
            // with the source links throughout the simulation.
            var hosts=new Transform[25];
            for(int i=0;i<hosts.Length;i++){
                var parent=BodyTransforms[i];
                if(i==0 || BodyNames[i].EndsWith("_upper",StringComparison.Ordinal)){
                    hosts[i]=Child(parent,BodyNames[i]+" collision mount",Vector3.zero,Quaternion.identity);
                    var fixedBody=hosts[i].gameObject.AddComponent<ArticulationBody>();
                    fixedBody.jointType=ArticulationJointType.FixedJoint;
                    ConfigureBody(fixedBody,null);
                }else hosts[i]=parent;
                var listener=hosts[i].gameObject.AddComponent<GoldSpiderNativeContact>();
                listener.Rig=this;
            }
            shapeColliders = new Collider[source.shapes.Length];
            for(int i=0;i<source.shapes.Length;i++){
                var s=source.shapes[i]; shapeColliders[i]=MakeShape(s,hosts[s.body]);
            }
            for (int i = 0; i < legRoots.Length; i++)
            {
                var branch = pads[i].transform;
                while (branch.parent != Torso.transform) branch = branch.parent;
                legRoots[i] = branch;
            }
            for (int j = 0; j < coordinates.Length; j++)
            {
                jointLeg[j] = Array.FindIndex(legRoots, b => coordinates[j].transform.IsChildOf(b));
                if (jointLeg[j] < 0) throw new InvalidOperationException("Native joint is outside its leg branch");
                if (source.joints[j].motor >= 0) motorLeg[source.joints[j].motor] = jointLeg[j];
            }
            SetInitialLocalTransforms();
            rigRoot.SetActive(true);
            RefreshArticulation();
            ResetPose();
        }

        void RefreshArticulation()
        {
            var ignores=source.ignoredShapePairs;
            for (int i = 0; i < ignores.Length; i += 2)
            {
                var a = shapeColliders[ignores[i]];
                var b = shapeColliders[ignores[i+1]];
                if (a.gameObject.activeInHierarchy && b.gameObject.activeInHierarchy) Physics.IgnoreCollision(a,b);
            }
            dofStarts.Clear();
            Torso.GetDofStartIndices(dofStarts);
            initialQ.Clear();
            zeroVelocity.Clear();
            frictionTorques.Clear();
            Torso.GetJointPositions(initialQ);
            for(int i=0;i<initialQ.Count;i++){zeroVelocity.Add(0);frictionTorques.Add(0);}
            for(int j=0;j<36;j++){
                var slot = HasLeg(jointLeg[j]) ? dofStarts[coordinates[j].index] : -1;
                jointSlots[j] = slot;
                if (slot >= 0) initialQ[slot] = source.joints[j].initial;
            }
        }

        public void BreakLeg(int leg, float impulsePerMass)
        {
            if (leg < 0 || leg >= legRoots.Length || MissingLeg >= 0)
                throw new InvalidOperationException("Exactly one valid leg can break per episode.");
            Vector3 pos = Torso.transform.position, vel = Torso.linearVelocity, angular = Torso.angularVelocity;
            Quaternion rot = Torso.transform.rotation;
            Vector3 hip = legRoots[leg].position;
            Vector3 away = Vector3.ProjectOnPlane(pos - hip, Vector3.up).normalized;
            for (int j = 0; j < coordinates.Length; j++)
            {
                savedPositions[j] = coordinates[j].jointPosition[0];
                savedVelocities[j] = coordinates[j].jointVelocity[0];
            }
            rigRoot.SetActive(false);
            MissingLeg = leg;
            legRoots[leg].gameObject.SetActive(false);
            rigRoot.SetActive(true);
            RefreshArticulation();
            Torso.GetJointPositions(statePositions);
            Torso.GetJointVelocities(stateVelocities);
            for (int j = 0; j < jointSlots.Length; j++)
            {
                int slot = jointSlots[j];
                if (slot < 0) continue;
                statePositions[slot] = savedPositions[j];
                stateVelocities[slot] = savedVelocities[j];
            }
            Torso.TeleportRoot(pos, rot);
            Torso.SetJointPositions(statePositions);
            Torso.SetJointVelocities(stateVelocities);
            Torso.angularVelocity = angular;
            Torso.linearVelocity = vel;
            supports &= ~(1 << leg);
            float mass = 0f;
            foreach (var link in Links)
                if (link.gameObject.activeInHierarchy) mass += link.mass;
            LastBreakImpulse = away * (mass * impulsePerMass);
            Torso.WakeUp();
            Torso.AddForceAtPosition(LastBreakImpulse, hip, ForceMode.Impulse);
        }

        void FixedUpdate()
        {
            if(frictionTorques.Count==0)return;
            Torso.GetJointVelocities(jointSpeeds);
            for(int j=0;j<jointSlots.Length;j++){
                int slot=jointSlots[j];
                if (slot < 0) continue;
                // Smooth the change in sign over 0.1 rad/s to avoid chatter at rest.
                frictionTorques[slot]=-source.joints[j].friction*Mathf.Clamp(jointSpeeds[slot]/.1f,-1f,1f);
            }
            Torso.SetJointForces(frictionTorques);
        }

        static void ConfigureBody(ArticulationBody ab,Body data)
        {
            // Auxiliary ankle coordinates are links without source mass of their own.
            ab.mass=data?.mass??.001f;
            ab.automaticCenterOfMass=false;ab.centerOfMass=data?.center??Vector3.zero;
            ab.automaticInertiaTensor=false;ab.inertiaTensor=data?.inertia??Vector3.one*.00001f;
            ab.inertiaTensorRotation=data?.inertiaRotation??Quaternion.identity;
            ab.angularDamping=0;ab.linearDamping=0;ab.maxAngularVelocity=60;
            ab.sleepThreshold=0;ab.solverIterations=12;ab.solverVelocityIterations=4;
        }

        Collider MakeShape(Shape s,Transform host)
        {
            Transform t=Child(host,s.name,s.local,s.rotation);
            Collider col;
            switch(s.type){
                case 2:
                    var sphere=t.gameObject.AddComponent<SphereCollider>();sphere.radius=s.size.x;col=sphere;
                    if(s.pad>=0){pads[s.pad]=sphere; padByCollider.Add(sphere,s.pad);}
                    break;
                case 3:
                    var capsule=t.gameObject.AddComponent<CapsuleCollider>();
                    capsule.direction=1;capsule.radius=s.size.x;capsule.height=2*(s.size.x+s.size.y);col=capsule;break;
                case 5: case 7:
                    var hull=t.gameObject.AddComponent<MeshCollider>();hull.convex=true;
                    if(s.type==5){t.localScale=new Vector3(s.size.x,s.size.y,s.size.x);hull.sharedMesh=cylinder;}
                    else hull.sharedMesh=hulls[s.mesh];
                    col=hull;break;
                case 6:
                    var box=t.gameObject.AddComponent<BoxCollider>();box.size=2*new Vector3(s.size.x,s.size.z,s.size.y);col=box;break;
                default:throw new InvalidOperationException("Unknown source collision shape "+s.type);
            }
            col.sharedMaterial=Surface(s.friction);col.contactOffset=.001f;
            return col;
        }

        void SetInitialLocalTransforms()
        {
            Torso.transform.SetLocalPositionAndRotation(source.bodies[0].initialPos,source.bodies[0].initialRot);
            for(int j=0;j<36;j++){
                var cfg=source.joints[j];var b=source.bodies[cfg.link];
                bool first=j==0 || source.joints[j-1].link!=cfg.link;
                Quaternion rest=first?b.rotation:Quaternion.identity, swing=Quaternion.AngleAxis(cfg.initial*Mathf.Rad2Deg,cfg.axis);
                Vector3 offset=(first?b.local:Vector3.zero)+rest*(cfg.anchor-swing*cfg.anchor);
                coordinates[j].transform.SetLocalPositionAndRotation(offset,rest*swing);
            }
        }

        public void ResetPose()
        {
            if(!rigRoot){Build();return;}
            if (MissingLeg >= 0)
            {
                rigRoot.SetActive(false);
                legRoots[MissingLeg].gameObject.SetActive(true);
                MissingLeg = -1;
                rigRoot.SetActive(true);
                RefreshArticulation();
            }
            LastBreakImpulse = Vector3.zero;
            // Set reduced coordinates on the native island, and publish corresponding
            // Transform poses immediately so spawning before the first solve is exact.
            SetInitialLocalTransforms();
            Torso.TeleportRoot(transform.TransformPoint(source.bodies[0].initialPos),transform.rotation*source.bodies[0].initialRot);
            Torso.SetJointPositions(initialQ);Torso.SetJointVelocities(zeroVelocity);
            Torso.SetJointForces(zeroVelocity);
            Torso.linearVelocity=Vector3.zero;Torso.angularVelocity=Vector3.zero;
            supports=0;nonFoot=false;contactTime=double.NegativeInfinity;
            for(int i=0;i<24;i++){actions[i]=0;targets[i]=motors[i].hold;SetTarget(i);}
            Torso.WakeUp();
        }

        void SetTarget(int i)
        {
            var drive=drives[i].xDrive;drive.target=targets[i]*Mathf.Rad2Deg;drives[i].xDrive=drive;
        }
        public void SetActions(float[] normalized24)
        {
            if(normalized24==null || normalized24.Length!=24)throw new ArgumentException("Expected 24 continuous joint actions");
            for(int i=0;i<24;i++){
                if (!HasLeg(motorLeg[i])) continue;
                var cfg=motors[i];float u=Mathf.Clamp(normalized24[i],-1f,1f);
                actions[i]=u;
                float requested=cfg.hold+u*(u<0?cfg.hold-cfg.low:cfg.high-cfg.hold);
                targets[i]+=.1f*(float)Math.Tanh((requested-targets[i])/.2f);SetTarget(i);
            }
        }
        public float LastAction(int i)=>actions[i];
        public float TargetAngle(int i)=>targets[i];
        public float NormalizedTarget(int i)=>HasLeg(motorLeg[i]) ? 2f*(targets[i]-motors[i].low)/(motors[i].high-motors[i].low)-1f : 0f;
        public bool HasMotor(int i) => HasLeg(motorLeg[i]);
        public bool HasJoint(int i) => HasLeg(jointLeg[i]);
        public float JointPosition(int coord)=>HasLeg(jointLeg[coord]) ? coordinates[coord].jointPosition[0] : 0f;
        public float JointVelocity(int coord)=>HasLeg(jointLeg[coord]) ? coordinates[coord].jointVelocity[0] : 0f;
        public Vector3 PadPosition(int leg)=>pads[leg].transform.position;
        public Vector3 HipPosition(int leg)=>legRoots[leg].position;
        public float PadRadius(int leg)=>pads[leg].radius;
        public Collider TerrainCollider => terrain;
        public int LegIndexOf(Transform t)
        {
            if (!t || legRoots == null) return -1;
            for (int i = 0; i < legRoots.Length; i++)
                if (legRoots[i] && t.IsChildOf(legRoots[i])) return i;
            return -1;
        }
        public float GroundHeight(Vector3 worldPos)
        {
            var p=transform.InverseTransformPoint(worldPos);var g=source.terrain;
            float h=g.Top(Mathf.FloorToInt((p.x-g.x0)/g.pitch+.5f),Mathf.FloorToInt((g.z0-p.z)/g.pitch+.5f));
            return transform.position.y+h;
        }

        internal void RecordContacts(Collision collision)
        {
            double now=Time.fixedTimeAsDouble;
            if(now!=contactTime){contactTime=now;supports=0;nonFoot=false;}
            for(int i=0;i<collision.contactCount;i++){
                ContactPoint cp=collision.GetContact(i);
                Collider own;
                Vector3 n;
                if(cp.otherCollider==terrain){own=cp.thisCollider;n=cp.normal;}
                else if(cp.thisCollider==terrain){own=cp.otherCollider;n=-cp.normal;}
                else continue;
                if(Mathf.Abs(Vector3.Dot(cp.impulse,n)) <= .1f*Time.fixedDeltaTime)continue;
                if(!padByCollider.TryGetValue(own,out int leg)) nonFoot=true;
                else if(Vector3.Dot(n,transform.up)>.5f)supports|=1<<leg;
            }
        }

        public float[] VisualPose()
        {
            for(int i=0;i<25;i++){
                Vector3 p=transform.InverseTransformPoint(BodyTransforms[i].position);
                Quaternion q=Quaternion.Inverse(transform.rotation)*BodyTransforms[i].rotation;
                int k=i*7;visualPose[k]=p.x;visualPose[k+1]=p.z;visualPose[k+2]=p.y;
                visualPose[k+3]=q.w;visualPose[k+4]=-q.x;visualPose[k+5]=-q.z;visualPose[k+6]=-q.y;
            }
            return visualPose;
        }
    }
}
