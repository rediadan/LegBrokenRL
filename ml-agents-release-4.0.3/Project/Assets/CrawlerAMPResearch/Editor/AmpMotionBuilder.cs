using System;
using System.Text;
using System.IO;
using System.Globalization;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using CrawlerGaitWideResearch;

namespace CrawlerAMPResearch.Editor
{
    // Constrained retargeting experiment. This is not Embark's source code.
    public static class AmpMotionBuilder
    {
        const string PreviewPath = "Assets/CrawlerReferenceGait/Scenes/CrawlerWalkingPreview_FasterLongStride.unity";
        const string SourcePath = "Assets/CrawlerGaitWideResearch/Scenes/CrawlerGaitWalk_16_arenas_spread075_stride080.unity";
        const int SampleCount = 108;

        sealed class Leg
        {
            public Transform upper, lower, distal, body;
            public Quaternion u0, l0, d0;
            public Vector3 hipBody, hipAnchor, kneeAnchor, kneeParent, ankleAnchor, ankleParent;
            public readonly float[] angles = {-30f, 0f, 30f, -30f};
            public readonly float[] previousAngles = {-30f, 0f, 30f, -30f};
            public readonly float[] low = {-60f, -20f, 0f, -70f};
            public readonly float[] high = {0f, 20f, 150f, 70f};

            public void Pose()
            {
                upper.localRotation = u0 * Quaternion.AngleAxis(angles[0], Vector3.right)
                    * Quaternion.AngleAxis(angles[1], Vector3.back);
                Vector3 hip = body.TransformPoint(hipBody);
                upper.position = hip - upper.TransformVector(hipAnchor);
                lower.localRotation = l0 * Quaternion.AngleAxis(angles[2], Vector3.right);
                lower.position = upper.TransformPoint(kneeParent) - lower.TransformVector(kneeAnchor);
                distal.localRotation = d0 * Quaternion.AngleAxis(angles[3], Vector3.right);
                distal.position = lower.TransformPoint(ankleParent) - distal.TransformVector(ankleAnchor);
            }

            public float Score(Vector3 target)
            {
                Pose();
                Vector3 delta = distal.TransformPoint(Vector3.up) - target;
                float smooth = 0f;
                for(int j=0;j<4;j++) smooth += (angles[j]-previousAngles[j])*(angles[j]-previousAngles[j]);
                return delta.x * delta.x + 9f * delta.y * delta.y + delta.z * delta.z + 0.00002f*smooth;
            }

            float Optimize(Vector3 target)
            {
                float best = Score(target);
                // Warm-start from the prior frame and optimize only within configured joint ranges.
                for (float step = 32f; step >= 0.25f; step *= 0.5f)
                {
                    bool changed = true; int passes = 0;
                    while (changed && passes++ < 20)
                    {
                        changed = false;
                        for (int j = 0; j < angles.Length; j++)
                        {
                            float old = angles[j], bestAngle = old;
                            for (int direction = -1; direction <= 1; direction += 2)
                            {
                                angles[j] = Mathf.Clamp(old + step * direction, low[j], high[j]);
                                float score = Score(target);
                                if (score + 1e-8f < best) { best = score; bestAngle = angles[j]; changed = true; }
                            }
                            angles[j] = bestAngle;
                        }
                    }
                }
                return best;
            }

            public float Fit(Vector3 target)
            {
                Array.Copy(angles,previousAngles,4);
                float best = Optimize(target);
                var bestAngles = (float[])angles.Clone();
                if (best > 0.0025f)
                {
                    float[][] starts = {
                        new float[]{-60f,0f,120f,-70f}, new float[]{-55f,0f,70f,-60f},
                        new float[]{-40f,0f,100f,-50f}, new float[]{-20f,0f,140f,-70f},
                        new float[]{-45f,-15f,50f,-50f}, new float[]{-45f,15f,50f,-50f},
                        new float[]{-60f,0f,10f,60f}
                    };
                    foreach (var start in starts)
                    {
                        Array.Copy(start, angles, 4);
                        float trial=Optimize(target);
                        if(trial<best){best=trial;Array.Copy(angles,bestAngles,4);}
                    }
                }
                Array.Copy(bestAngles,angles,4);
                Pose();
                return Vector3.Distance(distal.TransformPoint(Vector3.up), target);
            }
        }

        static Leg Capture(Transform body, Transform upper, Transform lower, Transform distal)
        {
            var h=upper.GetComponent<ConfigurableJoint>();
            var k=lower.GetComponent<ConfigurableJoint>();
            var f=distal.GetComponent<ConfigurableJoint>();
            return new Leg { body=body, upper=upper, lower=lower, distal=distal,
                u0=upper.localRotation, l0=lower.localRotation, d0=distal.localRotation,
                hipBody=body.InverseTransformPoint(h.connectedBody.transform.TransformPoint(h.connectedAnchor)),
                hipAnchor=h.anchor, kneeAnchor=k.anchor, kneeParent=k.connectedAnchor,
                ankleAnchor=f.anchor, ankleParent=f.connectedAnchor };
        }

        public static void Analyze() { BuildReference(false); }
        public static void ExportReference() { BuildReference(true); }

