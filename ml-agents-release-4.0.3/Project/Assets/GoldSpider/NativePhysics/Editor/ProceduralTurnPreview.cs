using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace GoldSpider.Editor
{
    /// <summary>
    /// Renders an isolated PreviewScene capture of GoldSpiderProceduralTurn using the real
    /// GoldSpiderVisuals 3D meshes without modifying or dirtying any open Unity scene.
    /// Outputs PNG frames + frame metadata JSON for GIF assembly.
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    public static class ProceduralTurnPreview
    {
        [Serializable] sealed class FrameMeta
        {
            public string mode;
            public int frame;
            public int missingLeg;
            public float timeSec;
            public float yawDeg;
            public int supportCount;
            public float maxIkErrorMm;
            public float[] torsoXZ;
            public float[] forwardXZ;
            public float[] footXZ;       // 12 floats (6 * xz)
            public float[] footLift;     // 6 floats
            public float[] targetXZ;     // 12 floats (6 * xz)
            public bool[] stepping;      // 6 bools
            public bool[] active;        // 6 bools
        }

        [Serializable] sealed class CaptureManifest
        {
            public int width;
            public int height;
            public int fps;
            public List<FrameMeta> frames = new List<FrameMeta>();
        }

        [Serializable] sealed class RecordedFrame
        {
            public int episode;
            public int decision;
            public int missingLeg;
            public int supportMask;
            public int turnsCompleted;
            public float totalYawTurnedDeg;
            public float[] targetPos;      // 3 floats
            public float[] bodyPos;        // 75 floats (25 * 3)
            public float[] bodyRot;        // 100 floats (25 * 4)
            public float[] footPos;        // 18 floats (6 * 3)
            public float[] footLift;       // 6 floats
            public float groundY;
        }

        [Serializable] sealed class RecordedClip
        {
            public string[] bodyNames;
            public List<RecordedFrame> frames = new List<RecordedFrame>();
        }

        const string PrefPathKey = "GoldSpider_LiveRecordPath";
        const string PrefStrideKey = "GoldSpider_LiveRecordStride";
        const string PrefMaxEpKey = "GoldSpider_LiveRecordMaxEp";
        static int liveEpisode = 0;
        static int liveLastDecision = -1;
        static RecordedClip liveClip;
        static NativeStompAgent liveHookedAgent;

        static ProceduralTurnPreview()
        {
            if (!string.IsNullOrEmpty(UnityEditor.EditorPrefs.GetString(PrefPathKey, "")))
            {
                liveEpisode = 0;
                liveLastDecision = -1;
                liveClip = new RecordedClip();
                UnityEditor.EditorApplication.update += PollHookAgent;
                UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }
        }

        public static string ArmLiveRecorder(string outJsonPath, int sampleStride = 2, int maxEpisodes = 2)
        {
            DisarmLiveRecorder();
            UnityEditor.EditorPrefs.SetString(PrefPathKey, outJsonPath);
            UnityEditor.EditorPrefs.SetInt(PrefStrideKey, Mathf.Max(1, sampleStride));
            UnityEditor.EditorPrefs.SetInt(PrefMaxEpKey, Mathf.Max(1, maxEpisodes));
            liveEpisode = 0;
            liveLastDecision = -1;
            liveClip = new RecordedClip();
            UnityEditor.EditorApplication.update += PollHookAgent;
            UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeChanged;
            return $"Armed live recorder (domain-reload safe) -> {outJsonPath} (stride={sampleStride}, maxEpisodes={maxEpisodes})";
        }

        public static string DisarmLiveRecorder()
        {
            UnityEditor.EditorApplication.update -= PollHookAgent;
            UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            if (liveHookedAgent != null)
            {
                liveHookedAgent.AfterDecision -= OnAgentDecision;
                liveHookedAgent = null;
            }
            string path = UnityEditor.EditorPrefs.GetString(PrefPathKey, "");
            if (liveClip != null && !string.IsNullOrEmpty(path) && liveClip.frames.Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonUtility.ToJson(liveClip), new UTF8Encoding(false));
            }
            int count = liveClip?.frames.Count ?? 0;
            liveClip = null;
            UnityEditor.EditorPrefs.DeleteKey(PrefPathKey);
            return $"Disarmed recorder ({count} frames saved to {path})";
        }

        static void OnPlayModeChanged(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
                DisarmLiveRecorder();
        }

        static void PollHookAgent()
        {
            if (!UnityEditor.EditorApplication.isPlaying || liveHookedAgent != null) return;
            var agents = UnityEngine.Object.FindObjectsByType<NativeStompAgent>(FindObjectsSortMode.None);
            foreach (var a in agents)
            {
                if (a.ArenaIndex == 0 && a.Rig != null && a.Rig.BodyTransforms != null)
                {
                    liveHookedAgent = a;
                    liveClip ??= new RecordedClip();
                    liveClip.bodyNames = a.Rig.BodyNames;
                    liveHookedAgent.AfterDecision += OnAgentDecision;
                    break;
                }
            }
        }

        static void OnAgentDecision(NativeStompAgent agent)
        {
            int maxEpisodes = UnityEditor.EditorPrefs.GetInt(PrefMaxEpKey, 2);
            int stride = UnityEditor.EditorPrefs.GetInt(PrefStrideKey, 2);
            string path = UnityEditor.EditorPrefs.GetString(PrefPathKey, "");
            if (liveClip == null || string.IsNullOrEmpty(path) || liveEpisode >= maxEpisodes) return;
            if (agent.Decisions <= liveLastDecision)
            {
                liveEpisode++;
                if (liveEpisode >= maxEpisodes)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, JsonUtility.ToJson(liveClip), new UTF8Encoding(false));
                    return;
                }
            }
            liveLastDecision = agent.Decisions;
            if ((agent.Decisions - 1) % stride != 0) return;

            var rig = agent.Rig;
            var bodies = rig.BodyTransforms;
            var bp = new float[bodies.Length * 3];
            var br = new float[bodies.Length * 4];
            for (int i = 0; i < bodies.Length; i++)
            {
                Vector3 p = bodies[i].position;
                Quaternion r = bodies[i].rotation;
                bp[i * 3] = p.x; bp[i * 3 + 1] = p.y; bp[i * 3 + 2] = p.z;
                br[i * 4] = r.x; br[i * 4 + 1] = r.y; br[i * 4 + 2] = r.z; br[i * 4 + 3] = r.w;
            }
            var fp = new float[18];
            var fl = new float[6];
            for (int leg = 0; leg < 6; leg++)
            {
                Vector3 pad = rig.PadPosition(leg);
                fp[leg * 3] = pad.x; fp[leg * 3 + 1] = pad.y; fp[leg * 3 + 2] = pad.z;
                fl[leg] = rig.HasLeg(leg) ? Mathf.Max(0f, pad.y - rig.PadRadius(leg) - rig.GroundHeight(pad)) : 0f;
            }
            Vector3 tp = agent.TargetPosition;
            liveClip.frames.Add(new RecordedFrame
            {
                episode = liveEpisode,
                decision = agent.Decisions,
                missingLeg = agent.MissingLeg,
                supportMask = agent.SupportMask,
                turnsCompleted = agent.TurnsCompleted,
                totalYawTurnedDeg = agent.TotalYawTurnedDeg,
                targetPos = new[] { tp.x, tp.y, tp.z },
                bodyPos = bp,
                bodyRot = br,
                footPos = fp,
                footLift = fl,
                groundY = rig.GroundHeight(rig.Torso.transform.position)
            });
        }

        public static string RenderRecordedPoses(string recordedJsonPath, string outputDir, int width = 560, int height = 380, int fps = 15)
        {
            var clip = JsonUtility.FromJson<RecordedClip>(File.ReadAllText(recordedJsonPath, Encoding.UTF8));
            if (clip == null || clip.frames == null || clip.frames.Count == 0)
                throw new InvalidOperationException("No recorded frames found in " + recordedJsonPath);

            Directory.CreateDirectory(outputDir);
            Scene previewScene = EditorSceneManager.NewPreviewScene();
            var toDestroy = new List<UnityEngine.Object>();
            RenderTexture rt = null;
            Texture2D tex = null;

            try
            {
                var rootGo = new GameObject("RecordedReplayRoot");
                rootGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(rootGo, previewScene);
                toDestroy.Add(rootGo);

                var visuals = rootGo.AddComponent<GoldSpiderVisuals>();
                visuals.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"));
                visuals.BindNative(clip.bodyNames);

                var linkTransforms = new Transform[clip.bodyNames.Length];
                for (int i = 0; i < linkTransforms.Length; i++)
                {
                    var go = new GameObject("pose_" + i);
                    go.hideFlags = HideFlags.HideAndDontSave;
                    go.transform.SetParent(rootGo.transform, false);
                    linkTransforms[i] = go.transform;
                }

                var keyLightGo = new GameObject("KeyLight");
                keyLightGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(keyLightGo, previewScene);
                var keyLight = keyLightGo.AddComponent<Light>();
                keyLight.type = LightType.Directional;
                keyLight.intensity = 1.25f;
                keyLight.color = new Color(1f, 0.97f, 0.92f);
                keyLightGo.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
                toDestroy.Add(keyLightGo);

                var fillLightGo = new GameObject("FillLight");
                fillLightGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(fillLightGo, previewScene);
                var fillLight = fillLightGo.AddComponent<Light>();
                fillLight.type = LightType.Directional;
                fillLight.intensity = 0.55f;
                fillLight.color = new Color(0.80f, 0.88f, 1f);
                fillLightGo.transform.rotation = Quaternion.Euler(25f, 145f, 0f);
                toDestroy.Add(fillLightGo);

                Shader unlit = GraphicsSettings.currentRenderPipeline == null
                    ? Shader.Find("Unlit/Color")
                    : Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Lit");
                Material MakeUnlit(Color c)
                {
                    var m = new Material(unlit);
                    if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                    toDestroy.Add(m);
                    return m;
                }
                Material plantedMat = MakeUnlit(new Color(0.18f, 0.90f, 0.42f));
                Material liftedMat = MakeUnlit(new Color(0.12f, 0.85f, 1.0f));
                Material targetMat = MakeUnlit(new Color(1.0f, 0.25f, 0.15f));
                Material headingMat = MakeUnlit(new Color(1.0f, 0.65f, 0.10f));

                var footMarkers = new GameObject[6];
                for (int i = 0; i < 6; i++)
                {
                    var fm = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    fm.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DestroyImmediate(fm.GetComponent<Collider>());
                    SceneManager.MoveGameObjectToScene(fm, previewScene);
                    footMarkers[i] = fm;
                    toDestroy.Add(fm);
                }

                var targetBeacon = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                targetBeacon.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DestroyImmediate(targetBeacon.GetComponent<Collider>());
                SceneManager.MoveGameObjectToScene(targetBeacon, previewScene);
                targetBeacon.transform.localScale = new Vector3(0.24f, 0.45f, 0.24f);
                targetBeacon.GetComponent<MeshRenderer>().sharedMaterial = targetMat;
                toDestroy.Add(targetBeacon);

                var headingBar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                headingBar.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DestroyImmediate(headingBar.GetComponent<Collider>());
                SceneManager.MoveGameObjectToScene(headingBar, previewScene);
                headingBar.transform.localScale = new Vector3(0.75f, 0.05f, 0.08f);
                headingBar.GetComponent<MeshRenderer>().sharedMaterial = headingMat;
                toDestroy.Add(headingBar);

                var camGo = new GameObject("PreviewCamera");
                camGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(camGo, previewScene);
                var cam = camGo.AddComponent<Camera>();
                cam.scene = previewScene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 1f);
                cam.fieldOfView = 40f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 50f;
                toDestroy.Add(camGo);

                rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                cam.targetTexture = rt;

                var manifest = new CaptureManifest { width = width, height = height, fps = fps };
                int prevMissing = -99;

                for (int idx = 0; idx < clip.frames.Count; idx++)
                {
                    var rf = clip.frames[idx];
                    if (rf.missingLeg != prevMissing)
                    {
                        visuals.ShowLegs(rf.missingLeg);
                        prevMissing = rf.missingLeg;
                    }
                    for (int i = 0; i < linkTransforms.Length; i++)
                    {
                        linkTransforms[i].SetPositionAndRotation(
                            new Vector3(rf.bodyPos[i * 3], rf.bodyPos[i * 3 + 1], rf.bodyPos[i * 3 + 2]),
                            new Quaternion(rf.bodyRot[i * 4], rf.bodyRot[i * 4 + 1], rf.bodyRot[i * 4 + 2], rf.bodyRot[i * 4 + 3]));
                    }
                    visuals.ApplyNative(linkTransforms);

                    Vector3 torso = linkTransforms[0].position;
                    Vector3 fwd = Vector3.ProjectOnPlane(linkTransforms[0].right, Vector3.up);
                    if (fwd.sqrMagnitude < 0.25f) fwd = Vector3.right; else fwd.Normalize();
                    Vector3 tgt = new Vector3(rf.targetPos[0], rf.targetPos[1], rf.targetPos[2]);
                    targetBeacon.transform.position = new Vector3(tgt.x, rf.groundY + 0.45f, tgt.z);

                    headingBar.transform.position = torso + Vector3.up * 0.28f + fwd * 0.35f;
                    headingBar.transform.rotation = Quaternion.FromToRotation(Vector3.right, fwd);

                    int supCount = 0;
                    var fXZ = new float[12];
                    var tXZ = new float[12];
                    var st = new bool[6];
                    var ac = new bool[6];
                    for (int leg = 0; leg < 6; leg++)
                    {
                        bool act = leg != rf.missingLeg;
                        ac[leg] = act;
                        bool grounded = act && (rf.supportMask & (1 << leg)) != 0;
                        if (grounded) supCount++;
                        bool lifted = act && (!grounded || rf.footLift[leg] > 0.03f);
                        st[leg] = lifted;
                        footMarkers[leg].SetActive(act);
                        Vector3 fp = new Vector3(rf.footPos[leg * 3], rf.footPos[leg * 3 + 1], rf.footPos[leg * 3 + 2]);
                        fXZ[leg * 2] = fp.x; fXZ[leg * 2 + 1] = fp.z;
                        tXZ[leg * 2] = tgt.x; tXZ[leg * 2 + 1] = tgt.z;
                        if (!act) continue;
                        if (lifted)
                        {
                            footMarkers[leg].GetComponent<MeshRenderer>().sharedMaterial = liftedMat;
                            footMarkers[leg].transform.position = fp;
                            footMarkers[leg].transform.localScale = new Vector3(0.18f, 0.09f, 0.18f);
                        }
                        else
                        {
                            footMarkers[leg].GetComponent<MeshRenderer>().sharedMaterial = plantedMat;
                            footMarkers[leg].transform.position = new Vector3(fp.x, rf.groundY + 0.015f, fp.z);
                            footMarkers[leg].transform.localScale = new Vector3(0.22f, 0.015f, 0.22f);
                        }
                    }

                    Vector3 toTgt = Vector3.ProjectOnPlane(tgt - torso, Vector3.up);
                    float yawErrDeg = toTgt.sqrMagnitude > 1e-6f ? Vector3.SignedAngle(fwd, toTgt.normalized, Vector3.up) : 0f;

                    camGo.transform.position = torso + new Vector3(0.0f, 3.85f, -4.75f);
                    camGo.transform.LookAt(torso + new Vector3(0f, -0.30f, 0f));

                    cam.Render();
                    RenderTexture.active = rt;
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;

                    string pngPath = Path.Combine(outputDir, $"frame_{idx:D4}.png");
                    File.WriteAllBytes(pngPath, tex.EncodeToPNG());

                    manifest.frames.Add(new FrameMeta
                    {
                        mode = rf.episode == 0 ? "ep0_intact_6leg" : "ep1_broken_5leg",
                        frame = idx,
                        missingLeg = rf.missingLeg,
                        timeSec = rf.decision / 30f,
                        yawDeg = yawErrDeg,
                        supportCount = supCount,
                        maxIkErrorMm = rf.totalYawTurnedDeg,
                        torsoXZ = new[] { torso.x, torso.z },
                        forwardXZ = new[] { fwd.x, fwd.z },
                        footXZ = fXZ,
                        footLift = rf.footLift,
                        targetXZ = tXZ,
                        stepping = st,
                        active = ac
                    });
                }

                string manifestPath = Path.Combine(outputDir, "manifest.json");
                File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest, true), new UTF8Encoding(false));
                return $"Rendered {clip.frames.Count} PhysX frames to {outputDir}";
            }
            finally
            {
                RenderTexture.active = null;
                if (rt) UnityEngine.Object.DestroyImmediate(rt);
                if (tex) UnityEngine.Object.DestroyImmediate(tex);
                foreach (var obj in toDestroy) if (obj) UnityEngine.Object.DestroyImmediate(obj);
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }

        public static string CapturePreview(string outputDir, int width = 640, int height = 420, int fps = 20, float turnDeg = 120f, float durationSec = 4.0f)
        {
            Directory.CreateDirectory(outputDir);
            Scene previewScene = EditorSceneManager.NewPreviewScene();
            var toDestroy = new List<UnityEngine.Object>();
            RenderTexture rt = null;
            Texture2D tex = null;

            try
            {
                var turn = new GoldSpiderProceduralTurn();
                var rootGo = new GameObject("ProceduralTurnPreviewRoot");
                rootGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(rootGo, previewScene);
                toDestroy.Add(rootGo);

                // Build real GoldSpider 3D visuals inside isolated preview scene.
                var visuals = rootGo.AddComponent<GoldSpiderVisuals>();
                visuals.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"));
                visuals.BindNative(turn.BodyNames);

                // Create dummy transforms for ApplyNative.
                var linkTransforms = new Transform[turn.BodyNames.Length];
                for (int i = 0; i < linkTransforms.Length; i++)
                {
                    var go = new GameObject("pose_" + i);
                    go.hideFlags = HideFlags.HideAndDontSave;
                    go.transform.SetParent(rootGo.transform, false);
                    linkTransforms[i] = go.transform;
                }

                // Lighting.
                var keyLightGo = new GameObject("KeyLight");
                keyLightGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(keyLightGo, previewScene);
                var keyLight = keyLightGo.AddComponent<Light>();
                keyLight.type = LightType.Directional;
                keyLight.intensity = 1.6f;
                keyLight.color = new Color(1f, 0.97f, 0.92f);
                keyLightGo.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
                toDestroy.Add(keyLightGo);

                var fillLightGo = new GameObject("FillLight");
                fillLightGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(fillLightGo, previewScene);
                var fillLight = fillLightGo.AddComponent<Light>();
                fillLight.type = LightType.Directional;
                fillLight.intensity = 0.65f;
                fillLight.color = new Color(0.80f, 0.88f, 1f);
                fillLightGo.transform.rotation = Quaternion.Euler(25f, 145f, 0f);
                toDestroy.Add(fillLightGo);

                // Foot markers (planted = green disc, stepping = cyan sphere + yellow landing marker).
                Shader unlit = GraphicsSettings.currentRenderPipeline == null
                    ? Shader.Find("Unlit/Color")
                    : Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Lit");
                Material MakeUnlit(Color c)
                {
                    var m = new Material(unlit);
                    if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                    if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                    toDestroy.Add(m);
                    return m;
                }
                Material plantedMat = MakeUnlit(new Color(0.18f, 0.90f, 0.42f));
                Material steppingMat = MakeUnlit(new Color(0.12f, 0.85f, 1.0f));
                Material landingMat = MakeUnlit(new Color(1.0f, 0.82f, 0.15f));
                Material headingMat = MakeUnlit(new Color(1.0f, 0.35f, 0.12f));

                var footMarkers = new GameObject[6];
                var landingMarkers = new GameObject[6];
                for (int i = 0; i < 6; i++)
                {
                    var fm = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    fm.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DestroyImmediate(fm.GetComponent<Collider>());
                    SceneManager.MoveGameObjectToScene(fm, previewScene);
                    fm.transform.localScale = new Vector3(0.22f, 0.015f, 0.22f);
                    footMarkers[i] = fm;
                    toDestroy.Add(fm);

                    var lm = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    lm.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DestroyImmediate(lm.GetComponent<Collider>());
                    SceneManager.MoveGameObjectToScene(lm, previewScene);
                    lm.transform.localScale = new Vector3(0.26f, 0.012f, 0.26f);
                    lm.GetComponent<MeshRenderer>().sharedMaterial = landingMat;
                    landingMarkers[i] = lm;
                    toDestroy.Add(lm);
                }

                // Heading arrow mounted above torso.
                var headingBar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                headingBar.hideFlags = HideFlags.HideAndDontSave;
                UnityEngine.Object.DestroyImmediate(headingBar.GetComponent<Collider>());
                SceneManager.MoveGameObjectToScene(headingBar, previewScene);
                headingBar.transform.localScale = new Vector3(0.75f, 0.05f, 0.08f);
                headingBar.GetComponent<MeshRenderer>().sharedMaterial = headingMat;
                toDestroy.Add(headingBar);

                // Camera in preview scene.
                var camGo = new GameObject("PreviewCamera");
                camGo.hideFlags = HideFlags.HideAndDontSave;
                SceneManager.MoveGameObjectToScene(camGo, previewScene);
                var cam = camGo.AddComponent<Camera>();
                cam.scene = previewScene;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.11f, 0.13f, 0.17f, 1f);
                cam.fieldOfView = 38f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 50f;
                toDestroy.Add(camGo);

                rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                cam.targetTexture = rt;

                var manifest = new CaptureManifest { width = width, height = height, fps = fps };
                int frameCount = Mathf.Max(10, Mathf.RoundToInt(durationSec * fps));
                float dt = 1f / fps;
                int subSteps = 4;
                float subDt = dt / subSteps;
                float yawRateRad = (turnDeg * Mathf.Deg2Rad) / durationSec;

                (string mode, int missing)[] sequences =
                {
                    ("6leg_intact", -1),
                    ("5leg_broken0", 0),
                };

                int globalIdx = 0;
                foreach (var seq in sequences)
                {
                    turn.Reset(Vector3.zero, 0f, seq.missing);
                    visuals.ShowLegs(seq.missing);

                    for (int f = 0; f < frameCount; f++)
                    {
                        if (f > 0)
                            for (int s = 0; s < subSteps; s++)
                                turn.Step(subDt, yawRateRad);

                        for (int i = 0; i < linkTransforms.Length; i++)
                            linkTransforms[i].SetPositionAndRotation(turn.BodyPositions[i], turn.BodyRotations[i]);
                        visuals.ApplyNative(linkTransforms);

                        // Update foot & landing markers.
                        for (int leg = 0; leg < 6; leg++)
                        {
                            bool act = turn.HasLeg(leg);
                            footMarkers[leg].SetActive(act);
                            landingMarkers[leg].SetActive(act && turn.IsStepping[leg]);
                            if (!act) continue;
                            Vector3 fp = turn.FootPositions[leg];
                            float g = turn.GroundHeight(fp);
                            if (turn.IsStepping[leg])
                            {
                                footMarkers[leg].GetComponent<MeshRenderer>().sharedMaterial = steppingMat;
                                footMarkers[leg].transform.position = fp;
                                footMarkers[leg].transform.localScale = new Vector3(0.18f, 0.09f, 0.18f);
                                Vector3 lp = turn.StepTargetPositions[leg];
                                landingMarkers[leg].transform.position = new Vector3(lp.x, turn.GroundHeight(lp) + 0.015f, lp.z);
                            }
                            else
                            {
                                footMarkers[leg].GetComponent<MeshRenderer>().sharedMaterial = plantedMat;
                                footMarkers[leg].transform.position = new Vector3(fp.x, g + 0.012f, fp.z);
                                footMarkers[leg].transform.localScale = new Vector3(0.22f, 0.015f, 0.22f);
                            }
                        }

                        // Update heading bar above torso (+X local is spider front).
                        Vector3 torso = turn.TorsoPosition;
                        Vector3 fwd = turn.TorsoRotation * Vector3.right;
                        headingBar.transform.position = torso + Vector3.up * 0.26f + fwd * 0.35f;
                        headingBar.transform.rotation = turn.TorsoRotation;

                        // Fixed elevated 3/4 camera so body rotation is unmistakably clear.
                        camGo.transform.position = torso + new Vector3(0.0f, 3.35f, -4.35f);
                        camGo.transform.LookAt(torso + new Vector3(0f, -0.35f, 0f));

                        cam.Render();
                        RenderTexture.active = rt;
                        tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        tex.Apply();
                        RenderTexture.active = null;

                        string pngPath = Path.Combine(outputDir, $"frame_{globalIdx:D4}.png");
                        File.WriteAllBytes(pngPath, tex.EncodeToPNG());

                        float maxErr = 0f;
                        var fXZ = new float[12];
                        var fLift = new float[6];
                        var tXZ = new float[12];
                        var st = new bool[6];
                        var ac = new bool[6];
                        for (int leg = 0; leg < 6; leg++)
                        {
                            ac[leg] = turn.HasLeg(leg);
                            st[leg] = turn.IsStepping[leg];
                            if (ac[leg]) maxErr = Mathf.Max(maxErr, turn.LastIkErrors[leg] * 1000f);
                            fXZ[leg * 2] = turn.FootPositions[leg].x;
                            fXZ[leg * 2 + 1] = turn.FootPositions[leg].z;
                            fLift[leg] = Mathf.Max(0f, turn.FootPositions[leg].y - 0.04f - turn.GroundHeight(turn.FootPositions[leg]));
                            tXZ[leg * 2] = turn.StepTargetPositions[leg].x;
                            tXZ[leg * 2 + 1] = turn.StepTargetPositions[leg].z;
                        }

                        manifest.frames.Add(new FrameMeta
                        {
                            mode = seq.mode,
                            frame = globalIdx,
                            missingLeg = seq.missing,
                            timeSec = f * dt,
                            yawDeg = turn.TorsoYawDeg,
                            supportCount = turn.SupportCount,
                            maxIkErrorMm = maxErr,
                            torsoXZ = new[] { torso.x, torso.z },
                            forwardXZ = new[] { fwd.x, fwd.z },
                            footXZ = fXZ,
                            footLift = fLift,
                            targetXZ = tXZ,
                            stepping = st,
                            active = ac
                        });
                        globalIdx++;
                    }
                }

                string manifestPath = Path.Combine(outputDir, "manifest.json");
                File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest, true), Encoding.UTF8);
                return $"Captured {globalIdx} frames to {outputDir}";
            }
            finally
            {
                RenderTexture.active = null;
                if (rt) UnityEngine.Object.DestroyImmediate(rt);
                if (tex) UnityEngine.Object.DestroyImmediate(tex);
                foreach (var obj in toDestroy) if (obj) UnityEngine.Object.DestroyImmediate(obj);
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }
    }
}
