using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace GoldSpider
{
    internal sealed class GoldSpiderProcess : IDisposable
    {
        readonly ConcurrentQueue<JObject> packets = new ConcurrentQueue<JObject>();
        readonly AutoResetEvent signaled = new AutoResetEvent(false);
        Process child;
        int queued;
        volatile bool closing;
        public volatile string Error;
        public volatile string Status;

        public void Start(string toolsPath, bool legLoss) => Start(toolsPath, legLoss ? "damage" : "original");

        public void Start(string toolsPath, string mode)
        {
            var config = JObject.Parse(File.ReadAllText(Path.Combine(toolsPath, "runtime.json")));
            string interpreter = (string)config["python"];
            string runner = Path.Combine(toolsPath, "host", "runner.py");
            string assets = Path.Combine(toolsPath, "site");
            if (!File.Exists(interpreter) || !File.Exists(runner) || !Directory.Exists(assets))
                throw new FileNotFoundException("Gold Spider runtime is incomplete in " + toolsPath);
            var start = new ProcessStartInfo {
                FileName = interpreter, Arguments = "-u \"" + runner + "\" --assets \"" + assets + "\" --mode " + mode,
                WorkingDirectory = toolsPath, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            child = new Process { StartInfo = start };
            child.OutputDataReceived += OnOutput;
            child.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) Status = e.Data; };
            if (!child.Start()) throw new InvalidOperationException("Unable to start the Gold Spider simulation");
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
        }

        void OnOutput(object sender, DataReceivedEventArgs args)
        {
            if (closing) return;
            if (string.IsNullOrWhiteSpace(args.Data)) { Wake(); return; }
            try
            {
                var packet = JObject.Parse(args.Data);
                // Keep renderer stalls from accumulating old poses. Command acknowledgements always pass.
                if (Volatile.Read(ref queued) >= 32 && (string)packet["type"] == "frame"
                    && (packet["thrown"] == null || packet["thrown"].Type == JTokenType.Null)) return;
                Interlocked.Increment(ref queued);
                packets.Enqueue(packet);
            }
            catch (Exception ex) { Error = "Invalid simulation message: " + ex.Message; }
            Wake();
        }

        void Wake() { try { signaled.Set(); } catch (ObjectDisposedException) { } }
        public void WaitForData(int milliseconds) => signaled.WaitOne(milliseconds);

        public bool TryRead(out JObject packet)
        {
            if (!packets.TryDequeue(out packet)) return false;
            Interlocked.Decrement(ref queued);
            return true;
        }

        public bool Running => child != null && !child.HasExited;

        public void Send(JObject command)
        {
            if (!Running) return;
            child.StandardInput.WriteLine(command.ToString(Newtonsoft.Json.Formatting.None));
            child.StandardInput.Flush();
        }

        public void Dispose()
        {
            closing = true;
            if (child == null) { signaled.Dispose(); return; }
            try
            {
                if (Running)
                {
                    Send(new JObject { ["type"] = "quit" });
                    child.StandardInput.Close();
                    if (!child.WaitForExit(3500)) child.Kill();
                }
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            finally { child.Dispose(); child = null; signaled.Dispose(); }
        }
    }
}
