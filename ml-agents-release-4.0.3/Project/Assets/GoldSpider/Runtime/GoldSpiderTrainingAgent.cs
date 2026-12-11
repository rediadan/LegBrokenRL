using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace GoldSpider
{
    [DisallowMultipleComponent]
    public sealed class GoldSpiderTrainingAgent : Agent
    {
        public enum JointControl { CorrectPublishedGait, Direct }
        [SerializeField] GoldSpiderReward rewardObject;
        [SerializeField] JointControl jointControl = JointControl.CorrectPublishedGait;
        [SerializeField, Range(.01f, 1f)] float correctionScale = .35f;
        [SerializeField, Min(1)] int maxDecisions = 600;
        [SerializeField] int scheduleSeed = 4001;
        [SerializeField, HideInInspector] int arenaIndex;
        [SerializeField, HideInInspector] Camera gameCamera;

        // Two intact episodes and one for each leg in every randomly shuffled block of eight.
        readonly int[] conditions = {-1, -1, 0, 1, 2, 3, 4, 5};
        int nextCondition = 8;
        System.Random schedule;
        float[] observation;
        readonly float[] action = new float[24];
        GoldSpiderProcess host;
        GoldSpiderVisuals visuals;
        Academy academy;
        GoldSpiderTrainingCoordinator coordinator;
        GoldSpiderStrikeTask strike;
        float[] latestPose;
        bool ready, needsReset, shuttingDown, wasDamaged;
        enum Request { None, Reset, Action }
        Request pending;
        int expectedDecision;
        int episode, decision, plannedLeg, removedLeg = -1;
        int totalTransitions, damagedTransitions, completed, damagedThisEpisode;
        float rewardThisEpisode;
        string error = "", lastEnd = "";
        double startTime;
        public int ArenaIndex => arenaIndex;

        public void SetRewardObject(GoldSpiderReward component) => rewardObject = component;
        public void ConfigureArena(int id, Camera view) { arenaIndex = id; gameCamera = view; }

        public override void Initialize()
        {
            try
            {
                shuttingDown = false;
                needsReset = false;
                error = "";
                pending = Request.None;
                nextCondition = conditions.Length;
                strike = GetComponent<GoldSpiderStrikeTask>();
                if (strike) strike.StartArena(arenaIndex);
                else if (!rewardObject) throw new InvalidOperationException("The agent needs its RewardObject.");
                observation = new float[strike ? strike.ExpectedObservations : 393];
                MaxStep = 0; // The physics worker distinguishes a fall from a time-limit interruption.
                academy = Academy.Instance;
                coordinator = FindFirstObjectByType<GoldSpiderTrainingCoordinator>();
                if (!coordinator) coordinator = new GameObject("Gold Spider Training Coordinator").AddComponent<GoldSpiderTrainingCoordinator>();
                coordinator.Register(this);
                academy.AgentPreStep += RequestWhenReady;
                schedule = new System.Random(unchecked(scheduleSeed + 104729 * arenaIndex));
                visuals = GetComponent<GoldSpiderVisuals>() ?? gameObject.AddComponent<GoldSpiderVisuals>();
                if (!gameCamera) gameCamera = Camera.main;
                host = new GoldSpiderProcess();
                host.Start(Path.GetFullPath(Path.Combine(Application.dataPath, "../Tools/GoldSpider")), "train");
                startTime = Time.realtimeSinceStartupAsDouble;
            }
            catch (Exception ex) { Fail(ex); }
        }

        void RequestWhenReady(int step)
        {
            if (ready && !needsReset && pending == Request.None && episode > 0 && error.Length == 0) RequestDecision();
        }

        internal bool PrepareHost()
        {
            if (error.Length != 0) throw new InvalidOperationException(error);
            CheckHost();
            if (ready) return true;
            if (!host.TryRead(out var packet))
            {
                if (Time.realtimeSinceStartupAsDouble - startTime > 110) throw new TimeoutException("Gold Spider worker did not start.");
                return false;
            }
            if ((string)packet["type"] != "ready") throw Unexpected(packet);
            visuals.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"), packet);
            ready = true;
            if (needsReset) ResetWorld();
            return true;
        }

        internal void DrawLatestPose()
        {
            if (latestPose == null) return;
            visuals.Apply(latestPose);
            latestPose = null;
            if (!gameCamera || !visuals.Torso) return;
            var target = visuals.Torso.position;
            gameCamera.transform.position = target + new Vector3(2.16f, 2.16f, -6.24f);
            gameCamera.transform.LookAt(target + new Vector3(.4f, -.4f, 0f));
        }

        public override void OnEpisodeBegin()
        {
            needsReset = true;
            if (ready && !shuttingDown && error.Length == 0 && pending == Request.None) ResetWorld();
        }

        float Parameter(string name, float fallback)
        {
            var parameters = academy.EnvironmentParameters;
            return parameters.GetWithDefault(name + "_" + arenaIndex, parameters.GetWithDefault(name, fallback));
        }

        void ResetWorld()
        {
            episode++;
            decision = 0;
            damagedThisEpisode = 0;
            rewardThisEpisode = 0;
            if (strike)
            {
                Submit(strike.ResetRequest(episode, schedule, Parameter), Request.Reset, 0);
                return;
            }
            int limit = Mathf.Max(1, Mathf.RoundToInt(Parameter("gold_max_decisions", maxDecisions)));
            int overrideLeg = Mathf.RoundToInt(Parameter("gold_loss_leg", -2));
            plannedLeg = overrideLeg >= -1 && overrideLeg < 6 ? overrideLeg : DrawLeg();
            // Direct policies can fall before their first second. Give them damaged starts as well.
            int randomOnset = jointControl == JointControl.Direct && schedule.Next(2) == 0 ? 0 : schedule.Next(30, 91);
            int onset = Mathf.Clamp(Mathf.RoundToInt(Parameter("gold_loss_decision", randomOnset)), 0, limit - 1);
            Submit(new JObject {
                ["type"] = "trainReset", ["episode"] = episode, ["seed"] = schedule.Next(), ["leg"] = plannedLeg,
                ["removeDecision"] = onset, ["maxDecisions"] = limit,
                ["residualScale"] = jointControl == JointControl.Direct ? 0f : Mathf.Clamp(correctionScale, .01f, 1f)
            }, Request.Reset, 0);
        }

        int DrawLeg()
        {
            if (nextCondition == conditions.Length)
            {
                for (int i = conditions.Length - 1; i > 0; i--)
                {
                    int j = schedule.Next(i + 1);
                    (conditions[i], conditions[j]) = (conditions[j], conditions[i]);
                }
                nextCondition = 0;
            }
            return conditions[nextCondition++];
        }

        public override void CollectObservations(VectorSensor sensor) => sensor.AddObservation(observation);

        public override void OnActionReceived(ActionBuffers buffers)
        {
            if (!ready || needsReset || pending != Request.None || shuttingDown || error.Length != 0) return;
            if (buffers.ContinuousActions.Length != action.Length) throw new InvalidDataException("Expected 24 continuous joint commands.");
            for (int i = 0; i < action.Length; i++) action[i] = Mathf.Clamp(buffers.ContinuousActions[i], -1, 1);
            wasDamaged = removedLeg >= 0;
            Submit(new JObject { ["type"] = "trainAction", ["episode"] = episode,
                ["decision"] = decision, ["action"] = new JArray(action) }, Request.Action, decision + 1);
        }

        void ApplyReward(JObject reply)
        {
            totalTransitions++;
            if (wasDamaged) { damagedThisEpisode++; damagedTransitions++; }
            var metrics = (JObject)reply["metrics"];
            string reason = (string)reply["reason"];
            float reward = strike ? strike.Evaluate(reason) : rewardObject.Evaluate(metrics, reason);
            if (!float.IsFinite(reward)) throw new InvalidDataException("Non-finite Gold Spider reward.");
            rewardThisEpisode += reward;
            AddReward(reward);
            if (academy.IsCommunicatorOn && strike) strike.RecordStep(academy.StatsRecorder, decision);
            if (academy.IsCommunicatorOn && !strike)
            {
                academy.StatsRecorder.Add("GoldSpider/DamagedStepFraction", wasDamaged ? 1f : 0f);
                if (wasDamaged)
                {
                    academy.StatsRecorder.Add("GoldSpider/FiveLegForwardSpeed", (float)metrics["forwardSpeed"]);
                    academy.StatsRecorder.Add("GoldSpider/FiveLegReward", reward);
                }
            }
            if (!(bool)reply["terminal"]) return;
            lastEnd = reason;
            completed++;
            if (academy.IsCommunicatorOn && strike) strike.RecordEnd(academy.StatsRecorder, reason, decision, rewardThisEpisode);
            if (academy.IsCommunicatorOn && !strike)
            {
                academy.StatsRecorder.Add("GoldSpider/FallFraction", reason == "fell" ? 1f : 0f);
                academy.StatsRecorder.Add("GoldSpider/DamagedDecisionsPerEpisode", damagedThisEpisode);
                academy.StatsRecorder.Add("GoldSpider/Arena" + arenaIndex + "/CompletedEpisodes", completed, StatAggregationMethod.MostRecent);
            }
            if ((bool)reply["truncated"]) EpisodeInterrupted(); else EndEpisode();
        }

        void ReadState(JObject state)
        {
            var values = (JArray)state["observation"];
            if (values.Count != observation.Length) throw new InvalidDataException($"Expected {observation.Length} observations, got {values.Count}.");
            for (int i = 0; i < observation.Length; i++) observation[i] = (float)values[i];
            latestPose = state["pose"].ToObject<float[]>();
            decision = (int)state["decision"];
            int leg = (int)state["removedLeg"];
            if (leg != removedLeg) visuals.ShowLegs(leg);
            removedLeg = leg;
            if (strike) strike.ReadState(state);
        }

        void Submit(JObject request, Request kind, int expected)
        {
            if (pending != Request.None) throw new InvalidOperationException("Gold Spider already has a physics step in flight.");
            host.Send(request);
            pending = kind;
            expectedDecision = expected;
        }

        internal bool HasPending => pending != Request.None;

        internal void FinishStep()
        {
            if (pending == Request.None) return;
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 15000)
            {
                while (host.TryRead(out var packet))
                {
                    string type = (string)packet["type"];
                    if (type == "legRemoved") continue;
                    if (type != "trainState") throw Unexpected(packet);
                    if ((int)packet["episode"] != episode || (int)packet["decision"] != expectedDecision)
                        throw new InvalidDataException("Gold Spider returned an out-of-order transition.");
                    var received = pending;
                    pending = Request.None;
                    ReadState(packet);
                    if (received == Request.Reset) needsReset = false;
                    else ApplyReward(packet);
                    return;
                }
                CheckHost();
                host.WaitForData(100);
            }
            throw new TimeoutException("Gold Spider did not complete the requested physics step.");
        }

        static Exception Unexpected(JObject packet) =>
            new InvalidDataException((string)packet["error"] ?? "Unexpected Gold Spider message: " + (string)packet["type"]);

        void CheckHost()
        {
            if (host.Error != null || !host.Running)
                throw new IOException(host.Error ?? ("Gold Spider worker stopped. " + host.Status));
        }

        public override void Heuristic(in ActionBuffers actionsOut)
        {
            var a = actionsOut.ContinuousActions;
            for (int i = 0; i < a.Length; i++) a[i] = 0;
        }

        public string Diagnostics() => new JObject {
            ["arena"] = arenaIndex, ["ready"] = ready, ["remote"] = academy != null && academy.IsCommunicatorOn, ["error"] = error,
            ["episode"] = episode, ["decision"] = decision, ["completed"] = completed, ["removedLeg"] = removedLeg,
            ["transitions"] = totalTransitions, ["postDamageTransitions"] = damagedTransitions,
            ["lastEnd"] = lastEnd, ["episodeReward"] = rewardThisEpisode, ["strike"] = strike ? strike.Diagnostics() : null
        }.ToString(Formatting.None);

        void OnGUI()
        {
            Rect viewport = gameCamera ? gameCamera.pixelRect : new Rect(0, 0, Screen.width, Screen.height);
            GUILayout.BeginArea(new Rect(viewport.x + 8, Screen.height - viewport.yMax + 8, Mathf.Min(315, viewport.width - 16), 84), GUI.skin.box);
            GUILayout.Label(error.Length != 0 ? error : !ready ? "Loading Gold Spider…" :
                "Arena " + (arenaIndex + 1) + (academy.IsCommunicatorOn ? " · ML-Agents connected" : " · Preview") + " · " + (removedLeg >= 0 ? "5 legs" : "6 legs"));
            if (ready) {
                GUILayout.Label("Episode " + episode + "  ·  Decision " + decision + "  ·  Reward " + rewardThisEpisode.ToString("0.00"));
                GUILayout.Label(strike ? strike.Status : "Decisions after leg loss: " + damagedTransitions);
            }
            GUILayout.EndArea();
        }

        internal void Fail(Exception ex)
        {
            if (error.Length != 0) return;
            error = ex.Message;
            ready = false;
            Debug.LogError("Gold Spider training stopped: " + ex);
            host?.Dispose();
            host = null;
        }

        protected override void OnDisable()
        {
            shuttingDown = true;
            if (Academy.IsInitialized && academy != null)
            {
                academy.AgentPreStep -= RequestWhenReady;
            }
            if (coordinator) coordinator.Unregister(this);
            base.OnDisable();
            host?.Dispose();
            host = null;
            ready = false;
        }
    }
}
