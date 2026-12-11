using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    /// <summary>
    /// Self-contained procedural visual effects for the ONNX Showcase scene:
    /// - Crisp spark burst when a leg is broken (keys 1..6)
    /// - Subtle expanding ring when the Gold Spider lands a stomp hit
    /// </summary>
    public sealed class OnnxShowcaseEffects : MonoBehaviour
    {
        float age;
        float duration = 0.5f;
        Vector3 velocity;
        float gravity;
        float startScale;
        float endScale;
        bool ringMode;
        Material mat;
        Color baseColor;

        static Shader cachedShader;
        static Shader ParticleShader =>
            cachedShader ??= (GraphicsSettings.currentRenderPipeline == null
                ? (Shader.Find("Unlit/Color") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard"))
                : (Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Standard")));

        static Material MakeMat(Color c)
        {
            var m = new Material(ParticleShader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            return m;
        }

        public static void SpawnBreakBurst(Vector3 center, float floorY)
        {
            // Bright flash sphere at broken hip
            SpawnShard(center, Vector3.zero, 0f, 0.08f, 0.34f, 0.22f, new Color(1.0f, 0.65f, 0.18f), PrimitiveType.Sphere);

            // Flying metallic-gold & spark debris
            for (int i = 0; i < 14; i++)
            {
                Vector3 dir = UnityEngine.Random.onUnitSphere;
                dir.y = Mathf.Abs(dir.y) * 0.85f + 0.25f;
                dir.Normalize();
                float spd = UnityEngine.Random.Range(1.4f, 3.6f);
                Color col = (i % 3 == 0)
                    ? new Color(1.0f, 0.84f, 0.25f)
                    : (i % 3 == 1 ? new Color(1.0f, 0.42f, 0.12f) : new Color(0.25f, 0.27f, 0.31f));
                SpawnShard(center, dir * spd, 8.5f, 0.045f, 0.008f, UnityEngine.Random.Range(0.32f, 0.55f), col, PrimitiveType.Cube);
            }

            // Ground ring pulse
            SpawnRing(new Vector3(center.x, floorY + 0.012f, center.z), 0.10f, 0.55f, 0.38f, new Color(1.0f, 0.48f, 0.14f));
        }

        public static void SpawnStompRing(Vector3 padPos, float floorY, bool validHit)
        {
            Color col = validHit ? new Color(0.22f, 0.92f, 0.48f) : new Color(1.0f, 0.72f, 0.22f);
            SpawnRing(new Vector3(padPos.x, floorY + 0.015f, padPos.z), 0.08f, validHit ? 0.52f : 0.34f, 0.40f, col);
        }

        static void SpawnShard(Vector3 pos, Vector3 vel, float grav, float s0, float s1, float dur, Color col, PrimitiveType prim)
        {
            var go = GameObject.CreatePrimitive(prim);
            go.name = "ShowcaseFxShard";
            var colComp = go.GetComponent<Collider>();
            if (colComp) Destroy(colComp);
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * s0;
            go.transform.rotation = UnityEngine.Random.rotation;

            var fx = go.AddComponent<OnnxShowcaseEffects>();
            fx.velocity = vel;
            fx.gravity = grav;
            fx.startScale = s0;
            fx.endScale = s1;
            fx.duration = dur;
            fx.baseColor = col;
            fx.mat = MakeMat(col);
            go.GetComponent<Renderer>().sharedMaterial = fx.mat;
        }

        static void SpawnRing(Vector3 pos, float r0, float r1, float dur, Color col)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = "ShowcaseFxRing";
            var colComp = go.GetComponent<Collider>();
            if (colComp) Destroy(colComp);
            go.transform.position = pos;
            go.transform.localScale = new Vector3(r0 * 2f, 0.004f, r0 * 2f);

            var fx = go.AddComponent<OnnxShowcaseEffects>();
            fx.ringMode = true;
            fx.startScale = r0 * 2f;
            fx.endScale = r1 * 2f;
            fx.duration = dur;
            fx.baseColor = col;
            fx.mat = MakeMat(col);
            go.GetComponent<Renderer>().sharedMaterial = fx.mat;
        }

        void Update()
        {
            age += Time.deltaTime;
            float t = Mathf.Clamp01(age / Mathf.Max(0.01f, duration));
            if (ringMode)
            {
                float d = Mathf.Lerp(startScale, endScale, 1f - (1f - t) * (1f - t));
                transform.localScale = new Vector3(d, Mathf.Lerp(0.005f, 0.0005f, t), d);
            }
            else
            {
                velocity.y -= gravity * Time.deltaTime;
                transform.position += velocity * Time.deltaTime;
                float s = Mathf.Lerp(startScale, endScale, t);
                transform.localScale = Vector3.one * s;
            }
            if (mat)
            {
                Color faded = Color.Lerp(baseColor, Color.black, t * 0.85f);
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", faded);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", faded);
            }
            if (age >= duration)
            {
                if (mat) Destroy(mat);
                Destroy(gameObject);
            }
        }
    }
}