        static void BuildReference(bool export)
        {
            var source = SceneManager.GetActiveScene();
            if (EditorApplication.isPlayingOrWillChangePlaymode || SceneManager.sceneCount != 1 ||
                source.isDirty || (source.path != SourcePath && source.path != AmpSceneBuilder.TargetPath))
                throw new InvalidOperationException("Open the clean source 16-arena scene before analysis.");
            var original = GameObject.Find("GaitCrawler_0").GetComponent<GaitCrawlerAgent>();
            Scene preview = default, temp = default;
            try
            {
                preview = EditorSceneManager.OpenScene(PreviewPath, OpenSceneMode.Additive);
                GameObject reference = null;
                foreach (var root in preview.GetRootGameObjects()) if (root.name == "ReferenceGaitPreview") reference = root;
                if (reference == null) throw new InvalidOperationException("Reference scene missing stage.");
                var clip = reference.GetComponent<Animation>().clip;
                if (Mathf.Abs(clip.length-1.35f)>0.0001f)
                    throw new InvalidOperationException("Reference length must be 1.35 seconds for 0.1s transitions.");
                var referenceBody = reference.transform.Find("ReferenceCrawler/Body");
                temp = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                SceneManager.SetActiveScene(temp);
                var stage = new GameObject("ConstrainedReferencePreview");
                var robot = UnityEngine.Object.Instantiate(original.gameObject);
                robot.transform.SetParent(stage.transform, false);
                robot.transform.localPosition = new Vector3(0f, 1.2f, 0f);
                robot.transform.localRotation = Quaternion.identity;
                var agent = robot.GetComponent<GaitCrawlerAgent>();
                var body = agent.Body;
                var legs = new Leg[4];
                for (int i=0;i<4;i++) legs[i]=Capture(body,agent.Upper[i],agent.Lower[i],agent.Distal[i]);
                float sum=0f,max=0f,maxY=0f,minFootY=10f,maxJump=0f; int n=0, jumpSample=-1, jumpLeg=-1;
                var previous = new Vector3[4]; var first = new Vector3[4];
                var details = new StringBuilder();
                var csv = new StringBuilder("phase,l0x,l0y,l0z,l1x,l1y,l1z,l2x,l2y,l2z,l3x,l3y,l3z\n");
                for (int iteration=0;iteration<SampleCount*2;iteration++)
                {
                    int sample=iteration%SampleCount;
                    clip.SampleAnimation(reference, clip.length * sample / SampleCount);
                    if(iteration>=SampleCount) csv.Append(((float)sample/SampleCount).ToString("R",CultureInfo.InvariantCulture));
                    for (int i=0;i<4;i++)
                    {
                        var foot=referenceBody.Find("leg"+i+"/foreleg"+i+"/DistalLeg"+i);
                        Vector3 target=foot.TransformPoint(Vector3.up);
                        float e=legs[i].Fit(target);
                        if(iteration<SampleCount) continue;
                        Vector3 fitted=legs[i].distal.TransformPoint(Vector3.up);
                        Vector3 local=body.InverseTransformPoint(legs[i].distal.position);
                        csv.Append(',').Append(local.x.ToString("R",CultureInfo.InvariantCulture));
                        csv.Append(',').Append(local.y.ToString("R",CultureInfo.InvariantCulture));
                        csv.Append(',').Append(local.z.ToString("R",CultureInfo.InvariantCulture));
                        maxY=Mathf.Max(maxY,Mathf.Abs(fitted.y-target.y)); minFootY=Mathf.Min(minFootY,fitted.y);
                        if(sample==0) first[i]=fitted; else { float jump=Vector3.Distance(fitted,previous[i]); if(jump>maxJump){maxJump=jump;jumpSample=sample;jumpLeg=i;} }
                        previous[i]=fitted;
                        sum+=e;max=Mathf.Max(max,e);n++;
                        if(sample==0) details.Append(" leg").Append(i).Append("=").Append(e.ToString("F3"))
                            .Append(" xyz=").Append(fitted.ToString("F3")).Append(" target=").Append(target.ToString("F3"))
                            .Append(" ang=").Append(string.Join(",",Array.ConvertAll(legs[i].angles, x=>x.ToString("F1"))));
                    }
                    if(iteration>=SampleCount) csv.Append('\n');
                }
                for(int i=0;i<4;i++){float jump=Vector3.Distance(previous[i],first[i]); if(jump>maxJump){maxJump=jump;jumpSample=0;jumpLeg=i;}}
                if (export)
                {
                    if (maxY > 0.03f || minFootY < -0.01f || maxJump > 0.12f)
                        throw new InvalidOperationException("Retarget quality guard failed; no reference data saved.");
                    const string folder="Assets/CrawlerAMPResearch/Reference";
                    const string path=folder+"/amp_reference_motion.csv";
                    if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets/CrawlerAMPResearch","Reference");
                    if (File.Exists(path)) throw new InvalidOperationException("Reference file exists; refusing to overwrite.");
                    File.WriteAllText(path, csv.ToString(), new UTF8Encoding(false));
                    AssetDatabase.ImportAsset(path);
                    Debug.Log("AMP_REFERENCE_EXPORTED path="+path+" samples="+SampleCount+" decisionSampleOffset=8 fixedDt=0.02 decisionPeriod=5");
                }
                Debug.Log("AMP_RETARGET_ANALYSIS meanError="+(sum/n).ToString("F4")+" maxError="+max.ToString("F4")+" maxYError="+maxY.ToString("F4")+" minFootY="+minFootY.ToString("F4")+" maxFrameJump="+maxJump.ToString("F4")+" jumpSample="+jumpSample+" jumpLeg="+jumpLeg+" frames="+SampleCount+details);
            }
            finally
            {
                if (temp.IsValid() && temp.isLoaded) EditorSceneManager.CloseScene(temp, true);
                if (preview.IsValid() && preview.isLoaded) EditorSceneManager.CloseScene(preview, true);
                SceneManager.SetActiveScene(source);
            }
        }
    }
}
