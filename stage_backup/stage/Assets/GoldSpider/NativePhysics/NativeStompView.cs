using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    [RequireComponent(typeof(NativeStompAgent))]
    public sealed class NativeStompView : MonoBehaviour
    {
        [SerializeField] Camera gameCamera;
        NativeStompAgent agent;
        GoldSpiderVisuals robot;
        GoldSpiderSmallPlayerView target;
        Material marker;
        bool bound;
        bool? hitColor;
        int visibleMissingLeg = -1;

        public bool Bound => bound;
        public int VisibleParts => robot ? robot.RenderedParts : 0;
        public void Configure(Camera arenaCamera) => gameCamera = arenaCamera;

        void Awake() => agent = GetComponent<NativeStompAgent>();

        void LateUpdate()
        {
            var rig = agent.Rig;
            if (!rig || rig.BodyTransforms == null || !rig.Torso) return;
            if (!bound)
            {
                robot = gameObject.AddComponent<GoldSpiderVisuals>();
                robot.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"));
                robot.BindNative(rig.BodyNames);
                var go = new GameObject(agent.DamageExperiment ? "Moving target" : "Stationary target");
                go.transform.SetParent(transform, false);
                target = go.AddComponent<GoldSpiderSmallPlayerView>();
                var shader = GraphicsSettings.currentRenderPipeline == null ? Shader.Find("Unlit/Color") :
                    Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Unlit");
                if (!shader) throw new InvalidOperationException("Missing target material shader.");
                marker = new Material(shader);
                target.Build(marker);
                bound = true;
            }
            if (visibleMissingLeg != agent.MissingLeg)
            {
                visibleMissingLeg = agent.MissingLeg;
                robot.ShowLegs(visibleMissingLeg);
            }
            robot.ApplyNative(rig.BodyTransforms);
            target.transform.position = agent.TargetPosition;
            target.SetDimensions(agent.TargetRadius, agent.TargetHeight);
            if (hitColor != agent.HasHit)
            {
                hitColor = agent.HasHit;
                Color color = agent.HasHit ? new Color(.26f,.93f,.54f) : new Color(1f,.31f,.09f);
                if (marker.HasProperty("_BaseColor")) marker.SetColor("_BaseColor", color);
                if (marker.HasProperty("_Color")) marker.SetColor("_Color", color);
                if (marker.HasProperty("_UnlitColor")) marker.SetColor("_UnlitColor", color);
            }
            if (!gameCamera) return;
            Vector3 centre = rig.Torso.transform.position;
            gameCamera.transform.position = centre + new Vector3(2.16f,2.16f,-6.24f);
            gameCamera.transform.LookAt(centre + new Vector3(.4f,-.4f,0));
        }

        void OnDestroy()
        {
            if (marker) Destroy(marker);
        }
    }
}
