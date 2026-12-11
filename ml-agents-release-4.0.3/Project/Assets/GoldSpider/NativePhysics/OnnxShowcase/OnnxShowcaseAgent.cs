using System;
using System.IO;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;
using UnityEngine.Rendering;

namespace GoldSpider
{
    /// <summary>
    /// Standalone autonomous ONNX Showcase Agent driven directly by GoldSpiderStompPPO-DistilledPostureV3.onnx
    /// (Unity Sentis InferenceOnly — zero Python/Conda required).
    ///
    /// Controls:
    /// - Open scene & press Play: runs immediately in autonomous showcase mode (no player control).
    /// - Keys [1]..[6]: break leg L0..L5 on demand to watch live 5-leg adaptation.
    /// - Key [Q]: reset spider back to intact 6-leg neutral standing pose.
    /// - Right-mouse drag + scroll wheel: optional camera orbit / zoom.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class OnnxShowcaseAgent : Agent
    {
        [Header("Target & Showcase Settings")]
        [SerializeField] float targetRadius = 0.09f;
        [SerializeField] float targetHeight = 0.32f;
        [SerializeField] float stompMinLift = 0.07f;
        [SerializeField] float stompMinDownSpeed = 0.18f;
        [SerializeField] float stompGroundBand = 0.04f;
        [SerializeField] float breakImpulsePerMass = 0.16f;
        [SerializeField] float postHitHoldSeconds = 1.6f;
        [SerializeField] float maxTargetSeconds = 10.0f;

        [Header("Showcase Camera (Optional Orbit)")]
        [SerializeField] Camera showcaseCamera;
        [SerializeField] float cameraDistance = 4.6f;
        [SerializeField] float cameraPitchDeg = 32f;
        [SerializeField] float cameraYawDeg = 215f;

        readonly GoldSpiderNativeObservations observations = new GoldSpiderNativeObservations();
        readonly float[] action = new float[24];
        readonly Vector3[] prevPad = new Vector3[6];
        readonly float[] plantedY = new float[6];
        readonly float[] peakLift = new float[6];
        readonly bool[] wasPlanted = new bool[6];
        float[] currentObs = new float[GoldSpiderNativeObservations.Size];

        Academy academy;
        GoldSpiderVisuals visuals;
        GameObject targetVisual;
        Renderer targetRenderer;
        Material targetNormalMat;
        Material targetHitMat;

        int ticks;
        bool running, actionInFlight;
        float referenceHeight = 0.65f;
        float readyTime, unstableTime;
        bool stanceReady;
        int hitLeg = -1;
        int spawnLegCursor;
        float targetAge;
        float postHitTimer;
        Vector3 targetWorld;
        int visibleMissingLeg = -1;
        uint targetRng = 20261211u;

        // Public telemetry for HUD and verification
        public GoldSpiderNativeRig Rig { get; private set; }
        public int MissingLeg => Rig ? Rig.MissingLeg : -1;
        public int SupportCount { get; private set; }
        public float Upright { get; private set; } = 1f;
        public bool StanceReady => stanceReady;
        public int HitLeg => hitLeg;
        public int TotalHits { get; private set; }
        public int IntactHits { get; private set; }
        public int BrokenHits { get; private set; }
        public string StatusMessage { get; private set; } = "ONNX 자동 재생 중 (6족 정상) — [1~6] 다리 파손 / [Q] 원상태 복구";
        public float StatusTimer { get; private set; }

        GUIStyle boxStyle, titleStyle, bodyStyle, legOnStyle, legOffStyle, footerStyle;
        Texture2D panelTex, greenTex, redTex;

        public void ConfigureCamera(Camera cam) => showcaseCamera = cam;

        public override void Initialize()
        {
            Rig = GetComponent<GoldSpiderNativeRig>();
            if (!Rig) Rig = gameObject.AddComponent<GoldSpiderNativeRig>();
            Rig.Build();

            visuals = gameObject.AddComponent<GoldSpiderVisuals>();
            visuals.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"));
            visuals.BindNative(Rig.BodyNames);
            visuals.ShowLegs(-1);
            visuals.ApplyNative(Rig.BodyTransforms);

            BuildTargetVisual();
            if (!showcaseCamera) showcaseCamera = Camera.main;

            MaxStep = 0;
            academy = Academy.Instance;
            academy.AgentPreStep += BeforePhysics;
        }

        protected override void OnDisable()
        {
            if (academy != null) academy.AgentPreStep -= BeforePhysics;
            running = false;
            base.OnDisable();
        }

        void OnDestroy()
        {
            if (targetNormalMat) Destroy(targetNormalMat);
            if (targetHitMat) Destroy(targetHitMat);
            if (panelTex) Destroy(panelTex);
            if (greenTex) Destroy(greenTex);
            if (redTex) Destroy(redTex);
        }

        void BuildTargetVisual()
        {
            if (targetVisual) return;
            targetVisual = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            targetVisual.name = "ShowcaseTarget";
            var col = targetVisual.GetComponent<Collider>();
            if (col) Destroy(col);
            targetVisual.transform.localScale = new Vector3(targetRadius * 2f, targetHeight * 0.5f, targetRadius * 2f);
            targetRenderer = targetVisual.GetComponent<Renderer>();

            var sh = GraphicsSettings.currentRenderPipeline == null
                ? (Shader.Find("Standard") ?? Shader.Find("Unlit/Color"))
                : (Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("HDRP/Lit") ?? Shader.Find("Standard"));
            targetNormalMat = new Material(sh);
            SetMatColor(targetNormalMat, new Color(0.95f, 0.22f, 0.16f));
            targetHitMat = new Material(sh);
            SetMatColor(targetHitMat, new Color(0.18f, 0.88f, 0.42f));
            targetRenderer.sharedMaterial = targetNormalMat;
        }

        static void SetMatColor(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        public override void OnEpisodeBegin()
        {
            ResetToIntact(keepCounters: false);
        }

        /// <summary>Key [Q]: Restore all 6 legs to clean intact neutral pose.</summary>
        public void ResetToIntact(bool keepCounters = true)
        {
            Rig.ResetPose();
            visibleMissingLeg = -1;
            if (visuals)
            {
                visuals.ShowLegs(-1);
                visuals.ApplyNative(Rig.BodyTransforms);
            }
            Vector3 torso = Rig.Torso.transform.position;
            referenceHeight = Mathf.Max(0.2f, torso.y - Rig.GroundHeight(torso));
            Array.Clear(action, 0, action.Length);
            ResetSwingTrackers();
            readyTime = unstableTime = 0f;
            stanceReady = true;
            hitLeg = -1;
            postHitTimer = 0f;
            targetAge = 0f;
            ticks = 0;
            actionInFlight = false;
            running = true;
            if (!keepCounters)
            {
                TotalHits = IntactHits = BrokenHits = 0;
            }
            SpawnTargetNearLeg(spawnLegCursor++ % 6);
            SetStatus("6족 원상태 복구 완료 (Intact) — [1~6] 다리 파손 테스트", 3.5f);
            ReadObservation();
        }

        /// <summary>Keys [1]..[6]: Break leg L0..L5 live and watch 5-leg ONNX adaptation.</summary>
        public bool TriggerLegBreak(int legIndex)
        {
            if (!Rig || legIndex < 0 || legIndex >= 6) return false;
            if (Rig.MissingLeg >= 0)
            {
                SetStatus($"이미 L{Rig.MissingLeg} 파손 상태(5족 적응 중) — [Q] 키로 원상태 복구 후 다시 눌러주세요.", 3.5f);
                return false;
            }

            Vector3 hipPos = Rig.HipPosition(legIndex);
            float floorY = Rig.GroundHeight(hipPos);
            Vector3 brokenFootWorld = Rig.PadPosition(legIndex);
            Vector3 torsoPos = Rig.Torso.transform.position;
            Vector3 outward = Vector3.ProjectOnPlane(brokenFootWorld - torsoPos, Vector3.up);
            if (outward.sqrMagnitude < 1e-4f) outward = Vector3.ProjectOnPlane(Rig.Torso.transform.right, Vector3.up);
            outward.Normalize();

            Rig.BreakLeg(legIndex, breakImpulsePerMass);
            visibleMissingLeg = Rig.MissingLeg;
            if (visuals) visuals.ShowLegs(visibleMissingLeg);
            OnnxShowcaseEffects.SpawnBreakBurst(hipPos, floorY);

            // Place the target cleanly in the broken leg's trained outward attack zone (+0.30m) so 5-leg turn & alternate stomp immediately shines!
            PlaceTargetAtZone(brokenFootWorld + outward * 0.30f);
            ResetSwingTrackers();
            readyTime = unstableTime = 0f;
            stanceReady = false;
            hitLeg = -1;
            postHitTimer = 0f;
            targetAge = 0f;
            if (targetRenderer) targetRenderer.sharedMaterial = targetNormalMat;

            SetStatus($"L{legIndex} 다리 파손! (키 {legIndex + 1}) — 단일 ONNX 정책으로 5족 선회·대체 공격 전환", 5.0f);
            ReadObservation();
            return true;
        }

        void ResetSwingTrackers()
        {
            Array.Clear(wasPlanted, 0, 6);
            Array.Clear(peakLift, 0, 6);
            for (int i = 0; i < 6; i++)
                if (Rig && Rig.HasLeg(i)) prevPad[i] = Rig.PadPosition(i);
        }

        float NextUnit()
        {
            targetRng = unchecked(targetRng * 1664525u + 1013904223u);
            return (float)(targetRng / 4294967296.0);
        }

        void SpawnTargetNearLeg(int preferredLeg)
        {
            Vector3 torso = Rig.Torso.transform.position;
            Vector3 fwd = Vector3.ProjectOnPlane(Rig.Torso.transform.right, Vector3.up);
            if (fwd.sqrMagnitude < 0.25f) fwd = Rig.transform.right;
            fwd.Normalize();
            Vector3 left = Vector3.Cross(fwd, Vector3.up);

            int leg = preferredLeg;
            Vector3 anchor;
            if (Rig.HasLeg(leg))
            {
                anchor = Rig.PadPosition(leg);
            }
            else
            {
                // Spawn at the empty zone of the broken leg relative to current torso yaw
                float fore = leg == 0 || leg == 5 ? 1f : leg == 1 || leg == 4 ? 0f : -1f;
                float side = leg < 3 ? 1f : -1f;
                float bearing = Mathf.Atan2((fore == 0f ? 0.2816f : 0.08f) * side, 0.27f * fore);
                anchor = torso + (fwd * Mathf.Cos(bearing) + left * Mathf.Sin(bearing)) * 0.95f;
            }

            Vector3 outward = Vector3.ProjectOnPlane(anchor - torso, Vector3.up);
            if (outward.sqrMagnitude < 1e-4f) outward = fwd;
            outward.Normalize();
            float jitterDeg = (2f * NextUnit() - 1f) * 28f;
            float dist = 0.27f + 0.09f * NextUnit();
            Vector3 dir = Quaternion.AngleAxis(jitterDeg, Vector3.up) * outward;
            PlaceTargetAtZone(anchor + dir * dist);
        }

        void PlaceTargetAtZone(Vector3 worldPos)
        {
            float ground = Rig.GroundHeight(worldPos);
            targetWorld = new Vector3(worldPos.x, ground + targetHeight * 0.5f, worldPos.z);
            if (targetVisual) targetVisual.transform.position = targetWorld;
            if (targetRenderer) targetRenderer.sharedMaterial = targetNormalMat;
        }

        void SetStatus(string msg, float dur = 3.5f)
        {
            StatusMessage = msg;
            StatusTimer = dur;
        }

        void ReadObservation()
        {
            Vector3 torso = Rig.Torso.transform.position;
            float heightRatio = (torso.y - Rig.GroundHeight(torso)) / referenceHeight;
            currentObs = observations.Read(Rig, targetWorld, heightRatio, stanceReady, hitLeg, Rig.SupportMask, Vector3.zero);
        }

        void BeforePhysics(int academyStep)
        {
            if (!running) return;
            if (actionInFlight)
            {
                SamplePhysics(Time.fixedDeltaTime);
                ticks++;
                if (ticks < NativeStompClock.PhysicsStepsPerDecision) return;

                float decDt = 1f / NativeStompClock.DecisionsPerSecond;
                targetAge += decDt;

                // Safety auto-recovery only if spider ever falls completely
                Vector3 torso = Rig.Torso.transform.position;
                if (Upright < 0.55f || torso.y - Rig.transform.position.y < 0.25f)
                {
                    ResetToIntact(keepCounters: true);
                    SetStatus("자세 붕괴 감지 → 자동 원상태 복구 (6족)", 3.0f);
                    return;
                }

                if (hitLeg >= 0)
                {
                    postHitTimer += decDt;
                    if (postHitTimer >= postHitHoldSeconds)
                    {
                        hitLeg = -1;
                        postHitTimer = 0f;
                        targetAge = 0f;
                        int nextLeg = Rig.MissingLeg >= 0 ? Rig.MissingLeg : (spawnLegCursor++ % 6);
                        SpawnTargetNearLeg(nextLeg);
                        ResetSwingTrackers();
                    }
                }
                else if (targetAge >= maxTargetSeconds)
                {
                    targetAge = 0f;
                    int nextLeg = Rig.MissingLeg >= 0 ? Rig.MissingLeg : (spawnLegCursor++ % 6);
                    SpawnTargetNearLeg(nextLeg);
                    ResetSwingTrackers();
                }

                ReadObservation();
            }
            ticks = 0;
            RequestDecision();
        }

        void SamplePhysics(float dt)
        {
            Vector3 torso = Rig.Torso.transform.position;
            float heightRatio = (torso.y - Rig.GroundHeight(torso)) / referenceHeight;
            Upright = Vector3.Dot(Rig.Torso.transform.up, Vector3.up);
            int supMask = Rig.SupportMask;
            int sup = 0;
            int raisedMask = 0;

            for (int i = 0; i < 6; i++)
            {
                if (!Rig.HasLeg(i)) continue;
                Vector3 to = Rig.PadPosition(i);
                Vector3 from = prevPad[i];
                prevPad[i] = to;

                float r = Rig.PadRadius(i);
                float g0 = from.y - r - Rig.GroundHeight(from);
                float g1 = to.y - r - Rig.GroundHeight(to);
                bool down = (supMask & (1 << i)) != 0;
                if (down) sup++;
                if (g1 > 0.06f) raisedMask |= (1 << i);

                bool wasP = wasPlanted[i];
                float swingLift = Mathf.Max(peakLift[i], Mathf.Min(g0, from.y - plantedY[i]));
                if (down || g1 <= 0f)
                {
                    wasPlanted[i] = true;
                    plantedY[i] = to.y;
                    peakLift[i] = 0f;
                }
                else if (wasP)
                {
                    peakLift[i] = Mathf.Max(swingLift, Mathf.Min(g1, to.y - plantedY[i]));
                }

                if (hitLeg < 0 && wasP && swingLift >= stompMinLift && g0 > 0f && g1 <= stompGroundBand + 0.01f)
                {
                    int otherSupports = sup - (down ? 1 : 0);
                    float downSpeed = (from.y - to.y) / dt;
                    float xyRadius = targetRadius + 2f * r;
                    float xyDist = new Vector2(to.x - targetWorld.x, to.z - targetWorld.z).magnitude;
                    bool postureNow = heightRatio >= 0.75f && Upright >= 0.90f && !Rig.NonFootContact;
                    if (stanceReady && postureNow && otherSupports >= 3 && (raisedMask & ~(1 << i)) == 0 &&
                        downSpeed >= stompMinDownSpeed && xyDist <= xyRadius)
                    {
                        hitLeg = i;
                        postHitTimer = 0f;
                        TotalHits++;
                        if (Rig.MissingLeg < 0) IntactHits++; else BrokenHits++;
                        if (targetRenderer) targetRenderer.sharedMaterial = targetHitMat;
                        OnnxShowcaseEffects.SpawnStompRing(to, Rig.GroundHeight(to), true);
                        string modeTxt = Rig.MissingLeg < 0 ? "6족 정상" : $"5족 적응(L{Rig.MissingLeg} 파손)";
                        SetStatus($"HIT! [{modeTxt}] L{i} 다리 내려찍기 적중! (속도 {downSpeed:F2} m/s)", 2.5f);
                    }
                }
            }

            SupportCount = sup;
            bool posture = heightRatio >= 0.75f && Upright >= 0.90f && !Rig.NonFootContact;
            bool supported = posture && sup >= 3;
            readyTime = supported && raisedMask == 0 ? readyTime + dt : 0f;
            unstableTime = supported && (raisedMask & (raisedMask - 1)) == 0 ? 0f : unstableTime + dt;
            if (readyTime >= 0.04f) stanceReady = true;
            if (!posture || unstableTime >= 0.04f) stanceReady = false;
        }

        public override void CollectObservations(VectorSensor sensor) => sensor.AddObservation(currentObs);

        public override void OnActionReceived(ActionBuffers buffers)
        {
            if (!running) return;
            var cont = buffers.ContinuousActions;
            for (int i = 0; i < action.Length && i < cont.Length; i++)
                action[i] = Rig.HasMotor(i) ? Mathf.Clamp(cont[i], -1f, 1f) : 0f;
            Rig.SetActions(action);
            actionInFlight = true;
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var cont = actionsOut.ContinuousActions;
            for (int i = 0; i < cont.Length; i++) cont[i] = 0f;
        }

        void Update()
        {
            // Keys 1..6: Break leg L0..L5
            if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1)) TriggerLegBreak(0);
            else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2)) TriggerLegBreak(1);
            else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3)) TriggerLegBreak(2);
            else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4)) TriggerLegBreak(3);
            else if (Input.GetKeyDown(KeyCode.Alpha5) || Input.GetKeyDown(KeyCode.Keypad5)) TriggerLegBreak(4);
            else if (Input.GetKeyDown(KeyCode.Alpha6) || Input.GetKeyDown(KeyCode.Keypad6)) TriggerLegBreak(5);

            // Key Q: Restore intact 6-leg neutral state
            if (Input.GetKeyDown(KeyCode.Q)) ResetToIntact(keepCounters: true);

            // Optional passive camera orbit (right-mouse drag & wheel — no player character)
            if (Input.GetMouseButton(1))
            {
                cameraYawDeg += Input.GetAxis("Mouse X") * 3.5f;
                cameraPitchDeg = Mathf.Clamp(cameraPitchDeg - Input.GetAxis("Mouse Y") * 2.5f, 12f, 75f);
            }
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 1e-4f)
                cameraDistance = Mathf.Clamp(cameraDistance - scroll * 0.35f, 2.0f, 8.5f);

            if (StatusTimer > 0f) StatusTimer = Mathf.Max(0f, StatusTimer - Time.deltaTime);
        }

        void LateUpdate()
        {
            if (!Rig || Rig.BodyTransforms == null || !visuals) return;
            if (visibleMissingLeg != Rig.MissingLeg)
            {
                visibleMissingLeg = Rig.MissingLeg;
                visuals.ShowLegs(visibleMissingLeg);
            }
            visuals.ApplyNative(Rig.BodyTransforms);

            if (showcaseCamera && Rig.Torso)
            {
                Vector3 focus = Rig.Torso.transform.position + Vector3.up * 0.08f;
                Quaternion rot = Quaternion.Euler(cameraPitchDeg, cameraYawDeg, 0f);
                showcaseCamera.transform.position = focus - rot * Vector3.forward * cameraDistance;
                showcaseCamera.transform.LookAt(focus);
            }
        }

        void EnsureGuiStyles()
        {
            if (boxStyle != null) return;
            panelTex = MakeTex(new Color(0.08f, 0.10f, 0.14f, 0.84f));
            greenTex = MakeTex(new Color(0.14f, 0.62f, 0.36f, 0.92f));
            redTex = MakeTex(new Color(0.78f, 0.22f, 0.18f, 0.92f));

            boxStyle = new GUIStyle(GUI.skin.box) { normal = { background = panelTex }, padding = new RectOffset(12, 12, 10, 10) };
            titleStyle = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            bodyStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, normal = { textColor = new Color(0.86f, 0.90f, 0.95f) } };
            legOnStyle = new GUIStyle(GUI.skin.box) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { background = greenTex, textColor = Color.white } };
            legOffStyle = new GUIStyle(GUI.skin.box) { fontSize = 12, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { background = redTex, textColor = Color.white } };
            footerStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, normal = { textColor = new Color(1.0f, 0.88f, 0.42f) } };
        }

        static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        void OnGUI()
        {
            if (!running) return;
            EnsureGuiStyles();

            GUILayout.BeginArea(new Rect(16, 16, 420, 185), boxStyle);
            GUILayout.Label("Gold Spider ONNX Showcase  (DistilledPostureV3.onnx)", titleStyle);
            string stateLabel = MissingLeg < 0 ? "6족 정상 모드 (Intact)" : $"5족 파손 적응 모드 (L{MissingLeg} 파손)";
            GUILayout.Label($"상태: {stateLabel}   |   지지발: {SupportCount}   |   적중: {TotalHits} (정상 {IntactHits} · 파손 {BrokenHits})", bodyStyle);

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 6; i++)
            {
                bool intact = Rig && Rig.HasLeg(i);
                GUILayout.Box($"[{i + 1}] L{i}", intact ? legOnStyle : legOffStyle, GUILayout.Height(28));
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8);
            GUILayout.Label("[1~6] 해당 다리 파손 (L0~L5)   |   [Q] 6족 원상태 복구", footerStyle);
            GUILayout.Label("[우클릭 드래그 / 스크롤] 카메라 회전 · 줌", bodyStyle);
            GUILayout.EndArea();

            if (!string.IsNullOrEmpty(StatusMessage) && StatusTimer > 0f)
            {
                GUI.Box(new Rect(16, Screen.height - 52, Mathf.Min(680, Screen.width - 32), 36), "", boxStyle);
                GUI.Label(new Rect(28, Screen.height - 45, Mathf.Min(660, Screen.width - 48), 26), StatusMessage, titleStyle);
            }
        }
    }
}
