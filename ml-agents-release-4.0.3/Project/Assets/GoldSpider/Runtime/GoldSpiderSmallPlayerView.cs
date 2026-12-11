using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    public sealed class GoldSpiderSmallPlayerView : MonoBehaviour
    {
        Transform lower, upper, shaft;
        Renderer lowerRenderer, upperRenderer;
        ParticleSystem sparks;
        Material sparkMaterial;
        float lastRadius = -1f, lastHeight = -1f;
        public int TotalBursts { get; private set; }
        public int EpisodeBursts { get; private set; }
        public JObject LastBurst { get; private set; }
        public Vector3 BurstPosition { get; private set; }
        public Vector3 RenderedSize
        {
            get
            {
                var bounds = lowerRenderer.bounds;
                bounds.Encapsulate(upperRenderer.bounds);
                return bounds.size;
            }
        }

        static Transform MakeMesh(PrimitiveType primitive, string name, Transform parent, Material material)
        {
            var obj = GameObject.CreatePrimitive(primitive);
            obj.name = name;
            obj.transform.SetParent(parent, false);
            var collider = obj.GetComponent<Collider>();
            collider.enabled = false;
            Destroy(collider);
            var renderer = obj.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return obj.transform;
        }

        public void Build(Material material)
        {
            lower = MakeMesh(PrimitiveType.Sphere, "Lower cap", transform, material);
            upper = MakeMesh(PrimitiveType.Sphere, "Upper cap", transform, material);
            shaft = MakeMesh(PrimitiveType.Cylinder, "Capsule side", transform, material);
            lowerRenderer = lower.GetComponent<Renderer>();
            upperRenderer = upper.GetComponent<Renderer>();

            var emitter = new GameObject("Leg loss burst");
            emitter.SetActive(false);
            emitter.transform.SetParent(transform.parent, false);
            sparks = emitter.AddComponent<ParticleSystem>();
            var main = sparks.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = .3f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.14f, .32f);
            main.startSize = new ParticleSystem.MinMaxCurve(.025f, .065f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(.4f, 1.8f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f,.28f,.06f), new Color(1f,.88f,.22f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.useUnscaledTime = true;
            main.maxParticles = 24;
            var emission = sparks.emission;
            emission.enabled = false;
            var shape = sparks.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = .035f;
            var shader = GraphicsSettings.currentRenderPipeline == null ? Shader.Find("Particles/Standard Unlit")
                : Shader.Find("Universal Render Pipeline/Particles/Unlit") ?? Shader.Find("HDRP/Particles/Unlit");
            if (!shader) shader = Shader.Find("Sprites/Default");
            sparkMaterial = new Material(shader ? shader : material.shader) {name="Leg removal sparks"};
            sparks.GetComponent<ParticleSystemRenderer>().sharedMaterial = sparkMaterial;
            emitter.SetActive(true);
        }

        public void BeginEpisode()
        {
            EpisodeBursts = 0;
            sparks.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        public void SetDimensions(float radius, float height)
        {
            if (radius == lastRadius && height == lastHeight) return;
            if (!(radius > 0f && height >= 2f * radius)) throw new InvalidDataException("Invalid player capsule dimensions.");
            float diameter = 2f * radius, halfShaft = .5f * (height - diameter);
            lower.localScale = upper.localScale = Vector3.one * diameter;
            lower.localPosition = Vector3.down * halfShaft;
            upper.localPosition = Vector3.up * halfShaft;
            shaft.gameObject.SetActive(halfShaft > 0f);
            shaft.localScale = new Vector3(diameter, halfShaft, diameter);
            lastRadius = radius;
            lastHeight = height;
        }

        public void ShowRemoval(JObject evt, int episode, int decision, int leg)
        {
            if ((int)evt["leg"] != leg || leg < 0 || leg >= 6 || EpisodeBursts != 0)
                throw new InvalidDataException("Unexpected repeated or mismatched leg-removal event.");
            var p = (JArray)evt["position"];
            BurstPosition = new Vector3((float)p[0], (float)p[2], (float)p[1]);
            if (!float.IsFinite(BurstPosition.sqrMagnitude)) throw new InvalidDataException("Invalid burst origin.");
            sparks.transform.localPosition = BurstPosition;
            sparks.Play(false);
            sparks.Emit(20);
            LastBurst = (JObject)evt.DeepClone();
            LastBurst["episode"] = episode;
            LastBurst["decision"] = decision;
            EpisodeBursts++;
            TotalBursts++;
        }

        public JObject Diagnostics(Vector2 velocity)
        {
            Vector3 centre = transform.localPosition, size = RenderedSize;
            return new JObject {
                ["centreUnityLocal"]=new JArray(centre.x,centre.y,centre.z),
                ["sizeUnity"]=new JArray(size.x,size.y,size.z),
                ["burstCount"]=TotalBursts, ["episodeBurstCount"]=EpisodeBursts,
                ["burstUnityLocal"]=new JArray(BurstPosition.x,BurstPosition.y,BurstPosition.z),
                ["lastBurst"]=LastBurst?.DeepClone(),
                ["projectedPlayerVelocity"]=new JArray(velocity.x,velocity.y)
            };
        }

        void OnDestroy()
        {
            if (sparkMaterial) Destroy(sparkMaterial);
            if (sparks) Destroy(sparks.gameObject);
        }
    }
}
