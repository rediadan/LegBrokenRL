using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GoldSpider
{
    public sealed class GoldSpiderArena : MonoBehaviour
    {
        [SerializeField] Camera gameCamera;
        [SerializeField, HideInInspector] bool legLossExperiment;
        static readonly string[] LegNames = { "Front left", "Middle left", "Rear left", "Rear right", "Middle right", "Front right" };
        GoldSpiderProcess simulation;
        GoldSpiderVisuals visuals;
        Quaternion[] initialRelative;
        int torsoIndex, terrainBlocks;
        double lastPacketAt;
        float cameraDistance = new Vector3(2.16f, 2.16f, -6.24f).magnitude;
        bool cameraPositioned;
        bool removePending;
        string trialStatus = "";
        JObject lastRemoval;
        public int RemovedLeg { get; private set; } = -1;
        public int Restarts { get; private set; }
        public bool Stopped { get; private set; }
        public int VisibleRobotBodies => visuals == null ? 0 : visuals.VisibleRobotBodies;
        public bool IsLegLossExperiment => legLossExperiment;
        public double RemovedMassKg => (double?)lastRemoval?["massRemoved"] ?? 0;
        public int LostContacts { get; private set; }
        public double LostActuatorForce { get; private set; }
        public bool Ready { get; private set; }
        public long FrameCount { get; private set; }
        public int Steps { get; private set; }
        public int ThrownCount { get; private set; }
        public int BodyCount { get; private set; }
        public double SimTime { get; private set; }
        public float MaxJointMotion { get; private set; }
        public string LastError { get; private set; } = "";
        public int RenderedParts => visuals == null ? 0 : visuals.RenderedParts;

        public void ConfigureLegLossExperiment(bool enabled)
        {
            if (Application.isPlaying) throw new InvalidOperationException("Choose the experiment before entering Play mode.");
            legLossExperiment = enabled;
        }

        void Start()
        {
            try
            {
                if (gameCamera == null) gameCamera = Camera.main;
                visuals = gameObject.AddComponent<GoldSpiderVisuals>();
                simulation = new GoldSpiderProcess();
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Tools", "GoldSpider"));
                simulation.Start(root, legLossExperiment);
                lastPacketAt = Time.realtimeSinceStartupAsDouble;
            }
            catch (Exception ex) { Fail(ex.Message); }
        }

        void Fail(string message)
        {
            if (!string.IsNullOrEmpty(LastError)) return;
            LastError = message;
            Ready = false;
            Debug.LogError("Gold Spider: " + message);
            Close();
        }

        void Update()
        {
            if (simulation == null) return;
            try
            {
                while (simulation.TryRead(out JObject packet))
                {
                    lastPacketAt = Time.realtimeSinceStartupAsDouble;
                    string type = (string)packet["type"];
                    if (type == "error") { Fail((string)packet["error"] ?? "Simulation error"); return; }
                    if (type == "ready") InitializeModel(packet);
                    if (type == "frame" && Ready) Advance(packet);
                    if (type == "stop")
                    {
                        Stopped = true;
                        trialStatus = "Stopped: " + (string)packet["reason"];
                        removePending = false;
                    }
                    if (type == "restarted")
                    {
                        Restarts++;
                        Stopped = removePending = false;
                        trialStatus = "";
                        if (legLossExperiment) SetRemovedLeg(-1);
                        LostContacts = 0;
                        LostActuatorForce = 0;
                        lastRemoval = null;
                        cameraPositioned = false;
                    }
                    if (type == "legRemoved" && legLossExperiment)
                    {
                        SetRemovedLeg((int)packet["leg"]);
                        lastRemoval = packet;
                        removePending = false;
                        trialStatus = LegNames[RemovedLeg] + " removed";
                    }
                    if (type == "removeRejected")
                    {
                        trialStatus = (string)packet["reason"] ?? "Removal rejected";
                        removePending = false;
                    }
                }
                if (simulation.Error != null) Fail(simulation.Error);
                else if (!simulation.Running) Fail("Simulation host exited. " + simulation.Status);
                else if (!Stopped && Time.realtimeSinceStartupAsDouble - lastPacketAt > (Ready ? 25 : 110)) Fail("Timed out waiting for the simulation. " + simulation.Status);
            }
            catch (Exception ex) { Fail(ex.ToString()); }
        }

        void InitializeModel(JObject packet)
        {
            var names = packet["names"].ToObject<string[]>();
            BodyCount = names.Length;
            torsoIndex = Math.Max(0, Array.FindIndex(names, n => n == "body" || n == "trunk" || n == "torso" || n == "base_link"));
            terrainBlocks = ((JArray)packet["blocks"]).Count;
            visuals.Build(Path.Combine(Application.streamingAssetsPath, "GoldSpider"), packet);
            float[] poses = packet["pose"].ToObject<float[]>();
            visuals.Apply(poses);
            initialRelative = new Quaternion[BodyCount];
            Quaternion inverse = Quaternion.Inverse(Rotation(poses, torsoIndex));
            for (int i = 0; i < BodyCount; i++)
            {
                initialRelative[i] = inverse * Rotation(poses, i);
            }
            Ready = true;
        }

        static Quaternion Rotation(float[] p, int i) => new Quaternion(p[i*7+4], p[i*7+5], p[i*7+6], p[i*7+3]);

        void SetRemovedLeg(int number)
        {
            visuals.ShowLegs(number);
            RemovedLeg = number;
        }

        void Advance(JObject packet)
        {
            float[] poses = packet["pose"].ToObject<float[]>();
            visuals.Apply(poses);
            FrameCount++;
            Steps = (int)packet["steps"];
            SimTime = (double)packet["simTime"];
            if (legLossExperiment)
            {
                int current = (int?)packet["removedLeg"] ?? -1;
                if (current != RemovedLeg) SetRemovedLeg(current);
                LostContacts = (int?)packet["lostContacts"] ?? 0;
                LostActuatorForce = (double?)packet["lostActuatorForce"] ?? 0;
            }
            Quaternion inverse = Quaternion.Inverse(Rotation(poses, torsoIndex));
            for (int i = 0; i < BodyCount; i++)
                MaxJointMotion = Mathf.Max(MaxJointMotion, Quaternion.Angle(initialRelative[i], inverse * Rotation(poses, i)));
            if (packet["thrown"] != null && packet["thrown"].Type != JTokenType.Null) ThrownCount++;
        }

        void LateUpdate()
        {
            if (!Ready || !gameCamera || !visuals.Torso) return;
            var target = visuals.Torso.position;
            var offset = (new Vector3(2.16f, 2.16f, -6.24f)).normalized * cameraDistance;
            var desired = target + offset;
            gameCamera.transform.position = cameraPositioned
                ? Vector3.Lerp(gameCamera.transform.position, desired, 1 - Mathf.Exp(-8f * Time.unscaledDeltaTime)) : desired;
            gameCamera.transform.LookAt(target + new Vector3(0.4f, -0.4f, 0f), Vector3.up);
            cameraPositioned = true;
        }

        public void ThrowBall() => Command("throw", "ball");
        public void ThrowBox() => Command("throw", "box");
        public void RestartDemo()
        {
            if (!Ready) return;
            lastPacketAt = Time.realtimeSinceStartupAsDouble;
            Stopped = false;
            removePending = true;
            trialStatus = "Restarting";
            Command("restart");
        }

        public bool RemoveLeg(int number)
        {
            if (!Ready || !legLossExperiment || Stopped || removePending || RemovedLeg != -1 || number < 0 || number >= LegNames.Length)
                return false;
            try
            {
                simulation.Send(new JObject { ["type"] = "remove", ["leg"] = number });
                removePending = true;
                trialStatus = "Removing " + LegNames[number].ToLowerInvariant();
                return true;
            }
            catch (Exception ex) { Fail(ex.Message); return false; }
        }

        void Command(string type, string kind = null)
        {
            if (!Ready || simulation == null) return;
            var message = new JObject { ["type"] = type };
            if (kind != null) message["kind"] = kind;
            try { simulation.Send(message); }
            catch (Exception ex) { Fail(ex.Message); }
        }

        public string Diagnostics()
        {
            var pose = Ready && visuals.Torso ? visuals.Torso.position : Vector3.zero;
            return new JObject {
                ["ready"] = Ready, ["error"] = LastError, ["bodies"] = BodyCount, ["renderedParts"] = RenderedParts,
                ["terrainBlocks"] = terrainBlocks, ["frames"] = FrameCount, ["steps"] = Steps,
                ["simTime"] = SimTime, ["maxJointDegrees"] = MaxJointMotion, ["throws"] = ThrownCount,
                ["torso"] = new JArray(pose.x, pose.y, pose.z), ["cameraDistance"] = cameraDistance,
                ["legLossExperiment"] = legLossExperiment, ["removedLeg"] = RemovedLeg, ["visibleRobotBodies"] = VisibleRobotBodies,
                ["lostContacts"] = LostContacts, ["lostActuatorForce"] = LostActuatorForce,
                ["removal"] = lastRemoval?.DeepClone(), ["stopped"] = Stopped, ["status"] = trialStatus, ["restarts"] = Restarts
            }.ToString(Formatting.None);
        }

        void OnGUI()
        {
            GUILayout.BeginArea(new Rect(14, 12, 292, legLossExperiment ? 260 : 120), GUI.skin.box);
            if (!Ready)
                GUILayout.Label(string.IsNullOrEmpty(LastError) ? "Loading Gold Spider…" : LastError);
            else
            {
                GUILayout.Label("Gold Spider   " + SimTime.ToString("0.0") + " s");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Throw ball")) ThrowBall();
                if (GUILayout.Button("Throw box")) ThrowBox();
                if (GUILayout.Button("Restart")) RestartDemo();
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Camera", GUILayout.Width(54));
                cameraDistance = GUILayout.HorizontalSlider(cameraDistance, 3, 17);
                GUILayout.EndHorizontal();
                if (legLossExperiment)
                {
                    GUILayout.Label(RemovedLeg >= 0 ? "5 legs" : "Remove one leg");
                    bool available = GUI.enabled;
                    GUI.enabled = available && !Stopped && RemovedLeg == -1 && !removePending;
                    for (int row = 0; row < 3; row++)
                    {
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button(LegNames[row])) RemoveLeg(row);
                        if (GUILayout.Button(LegNames[5 - row])) RemoveLeg(5 - row);
                        GUILayout.EndHorizontal();
                    }
                    if (GUILayout.Button("Random leg")) RemoveLeg(UnityEngine.Random.Range(0, 6));
                    GUI.enabled = available;
                }
                if (!string.IsNullOrEmpty(trialStatus)) GUILayout.Label(trialStatus);
            }
            GUILayout.EndArea();
        }

        void Close() { simulation?.Dispose(); simulation = null; }
        void OnDestroy() => Close();
        void OnApplicationQuit() => Close();
    }
}
